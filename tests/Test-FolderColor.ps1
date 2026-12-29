<#
.SYNOPSIS
    Synthetic-pack CLI, build-script, and contract-parity test suite for Windows Icon Pack.
.DESCRIPTION
    Runs in Windows PowerShell 5.1 with zero Windows artwork and zero external packages.
    Creates a temporary mini-pack under $env:TEMP, compiles FolderColor.exe, executes
    timeout-guarded CLI tests, and cleans up its temporary folder on exit.
#>
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$srcDir = Join-Path $repoRoot 'src'
$buildScript = Join-Path $repoRoot 'build.ps1'
$selfScript = $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

$script:passed = 0
function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "FAIL: $Message" }
    $script:passed++
    Write-Host "  PASS: $Message"
}

function Assert-Equal($Actual, $Expected, [string]$Message) {
    if ($Actual -ne $Expected) {
        throw "FAIL: $Message (expected=[$Expected], actual=[$Actual])"
    }
    $script:passed++
    Write-Host "  PASS: $Message"
}

function Invoke-ExeWithTimeout([string]$Exe, [string[]]$Arguments, [int]$TimeoutMs = 5000, [string]$WorkingDirectory = $null, [switch]$DismissDialog) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $Exe
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    if ($WorkingDirectory) { $psi.WorkingDirectory = $WorkingDirectory }
    $escaped = foreach ($a in $Arguments) {
        if ($a -match '[\s"]') { '"' + ($a -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"' } else { $a }
    }
    $psi.Arguments = ($escaped -join ' ')
    $proc = [System.Diagnostics.Process]::Start($psi)
    try {
        if ($DismissDialog) {
            $sw = [System.Diagnostics.Stopwatch]::StartNew()
            while (-not $proc.WaitForExit(50)) {
                $proc.Refresh()
                if ($proc.MainWindowHandle -ne [IntPtr]::Zero) {
                    [void]$proc.CloseMainWindow()
                }
                if ($sw.ElapsedMilliseconds -ge $TimeoutMs) {
                    try { $proc.Kill() } catch {}
                    throw "Process timed out after ${TimeoutMs}ms: $Exe $($psi.Arguments)"
                }
            }
            return $proc.ExitCode
        }
        if (-not $proc.WaitForExit($TimeoutMs)) {
            try { $proc.Kill() } catch {}
            throw "Process timed out after ${TimeoutMs}ms: $Exe $($psi.Arguments)"
        }
        return $proc.ExitCode
    } finally {
        $proc.Dispose()
    }
}

function Read-IniText([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -ge 2 -and $bytes[0] -eq 0xFF -and $bytes[1] -eq 0xFE) {
        return [System.Text.Encoding]::Unicode.GetString($bytes, 2, $bytes.Length - 2)
    }
    return [System.Text.Encoding]::Default.GetString($bytes)
}

function New-SyntheticPngBytes([System.Drawing.Color]$Color) {
    $bmp = New-Object System.Drawing.Bitmap(16, 16)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try { $g.Clear($Color) } finally { $g.Dispose() }
        $ms = New-Object System.IO.MemoryStream
        try {
            $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
            return $ms.ToArray()
        } finally { $ms.Dispose() }
    } finally { $bmp.Dispose() }
}

function Write-SyntheticIco([string]$Path, [byte[]]$PngBytes) {
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    try {
        $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]1)
        $bw.Write([byte]16); $bw.Write([byte]16); $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([uint16]1); $bw.Write([uint16]32)
        $bw.Write([uint32]$PngBytes.Length); $bw.Write([uint32]22)
        $bw.Write($PngBytes)
        [System.IO.File]::WriteAllBytes($Path, $ms.ToArray())
    } finally { $bw.Dispose(); $ms.Dispose() }
}

function New-SyntheticIconDll([string]$DllPath, [string]$WorkDir, [byte[]]$PngBytes, [int]$Count = 2) {
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    $writeResHeader = {
        param([uint32]$DataSize, [uint16]$Type, [uint16]$Name, [uint16]$Flags)
        $bw.Write($DataSize); $bw.Write([uint32]32)
        $bw.Write([uint16]0xFFFF); $bw.Write($Type)
        $bw.Write([uint16]0xFFFF); $bw.Write($Name)
        $bw.Write([uint32]0); $bw.Write($Flags); $bw.Write([uint16]0); $bw.Write([uint32]0); $bw.Write([uint32]0)
    }
    try {
        & $writeResHeader 0 0 0 0
        for ($i = 1; $i -le $Count; $i++) {
            & $writeResHeader ([uint32]$PngBytes.Length) 3 ([uint16]$i) 0x1030
            $bw.Write($PngBytes)
            $pad = (4 - ($PngBytes.Length % 4)) % 4
            if ($pad -gt 0) { $bw.Write((New-Object byte[] $pad)) }

            $gms = New-Object System.IO.MemoryStream
            $gbw = New-Object System.IO.BinaryWriter($gms)
            try {
                $gbw.Write([uint16]0); $gbw.Write([uint16]1); $gbw.Write([uint16]1)
                $gbw.Write([byte]16); $gbw.Write([byte]16); $gbw.Write([byte]0); $gbw.Write([byte]0)
                $gbw.Write([uint16]1); $gbw.Write([uint16]32)
                $gbw.Write([uint32]$PngBytes.Length); $gbw.Write([uint16]$i)
                $grp = $gms.ToArray()
            } finally { $gbw.Dispose(); $gms.Dispose() }

            & $writeResHeader ([uint32]$grp.Length) 14 ([uint16]$i) 0x1030
            $bw.Write($grp)
            $gpad = (4 - ($grp.Length % 4)) % 4
            if ($gpad -gt 0) { $bw.Write((New-Object byte[] $gpad)) }
        }
        $resFile = Join-Path $WorkDir 'synth.res'
        $emptyCs = Join-Path $WorkDir 'empty.cs'
        [System.IO.File]::WriteAllBytes($resFile, $ms.ToArray())
        if (-not (Test-Path -LiteralPath $emptyCs)) { [System.IO.File]::WriteAllText($emptyCs, '') }
        & $csc /nologo /target:library "/win32res:$resFile" "/out:$DllPath" $emptyCs
        if ($LASTEXITCODE -ne 0) { throw "Failed to build synthetic DLL: $DllPath" }
    } finally { $bw.Dispose(); $ms.Dispose() }
}

Write-Host '=== 1. PowerShell 5.1 AST syntax checks ==='
foreach ($psFile in @($buildScript, $selfScript)) {
    $parseErrors = $null
    [System.Management.Automation.Language.Parser]::ParseFile($psFile, [ref]$null, [ref]$parseErrors) | Out-Null
    Assert-Equal $parseErrors.Count 0 "PS 5.1 AST parse clean: $(Split-Path -Leaf $psFile)"
}

Write-Host '=== 2. Cross-file contract parity ==='
$expectedColors = @('Yellow','Orange','Red','Pink','Purple','Blue','Teal','Green','Brown','Gray','White','Black')
$pyText = Get-Content -LiteralPath (Join-Path $srcDir 'build_icons.py') -Raw
$fcText = Get-Content -LiteralPath (Join-Path $srcDir 'FolderColor.cs') -Raw
$ipText = Get-Content -LiteralPath (Join-Path $srcDir 'IconPicker.cs') -Raw
$bsText = Get-Content -LiteralPath $buildScript -Raw

$pyColorBlock = [regex]::Match($pyText, 'COLORS\s*=\s*\{(?<body>.*?)\}', [System.Text.RegularExpressions.RegexOptions]::Singleline).Groups['body'].Value
$pyColors = @([regex]::Matches($pyColorBlock, "'([A-Za-z]+)'\s*:") | ForEach-Object { $_.Groups[1].Value })
$fcColorBlock = [regex]::Match($fcText, 'Colors\s*=\s*\{(?<body>.*?)\}', [System.Text.RegularExpressions.RegexOptions]::Singleline).Groups['body'].Value
$fcColors = @([regex]::Matches($fcColorBlock, '"([A-Za-z]+)"') | ForEach-Object { $_.Groups[1].Value })
$ipColorBlock = [regex]::Match($ipText, '(?:FolderColors|colors)\s*=\s*(?:new\[\]\s*)?\{(?<body>.*?)\}', [System.Text.RegularExpressions.RegexOptions]::Singleline).Groups['body'].Value
$ipColors = @([regex]::Matches($ipColorBlock, '"([A-Za-z]+)"') | ForEach-Object { $_.Groups[1].Value } | Where-Object { $_ -ne 'Plain colors' })

Assert-Equal ($pyColors -join ',') ($expectedColors -join ',') '12 colors match in build_icons.py'
Assert-Equal ($fcColors -join ',') ($expectedColors -join ',') '12 colors match in FolderColor.cs'
Assert-Equal ($ipColors -join ',') ($expectedColors -join ',') '12 colors match in IconPicker.cs'

Assert-True ($pyText -match '1 Win11 Folders' -and $fcText -match '1 Win11 Folders' -and $ipText -match '1 Win11 Folders') 'Pack folder "1 Win11 Folders" in sync'
Assert-True ($pyText -match 'Plain colors' -and $fcText -match 'Plain colors' -and $ipText -match 'Plain colors') 'Pack folder "Plain colors" in sync'
Assert-True ($pyText -match '2 Colorful 3D' -and $ipText -match '2 Colorful 3D') 'Pack folder "2 Colorful 3D" in sync'
Assert-True ($pyText -match '3 Windows Native' -and $ipText -match '3 Windows Native') 'Pack folder "3 Windows Native" in sync'
Assert-True ($pyText -match 'Folders - ' -and $fcText -match 'Folders - ') 'DLL naming "Folders - <Color>.dll" in sync'
Assert-True ($bsText -match 'Folder color menu' -and $ipText -match 'Folder color menu') '"Folder color menu" in sync between build.ps1 and IconPicker.cs'
Assert-True ($fcText -match 'SetValue\("MultiSelectModel",\s*"Single"\)') 'FolderColor.cs sets MultiSelectModel = "Single" on Change icon verb'

Write-Host '=== 3. build.ps1 guard checks ==='
$tmpRoot = Join-Path $env:TEMP ("wip-ci-{0}-{1}" -f $PID, [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $tmpRoot -Force | Out-Null

try {
    $existingDir = Join-Path $tmpRoot 'already-exists'
    New-Item -ItemType Directory -Path $existingDir -Force | Out-Null
    $refusedExisting = $false
    try { & $buildScript -Output $existingDir } catch { $refusedExisting = ($_.Exception.Message -like '*already exists*') }
    Assert-True $refusedExisting 'build.ps1 refuses existing -Output'

    $refusedRoot = $false
    try { & $buildScript -Output 'C:\' } catch { $refusedRoot = ($_.Exception.Message -like '*drive root*') }
    Assert-True $refusedRoot 'build.ps1 refuses drive root (C:\)'

    $refusedUnc = $false
    try { & $buildScript -Output '\\server\share' } catch { $refusedUnc = ($_.Exception.Message -like '*UNC root*' -or $_.Exception.Message -like '*parent folder*') }
    Assert-True $refusedUnc 'build.ps1 refuses UNC root (\\server\share)'
    Assert-True ($bsText -match '\[switch\]\$NoLibraries') 'build.ps1 defines -NoLibraries switch'

    Write-Host '=== 3b. build_icons.py safe_segment / traversal & PIL checks ==='
    $pyExe = $null
    $venvPy = Join-Path $repoRoot '.build\venv\Scripts\python.exe'
    if (Test-Path -LiteralPath $venvPy) {
        $pyExe = $venvPy
    } elseif (Get-Command python -ErrorAction SilentlyContinue) {
        $pyExe = 'python'
    }
    Assert-True ([bool]$pyExe) 'Python interpreter available for build_icons.py guard checks'
    $pyGuardScript = @'
import io, pathlib, struct, sys, types
sys.path.insert(0, sys.argv[1])
if 'resvg_py' not in sys.modules:
    sys.modules['resvg_py'] = types.ModuleType('resvg_py')

has_pil = False
try:
    from PIL import Image, ImageDraw, ImageFont  # noqa: F401
    has_pil = True
except ImportError:
    pil = types.ModuleType('PIL')
    pil.Image = types.ModuleType('PIL.Image')
    pil.ImageDraw = types.ModuleType('PIL.ImageDraw')
    pil.ImageFont = types.ModuleType('PIL.ImageFont')
    sys.modules['PIL'] = pil

import build_icons

for ok in ('Smileys and Emotion', 'Grinning face', '1st place medal', 'Mrs. Claus'):
    assert build_icons.safe_segment(ok, 'test') == ok

bad_values = [
    '', '   ', '.', '..', '..\\Startup', 'a/b', 'a\\b', 'C:foo',
    'a<b', 'a>b', 'a|b', 'a?b', 'a*b', 'a"b', 'bad\x00name', 'bad\nname',
    'CON', 'nul', 'COM1', 'LPT9', 'con.ico', 'foo.', 'bar ',
]
for bad in bad_values:
    try:
        build_icons.safe_segment(bad, 'test')
    except ValueError:
        pass
    else:
        raise AssertionError(f'Expected ValueError for {bad!r}')

base = pathlib.Path(sys.argv[2])
assert build_icons.ensure_child(base, 'Smileys and Emotion') == base / 'Smileys and Emotion'
for bad in ('..', '..\\escape', 'sub/dir', 'C:\\Windows'):
    try:
        build_icons.ensure_child(base, bad)
    except ValueError:
        pass
    else:
        raise AssertionError(f'Expected ValueError from ensure_child for {bad!r}')

if not has_pil:
    print('  SKIP: Pillow (PIL) not installed; skipping build_icons.py synthetic PIL subchecks')
else:
    # 1. zero_transparent_rgb: zeroes RGB where alpha == 0, preserves alpha > 0 bit-for-bit
    im_z = Image.new('RGBA', (4, 4), (10, 20, 30, 255))
    im_z.putpixel((0, 0), (123, 45, 67, 0))
    im_z.putpixel((1, 0), (200, 100, 50, 1))
    cleaned = build_icons.zero_transparent_rgb(im_z)
    assert cleaned.getpixel((0, 0)) == (0, 0, 0, 0)
    assert cleaned.getpixel((1, 0)) == (200, 100, 50, 1)
    assert cleaned.getpixel((2, 0)) == (10, 20, 30, 255)

    # 2. recolor: None keeps yellow & zeroes transparent RGB; Blue shifts hue & preserves alpha
    im_y = Image.new('RGBA', (8, 8), (245, 195, 50, 255))
    im_y.putpixel((0, 0), (120, 80, 40, 0))
    im_y.putpixel((1, 0), (245, 195, 50, 128))
    rec_none = build_icons.recolor(im_y, None)
    assert rec_none.getpixel((0, 0)) == (0, 0, 0, 0)
    assert rec_none.getpixel((4, 4)) == (245, 195, 50, 255)
    rec_blue = build_icons.recolor(im_y, build_icons.COLORS['Blue'])
    assert rec_blue.getpixel((0, 0)) == (0, 0, 0, 0)
    assert rec_blue.getpixel((1, 0))[3] == 128
    br, bg, bb, ba = rec_blue.getpixel((4, 4))
    assert ba == 255 and bb > br, f'Expected bluish pixel from recolor(Blue), got {(br, bg, bb, ba)}'

    # 3. from_image: without and with raw_png_256 passthrough (and non-256 fallback)
    im256 = Image.new('RGBA', (256, 256), (40, 140, 220, 255))
    im256.putpixel((0, 0), (99, 88, 77, 0))
    frames_no_pass, thumb64 = build_icons.from_image(im256)
    assert set(frames_no_pass.keys()) == set(build_icons.SIZES)
    assert thumb64.size == (64, 64) and thumb64.mode == 'RGBA'
    assert frames_no_pass[256][0] == 32 and frames_no_pass[256][1][:8] == b'\x89PNG\r\n\x1a\n'
    with Image.open(io.BytesIO(frames_no_pass[256][1])) as dec256:
        assert dec256.convert('RGBA').getpixel((0, 0)) == (0, 0, 0, 0)

    raw_buf = io.BytesIO()
    im256.save(raw_buf, 'PNG', compress_level=1)
    raw_png = raw_buf.getvalue()
    frames_pass, thumb64_pass = build_icons.from_image(im256, raw_png_256=raw_png)
    assert set(frames_pass.keys()) == set(build_icons.SIZES)
    assert thumb64_pass.size == (64, 64)
    assert frames_pass[256] == (32, raw_png), 'Expected exact raw_png_256 passthrough for 256x256 RGBA'

    im_rect = Image.new('RGBA', (32, 16), (200, 60, 80, 255))
    frames_rect, _ = build_icons.from_image(im_rect, raw_png_256=raw_png)
    assert frames_rect[256][1] != raw_png, 'Non-256x256 image must not pass through raw_png_256'

    # 4. write_ico round-trip: verify header, directory entries, and byte-exact payloads
    ico_frames = {16: frames_pass[16], 32: frames_pass[32], 256: frames_pass[256]}
    ico_path = base / 'synth_roundtrip.ico'
    build_icons.write_ico(ico_path, ico_frames)
    raw_ico = ico_path.read_bytes()
    assert struct.unpack_from('<HHH', raw_ico, 0) == (0, 1, 3)
    seen_sizes = []
    for idx in range(3):
        ew, eh, _, _, planes, bits, size, off = struct.unpack_from('<BBBBHHII', raw_ico, 6 + idx * 16)
        dim = ew or 256
        assert eh == ew and planes == 1 and bits == 32
        assert raw_ico[off:off + size] == ico_frames[dim][1]
        seen_sizes.append(dim)
    assert seen_sizes == [16, 32, 256]
    with Image.open(ico_path) as opened_ico:
        opened_ico.load()

    # 5. decode direct-PNG path (passes PNG BytesIO directly without 22-byte synthetic ICO wrapper)
    png32 = ico_frames[32][1]
    opened_prefixes = []
    orig_open = Image.open
    def spy_open(fp, *args, **kwargs):
        pos = fp.tell()
        opened_prefixes.append(fp.read(8))
        fp.seek(pos)
        return orig_open(fp, *args, **kwargs)
    Image.open = spy_open
    try:
        dec = build_icons.decode(32, 32, png32)
    finally:
        Image.open = orig_open
    assert dec.mode == 'RGBA' and dec.size == (32, 32)
    assert dec.getpixel((16, 16)) == (40, 140, 220, 255)
    assert opened_prefixes == [b'\x89PNG\r\n\x1a\n'], f'Expected direct PNG decode, got {opened_prefixes!r}'
    print('  PASS: build_icons.py synthetic PIL subchecks (zero_transparent_rgb, recolor, from_image passthrough, write_ico, decode)')
'@
    $pyGuardFile = Join-Path $tmpRoot 'test_build_guards.py'
    [System.IO.File]::WriteAllText($pyGuardFile, $pyGuardScript, (New-Object System.Text.UTF8Encoding($false)))
    & $pyExe $pyGuardFile $srcDir $tmpRoot
    Assert-Equal $LASTEXITCODE 0 'build_icons.py safe_segment, ensure_child, and PIL subchecks passed'

    Write-Host '=== 4. Compile FolderColor.exe into synthetic mini-pack ==='
    Assert-True (Test-Path -LiteralPath $csc) "C# compiler exists: $csc"
    $pack = Join-Path $tmpRoot 'Mini Pack'
    $menu = Join-Path $pack 'Folder color menu'
    $plainDir = Join-Path $pack '1 Win11 Folders\Plain colors'
    $libsDir = Join-Path $pack 'Libraries'
    $workDir = Join-Path $tmpRoot 'work'
    foreach ($d in @($menu, $plainDir, $libsDir, $workDir)) {
        New-Item -ItemType Directory -Path $d -Force | Out-Null
    }

    Add-Type -AssemblyName System.Drawing
    $pngBytes = New-SyntheticPngBytes ([System.Drawing.Color]::DodgerBlue)
    foreach ($c in $expectedColors) {
        Write-SyntheticIco (Join-Path $plainDir "$c.ico") $pngBytes
        $colDir = Join-Path $pack "1 Win11 Folders\$c"
        New-Item -ItemType Directory -Path $colDir -Force | Out-Null
        Write-SyntheticIco (Join-Path $colDir 'Code.ico') $pngBytes
    }
    $unicodeIco = Join-Path $pack '1 Win11 Folders\Blue\Ünicode-★.ico'
    Write-SyntheticIco $unicodeIco $pngBytes
    New-SyntheticIconDll (Join-Path $libsDir 'Folders - Blue.dll') $workDir $pngBytes 2
    New-SyntheticIconDll (Join-Path $libsDir 'Folders - Green.dll') $workDir $pngBytes 2

    $exe = Join-Path $menu 'FolderColor.exe'
    & $csc -nologo -warn:4 -warnaserror+ -optimize+ -target:winexe "-out:$exe" `
        '-r:System.Windows.Forms.dll' '-r:System.Drawing.dll' '-r:System.Core.dll' `
        (Join-Path $srcDir 'FolderColor.cs') (Join-Path $srcDir 'IconPicker.cs')
    Assert-Equal $LASTEXITCODE 0 'csc.exe compiles cleanly (-warn:4 -warnaserror+ -optimize+, no Microsoft.CSharp.dll)'

    Write-Host '=== 5. CLI behavior tests (5s timeout per call) ==='
    Assert-Equal (Invoke-ExeWithTimeout $exe @()) 2 'Bad args (no args) returns exit code 2'
    Assert-Equal (Invoke-ExeWithTimeout $exe @('set', 'default', 'notanumber', $tmpRoot)) 2 'Bad set index returns exit code 2'

    # Apply color -> keep symbol (.ico) -> reset
    $f1 = Join-Path $tmpRoot 'FolderBasic'
    New-Item -ItemType Directory -Path $f1 -Force | Out-Null
    Assert-Equal (Invoke-ExeWithTimeout $exe @('Blue', $f1)) 0 'Apply Blue color to folder'
    $ini1 = Join-Path $f1 'desktop.ini'
    Assert-True (Test-Path -LiteralPath $ini1) 'desktop.ini created'
    $iniAttrs = (Get-Item -LiteralPath $ini1 -Force).Attributes
    Assert-True ([bool]($iniAttrs -band [System.IO.FileAttributes]::Hidden) -and [bool]($iniAttrs -band [System.IO.FileAttributes]::System)) 'desktop.ini has Hidden+System'
    $f1Attrs = (Get-Item -LiteralPath $f1 -Force).Attributes
    Assert-True ([bool]($f1Attrs -band [System.IO.FileAttributes]::ReadOnly)) 'Folder has ReadOnly attribute'
    $txt1 = Read-IniText $ini1
    Assert-True ($txt1 -like '*1 Win11 Folders\Plain colors\Blue.ico,0*') 'IconResource set to Blue.ico,0'
    Assert-True ($txt1 -like '*Original=*') '[IconPack] Original recorded'

    # Keep symbol (.ico)
    $blueCode = Join-Path $pack '1 Win11 Folders\Blue\Code.ico'
    Assert-Equal (Invoke-ExeWithTimeout $exe @('set', $blueCode, '0', $f1)) 0 'Set Blue\Code.ico on folder'
    Assert-Equal (Invoke-ExeWithTimeout $exe @('Red', $f1)) 0 'Recolor folder keeping .ico symbol'
    Assert-True ((Read-IniText $ini1) -like '*1 Win11 Folders\Red\Code.ico,0*') 'Kept Code.ico symbol under Red'

    # Keep symbol (.dll)
    $blueDll = Join-Path $libsDir 'Folders - Blue.dll'
    Assert-Equal (Invoke-ExeWithTimeout $exe @('set', $blueDll, '1', $f1)) 0 'Set Folders - Blue.dll,1 on folder'
    Assert-Equal (Invoke-ExeWithTimeout $exe @('Green', $f1)) 0 'Recolor folder keeping .dll symbol and index'
    Assert-True ((Read-IniText $ini1) -like '*Libraries\Folders - Green.dll,1*') 'Kept DLL symbol index 1 under Green'

    # Reset to default (empty Original -> desktop.ini deleted and folder ReadOnly cleared)
    Assert-Equal (Invoke-ExeWithTimeout $exe @('reset', $f1)) 0 'Reset folder to default'
    Assert-True (-not (Test-Path -LiteralPath $ini1)) 'Reset deleted empty desktop.ini'
    $f1ResetAttrs = (Get-Item -LiteralPath $f1 -Force).Attributes
    Assert-True (-not [bool]($f1ResetAttrs -band [System.IO.FileAttributes]::ReadOnly)) 'Reset cleared ReadOnly attribute on folder'

    # Reset keeps desktop.ini and ReadOnly when non-icon settings (InfoTip) are present
    $fKeepIni = Join-Path $tmpRoot 'FolderKeepIni'
    New-Item -ItemType Directory -Path $fKeepIni -Force | Out-Null
    $iniKeep = Join-Path $fKeepIni 'desktop.ini'
    [System.IO.File]::WriteAllText($iniKeep, "[.ShellClassInfo]`r`nInfoTip=Keep me`r`n")
    [System.IO.File]::SetAttributes($iniKeep, [System.IO.FileAttributes]::Hidden -bor [System.IO.FileAttributes]::System)
    [System.IO.File]::SetAttributes($fKeepIni, (Get-Item -LiteralPath $fKeepIni -Force).Attributes -bor [System.IO.FileAttributes]::ReadOnly)
    Assert-Equal (Invoke-ExeWithTimeout $exe @('Blue', $fKeepIni)) 0 'Apply Blue on folder with InfoTip desktop.ini'
    Assert-Equal (Invoke-ExeWithTimeout $exe @('reset', $fKeepIni)) 0 'Reset folder with InfoTip desktop.ini'
    Assert-True (Test-Path -LiteralPath $iniKeep) 'Reset kept desktop.ini when InfoTip is present'
    $txtKeep = Read-IniText $iniKeep
    Assert-True ($txtKeep -like '*InfoTip=Keep me*') 'Reset preserved InfoTip=Keep me in desktop.ini'
    Assert-True ($txtKeep -notlike '*IconResource=*' -and $txtKeep -notlike '*`[IconPack`]*') 'Reset cleared IconResource and [IconPack] while keeping InfoTip'
    $keepAttrs = (Get-Item -LiteralPath $fKeepIni -Force).Attributes
    Assert-True ([bool]($keepAttrs -band [System.IO.FileAttributes]::ReadOnly)) 'Folder with InfoTip desktop.ini still has ReadOnly attribute'

    # Symlink / reparse-point guard check on desktop.ini
    $fSym = Join-Path $tmpRoot 'FolderSymlink'
    New-Item -ItemType Directory -Path $fSym -Force | Out-Null
    $symTarget = Join-Path $tmpRoot 'symlink-target.txt'
    $symOriginal = 'DO NOT MODIFY SYMLINK TARGET'
    [System.IO.File]::WriteAllText($symTarget, $symOriginal)
    $iniSym = Join-Path $fSym 'desktop.ini'
    $symCreated = $false
    try {
        New-Item -ItemType SymbolicLink -Path $iniSym -Target $symTarget -ErrorAction Stop | Out-Null
        $symCreated = $true
    } catch {
        Write-Host "  SKIP: Symlink creation unavailable on this host ($($_.Exception.Message))"
    }
    if ($symCreated) {
        try {
            $rcSym = Invoke-ExeWithTimeout $exe @('Blue', $fSym) -DismissDialog
            Assert-True ($rcSym -ne 0) "Symlink desktop.ini rejected by FolderColor.exe (exit=$rcSym)"
            Assert-Equal ([System.IO.File]::ReadAllText($symTarget)) $symOriginal 'Symlink target file untouched after rejection'
        } finally {
            if (Test-Path -LiteralPath $iniSym) { [System.IO.File]::Delete($iniSym) }
        }
    }

    # Restore pre-existing custom icon on read-only desktop.ini
    $f2 = Join-Path $tmpRoot 'FolderPreExisting'
    New-Item -ItemType Directory -Path $f2 -Force | Out-Null
    $ini2 = Join-Path $f2 'desktop.ini'
    $origIcon = '%SystemRoot%\system32\imageres.dll,-112'
    [System.IO.File]::WriteAllText($ini2, "[.ShellClassInfo]`r`nIconResource=$origIcon`r`n")
    [System.IO.File]::SetAttributes($ini2, [System.IO.FileAttributes]::ReadOnly -bor [System.IO.FileAttributes]::Hidden -bor [System.IO.FileAttributes]::System)
    Assert-Equal (Invoke-ExeWithTimeout $exe @('Purple', $f2)) 0 'Apply Purple on folder with read-only custom desktop.ini'
    Assert-Equal (Invoke-ExeWithTimeout $exe @('Teal', $f2)) 0 'Apply Teal second time (preserves original)'
    Assert-Equal (Invoke-ExeWithTimeout $exe @('reset', $f2)) 0 'Reset folder with pre-existing custom icon'
    $txt2 = Read-IniText $ini2
    Assert-True ($txt2 -like "*$origIcon*") "Restored pre-existing custom icon ($origIcon)"
    Assert-True ($txt2 -notlike '*`[IconPack`]*') 'Removed [IconPack] section after restore'

    # Unicode folder + Unicode icon path -> UTF-16 LE BOM
    $fUni = Join-Path $tmpRoot 'Földer-日本語'
    New-Item -ItemType Directory -Path $fUni -Force | Out-Null
    Assert-Equal (Invoke-ExeWithTimeout $exe @('set', $unicodeIco, '0', $fUni)) 0 'Apply Unicode icon to Unicode folder'
    $iniUni = Join-Path $fUni 'desktop.ini'
    $uniBytes = [System.IO.File]::ReadAllBytes($iniUni)
    Assert-True ($uniBytes.Length -ge 2 -and $uniBytes[0] -eq 0xFF -and $uniBytes[1] -eq 0xFE) 'Unicode desktop.ini written with UTF-16 LE BOM'
    Assert-True ((Read-IniText $iniUni) -like '*Ünicode-★.ico,0*') 'Unicode icon path preserved in desktop.ini'

    # TODO #1: .lnk original-icon restore (custom icon + default icon)
    $wsh = New-Object -ComObject WScript.Shell
    $mapFile = Join-Path $menu 'shortcut-originals.txt'

    $lnkCustom = Join-Path $tmpRoot 'CustomShortcut.lnk'
    $s1 = $wsh.CreateShortcut($lnkCustom)
    $s1.TargetPath = $env:ComSpec
    $s1.IconLocation = 'shell32.dll,43'
    $s1.Save()

    $icoA = Join-Path $plainDir 'Blue.ico'
    $icoB = Join-Path $plainDir 'Red.ico'
    Assert-Equal (Invoke-ExeWithTimeout $exe @('set', $icoA, '0', $lnkCustom)) 0 'Apply pack icon #1 to custom .lnk'
    Assert-Equal (Invoke-ExeWithTimeout $exe @('set', $icoB, '0', $lnkCustom)) 0 'Apply pack icon #2 to custom .lnk'
    Assert-True (Test-Path -LiteralPath $mapFile) 'shortcut-originals.txt created for .lnk'
    Assert-Equal (Invoke-ExeWithTimeout $exe @('set', 'default', '0', $lnkCustom)) 0 'Reset custom .lnk to original icon'
    $s1After = $wsh.CreateShortcut($lnkCustom)
    Assert-True ($s1After.IconLocation -match '(?i)shell32\.dll,43$') "Custom .lnk restored to shell32.dll,43 (actual: $($s1After.IconLocation))"
    $mapAfter1 = if (Test-Path -LiteralPath $mapFile) { [System.IO.File]::ReadAllText($mapFile) } else { '' }
    Assert-True ($mapAfter1 -notlike '*CustomShortcut.lnk*') 'Custom .lnk entry removed from shortcut-originals.txt after reset'

    $lnkDefault = Join-Path $tmpRoot 'DefaultShortcut.lnk'
    $s2 = $wsh.CreateShortcut($lnkDefault)
    $s2.TargetPath = $env:ComSpec
    $s2.Save()
    Assert-Equal (Invoke-ExeWithTimeout $exe @('set', $icoA, '0', $lnkDefault)) 0 'Apply pack icon to default .lnk'
    Assert-Equal (Invoke-ExeWithTimeout $exe @('set', 'default', '0', $lnkDefault)) 0 'Reset default .lnk'
    $s2After = $wsh.CreateShortcut($lnkDefault)
    Assert-True ($s2After.IconLocation -eq ',0' -or $s2After.IconLocation -eq '') "Default .lnk returned to default (actual: $($s2After.IconLocation))"
    $mapAfter2 = if (Test-Path -LiteralPath $mapFile) { [System.IO.File]::ReadAllText($mapFile) } else { '' }
    Assert-True ($mapAfter2 -notlike '*DefaultShortcut.lnk*') 'Default .lnk entry removed from shortcut-originals.txt after reset'

    Write-Host '=== 6. Security & edge-case regression tests ==='
    # Bare drive spec / "C:\" quoting bug must NOT mutate CWD
    $cwdProbe = Join-Path $tmpRoot 'CwdProbe'
    New-Item -ItemType Directory -Path $cwdProbe -Force | Out-Null
    $rcDriveBare = Invoke-ExeWithTimeout $exe @('Blue', 'C:') -WorkingDirectory $cwdProbe -DismissDialog
    Assert-True ($rcDriveBare -ne 0) "Bare drive spec 'C:' rejected (exit=$rcDriveBare)"
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $cwdProbe 'desktop.ini'))) "Bare drive spec 'C:' did not mutate CWD"
    $rcDriveQuoted = Invoke-ExeWithTimeout $exe @('Blue', 'C:"') -WorkingDirectory $cwdProbe -DismissDialog
    Assert-True ($rcDriveQuoted -ne 0) "Quoted drive root C:`" rejected (exit=$rcDriveQuoted)"
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $cwdProbe 'desktop.ini'))) 'Quoted drive root C:" did not mutate CWD'

    # INI injection (\r\n) in 'set' icon arg rejected and desktop.ini untouched
    $fIniInj = Join-Path $tmpRoot 'FolderIniInj'
    New-Item -ItemType Directory -Path $fIniInj -Force | Out-Null
    $maliciousIcon = "C:\fake.ico`r`nCLSID={00000000-0000-0000-0000-000000000000}"
    $rcIniInj = Invoke-ExeWithTimeout $exe @('set', $maliciousIcon, '0', $fIniInj) -DismissDialog
    Assert-True ($rcIniInj -ne 0) "INI injection in set icon arg rejected (exit=$rcIniInj)"
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $fIniInj 'desktop.ini'))) 'desktop.ini untouched after rejected INI injection'

    # Non-.lnk file passed to 'set' rejected cleanly
    $nonLnkFile = Join-Path $tmpRoot 'plain-file.txt'
    [System.IO.File]::WriteAllText($nonLnkFile, 'not a shortcut')
    $rcNonLnk = Invoke-ExeWithTimeout $exe @('set', $icoA, '0', $nonLnkFile) -DismissDialog
    Assert-True ($rcNonLnk -ne 0) "Non-.lnk file rejected by set (exit=$rcNonLnk)"

    # Crafted .lnk with \r\n in IconLocation must NOT inject forged records into shortcut-originals.txt
    $lnkInj = Join-Path $tmpRoot 'InjectedShortcut.lnk'
    $sInj = $wsh.CreateShortcut($lnkInj)
    $sInj.TargetPath = $env:ComSpec
    $forgedTarget = 'C:\Forged\Victim.lnk'
    $sInj.IconLocation = "shell32.dll`r`n$forgedTarget`tC:\evil.ico,0"
    $sInj.Save()
    Assert-Equal (Invoke-ExeWithTimeout $exe @('set', $icoA, '0', $lnkInj)) 0 'Apply pack icon to crafted .lnk with CRLF IconLocation'
    Assert-True (Test-Path -LiteralPath $mapFile) 'shortcut-originals.txt exists after crafted .lnk'
    $mapLines = @([System.IO.File]::ReadAllLines($mapFile) | Where-Object { $_.Length -gt 0 })
    $forgedLines = @($mapLines | Where-Object { $_.StartsWith($forgedTarget + "`t", [System.StringComparison]::OrdinalIgnoreCase) })
    Assert-Equal $forgedLines.Count 0 'Crafted .lnk CRLF IconLocation did not inject forged record into shortcut-originals.txt'
    Assert-Equal (Invoke-ExeWithTimeout $exe @('set', 'default', '0', $lnkInj)) 0 'Reset crafted .lnk cleanly'

    Write-Host '=== 7. Headless IconPicker unit tests ==='
    $pickerHarnessDir = Join-Path $tmpRoot 'picker-tests'
    $pickerWorkDir = Join-Path $pickerHarnessDir 'data'
    New-Item -ItemType Directory -Path $pickerWorkDir -Force | Out-Null
    $pickerTestCs = Join-Path $pickerHarnessDir 'IconPickerTests.cs'
    $pickerTestExe = Join-Path $pickerHarnessDir 'IconPickerTests.exe'
    $pickerTestSource = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class FolderColor
{
    public static int PickIconDlg(IntPtr o, StringBuilder p, uint s, ref int i)
    {
        return 0;
    }
}

static class IconPickerTestRunner
{
    struct Pbgra
    {
        public byte B, G, R, A;
    }

    static int passedCount;
    static StreamWriter logWriter;

    static void LogLine(string line)
    {
        Console.WriteLine(line);
        if (logWriter != null) logWriter.WriteLine(line);
    }

    static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    static void RunTest(string name, Action test)
    {
        test();
        passedCount++;
        LogLine("  PASS: " + name);
    }

    static bool IsDisposed(Bitmap bmp)
    {
        try
        {
            int w = bmp.Width;
            return w < 0;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    static Pbgra ReadPbgraPixel(Bitmap bmp, int x, int y)
    {
        var rect = new Rectangle(x, y, 1, 1);
        BitmapData bd = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            byte[] px = new byte[4];
            Marshal.Copy(bd.Scan0, px, 0, 4);
            return new Pbgra { B = px[0], G = px[1], R = px[2], A = px[3] };
        }
        finally
        {
            bmp.UnlockBits(bd);
        }
    }

    static bool Near(int actual, int expected, int tol)
    {
        return Math.Abs(actual - expected) <= tol;
    }

    static void AssertReturnsNull(string file, int size, string label)
    {
        using (Bitmap bmp = IconLoader.LoadThumbnail(file, size))
        {
            Assert(bmp == null, label);
        }
    }

    static byte[] BuildSolidPngBytes(int w, int h, byte r, byte g, byte b, byte a)
    {
        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
        {
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] row = new byte[w * 4];
                for (int x = 0; x < w; x++)
                {
                    int o = x * 4;
                    row[o] = b;
                    row[o + 1] = g;
                    row[o + 2] = r;
                    row[o + 3] = a;
                }
                for (int y = 0; y < h; y++)
                    Marshal.Copy(row, 0, IntPtr.Add(bd.Scan0, y * bd.Stride), row.Length);
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }
    }

    static byte[] WrapIcoPayload(byte dirW, byte dirH, ushort bpp, byte[] payload)
    {
        using (var ms = new MemoryStream(22 + payload.Length))
        using (var bw = new BinaryWriter(ms))
        {
            bw.Write((ushort)0);
            bw.Write((ushort)1);
            bw.Write((ushort)1);
            bw.Write(dirW);
            bw.Write(dirH);
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((ushort)1);
            bw.Write(bpp);
            bw.Write((uint)payload.Length);
            bw.Write((uint)22);
            bw.Write(payload);
            bw.Flush();
            return ms.ToArray();
        }
    }

    static byte[] BuildDib32Ico(
        int w, int h,
        byte topR, byte topG, byte topB, byte topA,
        byte botR, byte botG, byte botB, byte botA,
        bool maskBottomTransparent)
    {
        int xorBytes = w * h * 4;
        int andStride = ((w + 31) / 32) * 4;
        int andBytes = andStride * h;
        byte[] dib = new byte[40 + xorBytes + andBytes];
        using (var ms = new MemoryStream(dib))
        using (var bw = new BinaryWriter(ms))
        {
            bw.Write((int)40);
            bw.Write((int)w);
            bw.Write((int)(h * 2));
            bw.Write((ushort)1);
            bw.Write((ushort)32);
            bw.Write((uint)0);
            bw.Write((uint)(xorBytes + andBytes));
            bw.Write((int)0);
            bw.Write((int)0);
            bw.Write((uint)0);
            bw.Write((uint)0);

            int half = h / 2;
            for (int fileRow = 0; fileRow < h; fileRow++)
            {
                bool isTopHalf = fileRow >= half;
                byte b = isTopHalf ? topB : botB;
                byte g = isTopHalf ? topG : botG;
                byte r = isTopHalf ? topR : botR;
                byte a = isTopHalf ? topA : botA;
                for (int x = 0; x < w; x++)
                {
                    bw.Write(b);
                    bw.Write(g);
                    bw.Write(r);
                    bw.Write(a);
                }
            }

            for (int fileRow = 0; fileRow < h; fileRow++)
            {
                bool isBottomHalf = fileRow < half;
                byte maskByte = (maskBottomTransparent && isBottomHalf) ? (byte)0xFF : (byte)0x00;
                for (int col = 0; col < andStride; col++)
                    bw.Write(maskByte);
            }
            bw.Flush();
        }
        return WrapIcoPayload((byte)(w >= 256 ? 0 : w), (byte)(h >= 256 ? 0 : h), 32, dib);
    }

    static int CountPixelsNotColor(Bitmap bmp, Rectangle area, Color bg)
    {
        BitmapData bd = bmp.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int count = 0;
            byte[] row = new byte[area.Width * 4];
            for (int y = 0; y < area.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), row, 0, row.Length);
                for (int x = 0; x < area.Width; x++)
                {
                    int o = x * 4;
                    if (row[o] != bg.B || row[o + 1] != bg.G || row[o + 2] != bg.R)
                        count++;
                }
            }
            return count;
        }
        finally
        {
            bmp.UnlockBits(bd);
        }
    }

    static void DrainBatchDispose(List<DecodedThumb> batch)
    {
        for (int i = 0; i < batch.Count; i++)
        {
            if (batch[i].Bitmap != null)
                batch[i].Bitmap.Dispose();
        }
        batch.Clear();
    }

    static void TestPngExactAndDownscale(string dir)
    {
        string png48File = Path.Combine(dir, "png48_semi.ico");
        File.WriteAllBytes(png48File, WrapIcoPayload(48, 48, 32, BuildSolidPngBytes(48, 48, 200, 80, 40, 160)));

        using (Bitmap bmp = IconLoader.LoadThumbnail(png48File, 48))
        {
            Assert(bmp != null, "48->48 PNG returned null");
            Assert(bmp.PixelFormat == PixelFormat.Format32bppPArgb, "48->48 PixelFormat must be Format32bppPArgb");
            Assert(bmp.Width == 48 && bmp.Height == 48, "48->48 dimensions mismatch");
            Pbgra c = ReadPbgraPixel(bmp, 24, 24);
            Assert(Near(c.A, 160, 4) && Near(c.R, 125, 4) && Near(c.G, 50, 4) && Near(c.B, 25, 4),
                string.Format("48->48 center premultiplied pixel unexpected: RGBA=({0},{1},{2},{3})", c.R, c.G, c.B, c.A));
        }

        string png64File = Path.Combine(dir, "png64_solid.ico");
        File.WriteAllBytes(png64File, WrapIcoPayload(64, 64, 32, BuildSolidPngBytes(64, 64, 40, 180, 220, 255)));

        using (Bitmap bmp = IconLoader.LoadThumbnail(png64File, 40))
        {
            Assert(bmp != null, "64->40 PNG returned null");
            Assert(bmp.PixelFormat == PixelFormat.Format32bppPArgb, "64->40 PixelFormat must be Format32bppPArgb");
            Assert(bmp.Width == 40 && bmp.Height == 40, "64->40 dimensions mismatch");
            Pbgra c = ReadPbgraPixel(bmp, 20, 20);
            Assert(c.A == 255 && Near(c.R, 40, 4) && Near(c.G, 180, 4) && Near(c.B, 220, 4),
                string.Format("64->40 center pixel unexpected: RGBA=({0},{1},{2},{3})", c.R, c.G, c.B, c.A));
        }
    }

    static void TestPngNonSquareAspectRatio(string dir)
    {
        string pngRectFile = Path.Combine(dir, "png64x32.ico");
        File.WriteAllBytes(pngRectFile, WrapIcoPayload(64, 32, 32, BuildSolidPngBytes(64, 32, 20, 160, 90, 255)));

        using (Bitmap bmp = IconLoader.LoadThumbnail(pngRectFile, 48))
        {
            Assert(bmp != null, "64x32->48 PNG returned null");
            Assert(bmp.PixelFormat == PixelFormat.Format32bppPArgb, "64x32->48 PixelFormat must be Format32bppPArgb");
            Assert(bmp.Width == 48 && bmp.Height == 48, "64x32->48 dimensions mismatch");

            Pbgra top0 = ReadPbgraPixel(bmp, 24, 0);
            Pbgra top5 = ReadPbgraPixel(bmp, 24, 5);
            Pbgra bot42 = ReadPbgraPixel(bmp, 24, 42);
            Pbgra bot47 = ReadPbgraPixel(bmp, 24, 47);
            Pbgra mid = ReadPbgraPixel(bmp, 24, 24);

            Assert(top0.A == 0 && top5.A == 0,
                string.Format("64x32->48 top padding must be transparent: top0.A={0}, top5.A={1}", top0.A, top5.A));
            Assert(bot42.A == 0 && bot47.A == 0,
                string.Format("64x32->48 bottom padding must be transparent: bot42.A={0}, bot47.A={1}", bot42.A, bot47.A));
            Assert(mid.A == 255 && Near(mid.R, 20, 4) && Near(mid.G, 160, 4) && Near(mid.B, 90, 4),
                string.Format("64x32->48 center pixel unexpected: RGBA=({0},{1},{2},{3})", mid.R, mid.G, mid.B, mid.A));
        }
    }

    static void TestMalformedAndHostileIcos(string dir)
    {
        string truncFile = Path.Combine(dir, "bad_truncated.ico");
        File.WriteAllBytes(truncFile, new byte[] { 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x10, 0x10, 0x00, 0x00 });
        AssertReturnsNull(truncFile, 32, "Truncated <22 byte ICO must return null");

        byte[] badSigPayload = new byte[32];
        badSigPayload[0] = 0x89; badSigPayload[1] = 0x50; badSigPayload[2] = 0x4E; badSigPayload[3] = 0x47;
        badSigPayload[4] = 0xFF; badSigPayload[5] = 0xFF; badSigPayload[6] = 0xFF; badSigPayload[7] = 0xFF;
        string badSigFile = Path.Combine(dir, "bad_png_sig.ico");
        File.WriteAllBytes(badSigFile, WrapIcoPayload(32, 32, 32, badSigPayload));
        AssertReturnsNull(badSigFile, 32, "Bad PNG signature ICO must return null");

        byte[] badIhdrPayload = new byte[32];
        badIhdrPayload[0] = 0x89; badIhdrPayload[1] = 0x50; badIhdrPayload[2] = 0x4E; badIhdrPayload[3] = 0x47;
        badIhdrPayload[4] = 0x0D; badIhdrPayload[5] = 0x0A; badIhdrPayload[6] = 0x1A; badIhdrPayload[7] = 0x0A;
        badIhdrPayload[11] = 13;
        badIhdrPayload[12] = (byte)'X'; badIhdrPayload[13] = (byte)'X'; badIhdrPayload[14] = (byte)'X'; badIhdrPayload[15] = (byte)'X';
        badIhdrPayload[19] = 32; badIhdrPayload[23] = 32;
        string badIhdrFile = Path.Combine(dir, "bad_ihdr.ico");
        File.WriteAllBytes(badIhdrFile, WrapIcoPayload(32, 32, 32, badIhdrPayload));
        AssertReturnsNull(badIhdrFile, 32, "Bad PNG IHDR chunk ICO must return null");

        byte[] hugeDimPayload = new byte[32];
        hugeDimPayload[0] = 0x89; hugeDimPayload[1] = 0x50; hugeDimPayload[2] = 0x4E; hugeDimPayload[3] = 0x47;
        hugeDimPayload[4] = 0x0D; hugeDimPayload[5] = 0x0A; hugeDimPayload[6] = 0x1A; hugeDimPayload[7] = 0x0A;
        hugeDimPayload[11] = 13;
        hugeDimPayload[12] = (byte)'I'; hugeDimPayload[13] = (byte)'H'; hugeDimPayload[14] = (byte)'D'; hugeDimPayload[15] = (byte)'R';
        // 5000 = 0x00001388 big-endian width & height
        hugeDimPayload[18] = 0x13; hugeDimPayload[19] = 0x88;
        hugeDimPayload[22] = 0x13; hugeDimPayload[23] = 0x88;
        string hugeDimFile = Path.Combine(dir, "bad_png_5000.ico");
        File.WriteAllBytes(hugeDimFile, WrapIcoPayload(0, 0, 32, hugeDimPayload));
        AssertReturnsNull(hugeDimFile, 32, "Oversized 5000x5000 PNG ICO must return null");

        string garbageFile = Path.Combine(dir, "bad_garbage.ico");
        File.WriteAllBytes(garbageFile, Encoding.ASCII.GetBytes("NOT AN ICO FILE AT ALL - RANDOM PAYLOAD 1234567890"));
        AssertReturnsNull(garbageFile, 32, "Invalid non-ICO bytes must return null");

        AssertReturnsNull(null, 32, "Null path must return null");
        AssertReturnsNull("", 32, "Empty path must return null");
        AssertReturnsNull(Path.Combine(dir, "does_not_exist.ico"), 32, "Missing file must return null");
        AssertReturnsNull(garbageFile, 0, "Zero targetSize must return null");
    }

    static void TestDib32AlphaExactAndScaled(string dir)
    {
        string dibFile = Path.Combine(dir, "dib32_alpha.ico");
        File.WriteAllBytes(dibFile, BuildDib32Ico(32, 32, 255, 0, 0, 255, 0, 0, 255, 128, false));

        using (Bitmap bmp = IconLoader.LoadThumbnail(dibFile, 32))
        {
            Assert(bmp != null, "32bpp DIB 32->32 returned null");
            Assert(bmp.PixelFormat == PixelFormat.Format32bppPArgb, "32bpp DIB 32->32 must be Format32bppPArgb");
            Assert(bmp.Width == 32 && bmp.Height == 32, "32bpp DIB 32->32 dimensions mismatch");

            Pbgra top = ReadPbgraPixel(bmp, 16, 4);
            Pbgra bot = ReadPbgraPixel(bmp, 16, 27);
            Assert(top.R > 200 && top.G < 20 && top.B < 20 && top.A == 255,
                string.Format("32bpp DIB 32->32 top pixel must be opaque red: RGBA=({0},{1},{2},{3})", top.R, top.G, top.B, top.A));
            Assert(bot.B >= 115 && bot.B <= 140 && bot.A >= 115 && bot.A <= 140 && bot.R < 20 && bot.G < 20,
                string.Format("32bpp DIB 32->32 bottom pixel must be premultiplied blue: RGBA=({0},{1},{2},{3})", bot.R, bot.G, bot.B, bot.A));
        }

        using (Bitmap bmp = IconLoader.LoadThumbnail(dibFile, 24))
        {
            Assert(bmp != null, "32bpp DIB 32->24 returned null");
            Assert(bmp.PixelFormat == PixelFormat.Format32bppPArgb, "32bpp DIB 32->24 must be Format32bppPArgb");
            Assert(bmp.Width == 24 && bmp.Height == 24, "32bpp DIB 32->24 dimensions mismatch");

            Pbgra top = ReadPbgraPixel(bmp, 12, 5);
            Pbgra bot = ReadPbgraPixel(bmp, 12, 18);
            Assert(top.R > 200 && top.G < 20 && top.B < 20 && top.A >= 250,
                string.Format("32bpp DIB 32->24 top pixel must be opaque red: RGBA=({0},{1},{2},{3})", top.R, top.G, top.B, top.A));
            Assert(bot.B >= 115 && bot.B <= 140 && bot.A >= 115 && bot.A <= 140 && bot.R < 20 && bot.G < 20,
                string.Format("32bpp DIB 32->24 bottom pixel must be premultiplied blue: RGBA=({0},{1},{2},{3})", bot.R, bot.G, bot.B, bot.A));
        }
    }

    static void TestDib32LegacyZeroAlphaFallback(string dir)
    {
        string legacyFile = Path.Combine(dir, "dib32_legacy_zero_alpha.ico");
        File.WriteAllBytes(legacyFile, BuildDib32Ico(32, 32, 0, 255, 0, 0, 0, 0, 0, 0, true));

        using (Bitmap bmp = IconLoader.LoadThumbnail(legacyFile, 32))
        {
            Assert(bmp != null, "Legacy zero-alpha 32bpp DIB returned null");
            Assert(bmp.PixelFormat == PixelFormat.Format32bppPArgb, "Legacy zero-alpha DIB must be Format32bppPArgb");
            Assert(bmp.Width == 32 && bmp.Height == 32, "Legacy zero-alpha DIB dimensions mismatch");

            Pbgra top = ReadPbgraPixel(bmp, 16, 4);
            Pbgra bot = ReadPbgraPixel(bmp, 16, 27);
            Assert(top.A > 200 && top.G > 200 && top.R < 20 && top.B < 20,
                string.Format("Legacy zero-alpha DIB top pixel must be opaque green: RGBA=({0},{1},{2},{3})", top.R, top.G, top.B, top.A));
            Assert(bot.A == 0,
                string.Format("Legacy zero-alpha DIB bottom pixel must be transparent: A={0}", bot.A));
        }
    }

    static void TestIconLoaderReleaseThreadResources(string dir)
    {
        string pngFile = Path.Combine(dir, "release_res.ico");
        File.WriteAllBytes(pngFile, WrapIcoPayload(32, 32, 32, BuildSolidPngBytes(32, 32, 90, 120, 240, 255)));

        using (Bitmap b1 = IconLoader.LoadThumbnail(pngFile, 32))
        {
            Assert(b1 != null && b1.Width == 32 && b1.Height == 32, "Initial decode before ReleaseThreadResources failed");
        }

        IconLoader.ReleaseThreadResources();
        IconLoader.ReleaseThreadResources();

        using (Bitmap b2 = IconLoader.LoadThumbnail(pngFile, 32))
        {
            Assert(b2 != null && b2.Width == 32 && b2.Height == 32 && b2.PixelFormat == PixelFormat.Format32bppPArgb,
                "Decode after ReleaseThreadResources failed");
        }

        IconLoader.ReleaseThreadResources();
    }

    static void TestThumbCacheLruBudgetAndDisposal()
    {
        // Each 16x16 bitmap = 16 * 16 * 4 = 1024 bytes.
        using (var cache = new ThumbCache(2048L, 2))
        {
            var b1 = new Bitmap(16, 16, PixelFormat.Format32bppPArgb);
            var b2 = new Bitmap(16, 16, PixelFormat.Format32bppPArgb);
            var b3 = new Bitmap(16, 16, PixelFormat.Format32bppPArgb);

            cache.Put("k1", b1);
            cache.Put("k2", b2);

            Bitmap got;
            Assert(cache.TryGet("k1", out got) && ReferenceEquals(got, b1), "TryGet(k1) failed before eviction");

            // k1 was promoted to MRU, so k2 must be evicted when k3 pushes count>2 and bytes>2048.
            cache.Put("k3", b3);

            Assert(!cache.TryGet("k2", out got) && got == null, "Evicted key k2 must not be in cache");
            Assert(IsDisposed(b2), "Evicted Bitmap b2 must be disposed");
            Assert(cache.TryGet("k1", out got) && ReferenceEquals(got, b1) && !IsDisposed(b1),
                "Promoted MRU key k1 must survive eviction");
            Assert(cache.TryGet("k3", out got) && ReferenceEquals(got, b3) && !IsDisposed(b3),
                "Newly inserted key k3 must be in cache");
        }

        // Verify minItems floor protects items even when byte budget is tiny.
        using (var floorCache = new ThumbCache(512L, 2))
        {
            var m1 = new Bitmap(16, 16, PixelFormat.Format32bppPArgb);
            var m2 = new Bitmap(16, 16, PixelFormat.Format32bppPArgb);
            var m3 = new Bitmap(16, 16, PixelFormat.Format32bppPArgb);

            floorCache.Put("m1", m1);
            floorCache.Put("m2", m2);
            Bitmap got;
            Assert(floorCache.TryGet("m1", out got) && floorCache.TryGet("m2", out got),
                "minItems floor must prevent eviction when count <= minItems");

            floorCache.Put("m3", m3);
            Assert(!floorCache.TryGet("m1", out got) && IsDisposed(m1),
                "Exceeding minItems and maxBytes must evict and dispose LRU m1");
            Assert(floorCache.TryGet("m2", out got) && floorCache.TryGet("m3", out got),
                "Remaining minItems entries m2 and m3 must remain cached");
        }
    }

    static void TestThumbCacheReplaceAndClearDisposes()
    {
        var cache = new ThumbCache(64L * 1024, 10);
        try
        {
            var a1 = new Bitmap(16, 16, PixelFormat.Format32bppPArgb);
            var a2 = new Bitmap(16, 16, PixelFormat.Format32bppPArgb);
            var b1 = new Bitmap(16, 16, PixelFormat.Format32bppPArgb);

            cache.Put("rep", a1);
            cache.Put("rep", a2);
            Assert(IsDisposed(a1), "Replacing existing key must dispose previous Bitmap");

            Bitmap got;
            Assert(cache.TryGet("rep", out got) && ReferenceEquals(got, a2) && !IsDisposed(a2),
                "Replacement Bitmap must remain live");

            // Putting the exact same reference must not dispose it.
            cache.Put("rep", a2);
            Assert(!IsDisposed(a2), "Re-putting same Bitmap reference must not dispose it");

            cache.Put("other", b1);
            cache.Clear();
            Assert(IsDisposed(a2) && IsDisposed(b1), "Clear() must dispose all cached Bitmaps");
            Assert(!cache.TryGet("rep", out got) && !cache.TryGet("other", out got), "Clear() must empty cache");

            var c1 = new Bitmap(16, 16, PixelFormat.Format32bppPArgb);
            cache.Put("final", c1);
            cache.Dispose();
            Assert(IsDisposed(c1), "Dispose() must dispose all cached Bitmaps");
        }
        finally
        {
            cache.Dispose();
        }
    }

    static void TestThumbLoaderRequestAndPrefetch(string dir)
    {
        string[] files = new string[4];
        byte[] ico = WrapIcoPayload(32, 32, 32, BuildSolidPngBytes(32, 32, 60, 140, 220, 255));
        for (int i = 0; i < files.Length; i++)
        {
            files[i] = Path.Combine(dir, "tl_rp_" + i + ".ico");
            File.WriteAllBytes(files[i], ico);
        }

        var got = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        var batch = new List<DecodedThumb>();
        using (var signal = new AutoResetEvent(false))
        using (var loader = new ThumbLoader(32, () => signal.Set()))
        {
            try
            {
                loader.Request(files[0]);
                loader.Request(files[1]);
                loader.Prefetch(files[2]);
                loader.Prefetch(files[3]);

                var sw = Stopwatch.StartNew();
                while (got.Count < files.Length && sw.ElapsedMilliseconds < 3000)
                {
                    signal.WaitOne(100);
                    batch.Clear();
                    loader.DrainReady(batch);
                    for (int i = 0; i < batch.Count; i++)
                    {
                        DecodedThumb dt = batch[i];
                        Bitmap prev;
                        if (got.TryGetValue(dt.File, out prev) && prev != null)
                            prev.Dispose();
                        got[dt.File] = dt.Bitmap;
                    }
                }

                Assert(got.Count == files.Length,
                    string.Format("Expected {0} decoded thumbs from Request+Prefetch, got {1}", files.Length, got.Count));
                for (int i = 0; i < files.Length; i++)
                {
                    Bitmap bmp;
                    Assert(got.TryGetValue(files[i], out bmp) && bmp != null, "Missing decoded bitmap for " + files[i]);
                    Assert(bmp.Width == 32 && bmp.Height == 32 && bmp.PixelFormat == PixelFormat.Format32bppPArgb,
                        "Decoded thumb dimensions or format invalid for " + files[i]);
                }
            }
            finally
            {
                foreach (KeyValuePair<string, Bitmap> kv in got)
                {
                    if (kv.Value != null) kv.Value.Dispose();
                }
            }
        }
    }

    static void TestThumbLoaderClearPendingAndLifo(string dir)
    {
        byte[] smallIco = WrapIcoPayload(32, 32, 32, BuildSolidPngBytes(32, 32, 220, 90, 40, 255));

        string keepFile = Path.Combine(dir, "tl_cl_keep.ico");
        File.WriteAllBytes(keepFile, smallIco);

        const int bgCount = 16;
        string[] qFiles = new string[bgCount];
        for (int i = 0; i < bgCount; i++)
        {
            qFiles[i] = Path.Combine(dir, "tl_cl_q_" + i + ".ico");
            File.WriteAllBytes(qFiles[i], smallIco);
        }

        FieldInfo gateField = typeof(ThumbLoader).GetField("gate", BindingFlags.Instance | BindingFlags.NonPublic);
        FieldInfo queueField = typeof(ThumbLoader).GetField("queue", BindingFlags.Instance | BindingFlags.NonPublic);
        FieldInfo queuedNodesField = typeof(ThumbLoader).GetField("queuedNodes", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert(gateField != null && queueField != null && queuedNodesField != null,
            "Could not locate ThumbLoader internal queue fields for deterministic synchronization");

        var batch = new List<DecodedThumb>();
        using (var signal = new AutoResetEvent(false))
        using (var loader = new ThumbLoader(32, () => signal.Set()))
        {
            object gate = gateField.GetValue(loader);
            var internalQueue = (LinkedList<string>)queueField.GetValue(loader);
            var internalNodes = (Dictionary<string, LinkedListNode<string>>)queuedNodesField.GetValue(loader);

            // Part A: ClearPendingQueue preserves already-ready bitmaps without bumping generation.
            loader.Request(keepFile);
            Assert(signal.WaitOne(3000), "Timed out waiting for initial keepFile decode");
            loader.ClearPendingQueue();

            batch.Clear();
            loader.DrainReady(batch);
            try
            {
                Assert(batch.Count == 1 && string.Equals(batch[0].File, keepFile, StringComparison.OrdinalIgnoreCase),
                    "ClearPendingQueue must preserve already-ready bitmaps");
                Assert(batch[0].Bitmap != null && !IsDisposed(batch[0].Bitmap) && batch[0].Bitmap.Width == 32,
                    "Preserved ready bitmap after ClearPendingQueue must be live and 32x32");
            }
            finally
            {
                DrainBatchDispose(batch);
            }

            // Part B: ClearPendingQueue deterministically drops all pending items without worker races
            // and leaves loader operational for subsequent Requests.
            lock (gate)
            {
                for (int i = 0; i < bgCount; i++)
                    loader.Prefetch(qFiles[i]);
                Assert(internalQueue.Count == bgCount && internalNodes.Count == bgCount,
                    string.Format("Expected {0} queued prefetch items before ClearPendingQueue, got {1}/{2}",
                        bgCount, internalQueue.Count, internalNodes.Count));

                loader.ClearPendingQueue();
                Assert(internalQueue.Count == 0 && internalNodes.Count == 0,
                    string.Format("ClearPendingQueue must empty pending queue (got {0}/{1})",
                        internalQueue.Count, internalNodes.Count));
            }

            loader.Request(keepFile);
            bool gotAfterClear = false;
            int strayQueued = 0;
            var sw = Stopwatch.StartNew();
            while (!gotAfterClear && sw.ElapsedMilliseconds < 3000)
            {
                signal.WaitOne(50);
                batch.Clear();
                loader.DrainReady(batch);
                try
                {
                    for (int i = 0; i < batch.Count; i++)
                    {
                        if (string.Equals(batch[i].File, keepFile, StringComparison.OrdinalIgnoreCase) && batch[i].Bitmap != null)
                            gotAfterClear = true;
                        else
                            strayQueued++;
                    }
                }
                finally
                {
                    DrainBatchDispose(batch);
                }
            }
            Assert(strayQueued == 0,
                string.Format("Cleared pending items must not decode (stray={0})", strayQueued));
            Assert(gotAfterClear, "ThumbLoader did not decode subsequent Request after ClearPendingQueue");
        }

        // Part C: Deterministic LIFO Request priority ahead of Prefetch queue + promotion of tail item.
        string hotFile = Path.Combine(dir, "tl_cl_hot.ico");
        File.WriteAllBytes(hotFile, smallIco);
        string tailPromoted = qFiles[bgCount - 1];

        using (var signal = new AutoResetEvent(false))
        using (var loader = new ThumbLoader(32, () => signal.Set()))
        {
            object gate = gateField.GetValue(loader);
            var internalQueue = (LinkedList<string>)queueField.GetValue(loader);
            var internalNodes = (Dictionary<string, LinkedListNode<string>>)queuedNodesField.GetValue(loader);

            int expectedTotal = bgCount + 1;
            lock (gate)
            {
                for (int i = 0; i < bgCount; i++)
                    loader.Prefetch(qFiles[i]);
                loader.Request(hotFile);
                loader.Request(tailPromoted);

                Assert(internalQueue.Count == expectedTotal && internalNodes.Count == expectedTotal,
                    string.Format("Expected {0} queued items in LIFO test, got {1}/{2}",
                        expectedTotal, internalQueue.Count, internalNodes.Count));
                Assert(string.Equals(internalQueue.First.Value, tailPromoted, StringComparison.OrdinalIgnoreCase),
                    "Request(tailPromoted) must promote queued tail item to front of queue (LIFO)");
                Assert(internalQueue.First.Next != null
                    && string.Equals(internalQueue.First.Next.Value, hotFile, StringComparison.OrdinalIgnoreCase),
                    "Request(hotFile) must be placed ahead of Prefetch backlog");
                Assert(string.Equals(internalQueue.Last.Value, qFiles[bgCount - 2], StringComparison.OrdinalIgnoreCase),
                    "Previous second-to-last Prefetch item must now be at queue tail");
            }

            var decoded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sw = Stopwatch.StartNew();
            while (decoded.Count < expectedTotal && sw.ElapsedMilliseconds < 5000)
            {
                signal.WaitOne(50);
                batch.Clear();
                loader.DrainReady(batch);
                try
                {
                    for (int i = 0; i < batch.Count; i++)
                    {
                        DecodedThumb dt = batch[i];
                        Assert(dt.Bitmap != null && dt.Bitmap.Width == 32 && dt.Bitmap.Height == 32,
                            "Decoded bitmap invalid in LIFO batch for " + dt.File);
                        decoded.Add(dt.File);
                    }
                }
                finally
                {
                    DrainBatchDispose(batch);
                }
            }

            Assert(decoded.Count == expectedTotal,
                string.Format("LIFO batch lost items: got {0}/{1}", decoded.Count, expectedTotal));
            Assert(decoded.Contains(hotFile) && decoded.Contains(tailPromoted),
                "LIFO batch must decode both hotFile and tailPromoted");
        }
    }

    static void TestThumbLoaderResetAndDispose(string dir)
    {
        byte[] ico = WrapIcoPayload(48, 48, 32, BuildSolidPngBytes(48, 48, 120, 40, 200, 255));
        string fileA = Path.Combine(dir, "tl_reset_a.ico");
        string fileB = Path.Combine(dir, "tl_reset_b.ico");
        File.WriteAllBytes(fileA, ico);
        File.WriteAllBytes(fileB, ico);
        string[] disposeFiles = new string[8];
        for (int i = 0; i < disposeFiles.Length; i++)
        {
            disposeFiles[i] = Path.Combine(dir, "tl_reset_q_" + i + ".ico");
            File.WriteAllBytes(disposeFiles[i], ico);
        }

        var batch = new List<DecodedThumb>();
        using (var signal = new AutoResetEvent(false))
        {
            var loader = new ThumbLoader(32, () => signal.Set());
            try
            {
                loader.Request(fileA);
                Assert(signal.WaitOne(3000), "Timed out waiting for pre-Reset decode");

                // Reset while fileA's 32px bitmap is sitting undrained in ready queue.
                loader.Reset(48);

                batch.Clear();
                loader.DrainReady(batch);
                try
                {
                    Assert(batch.Count == 0,
                        string.Format("Reset must discard stale ready bitmaps (found {0})", batch.Count));
                }
                finally
                {
                    DrainBatchDispose(batch);
                }

                loader.Request(fileB);
                bool gotB = false;
                var sw = Stopwatch.StartNew();
                while (!gotB && sw.ElapsedMilliseconds < 3000)
                {
                    signal.WaitOne(100);
                    batch.Clear();
                    loader.DrainReady(batch);
                    try
                    {
                        for (int i = 0; i < batch.Count; i++)
                        {
                            DecodedThumb dt = batch[i];
                            Assert(dt.Bitmap != null && dt.Bitmap.Width == 48 && dt.Bitmap.Height == 48,
                                "Post-Reset bitmap must match new target size 48x48");
                            if (string.Equals(dt.File, fileB, StringComparison.OrdinalIgnoreCase))
                                gotB = true;
                        }
                    }
                    finally
                    {
                        DrainBatchDispose(batch);
                    }
                }
                Assert(gotB, "Post-Reset Request(fileB) did not complete");

                // Queue isolated work then verify Dispose shuts down cleanly within timeout.
                for (int i = 0; i < disposeFiles.Length; i++)
                    loader.Prefetch(disposeFiles[i]);

                var disposeSw = Stopwatch.StartNew();
                loader.Dispose();
                disposeSw.Stop();
                Assert(disposeSw.ElapsedMilliseconds < 2000,
                    string.Format("ThumbLoader.Dispose took too long: {0}ms", disposeSw.ElapsedMilliseconds));

                // Post-dispose operations must be safe no-ops.
                loader.Request(fileA);
                loader.Prefetch(fileB);
                loader.ClearPendingQueue();
                loader.Reset(32);
                loader.Dispose();
            }
            finally
            {
                loader.Dispose();
            }
        }
    }

    static void TestIconGridSmoke(string dir)
    {
        byte[] ico = WrapIcoPayload(48, 48, 32, BuildSolidPngBytes(48, 48, 30, 144, 255, 255));
        string[] names = { "Alpha Icon", "Beta Folder", "Gamma Star", "Delta Gear", "Epsilon Code", "Zeta Cloud" };
        var items = new List<Item>(names.Length);
        for (int i = 0; i < names.Length; i++)
        {
            string f = Path.Combine(dir, "grid_" + i + ".ico");
            File.WriteAllBytes(f, ico);
            items.Add(new Item
            {
                Name = names[i],
                File = f,
                Category = "Test",
                SearchKey = names[i].ToLowerInvariant() + " test"
            });
        }

        Theme theme = Theme.Current();
        MethodInfo onMouseMove = typeof(IconGrid).GetMethod("OnMouseMove", BindingFlags.Instance | BindingFlags.NonPublic);
        MethodInfo onMouseWheel = typeof(IconGrid).GetMethod("OnMouseWheel", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert(onMouseMove != null && onMouseWheel != null, "Could not locate IconGrid mouse handlers");

        using (var font = new Font("Segoe UI", 9f))
        using (var grid = new IconGrid(theme, 1.0f))
        using (var surface = new Bitmap(400, 300, PixelFormat.Format32bppArgb))
        {
            grid.Font = font;
            grid.Size = new Size(400, 300);
            grid.Show(items, "No icons");

            // Initial paint: verify Pass 2 text rendering painted visible label pixels in cell 0's text band.
            grid.DrawToBitmap(surface, new Rectangle(0, 0, 400, 300));
            int textPixels = CountPixelsNotColor(surface, new Rectangle(15, 84, 98, 30), theme.Back);
            Assert(textPixels > 10,
                string.Format("IconGrid Pass 2 text region had too few non-background pixels: {0}", textPixels));

            // Selection + hover + repaint.
            grid.SelectFirst();
            Assert(grid.Selected != null && grid.Selected.Name == "Alpha Icon", "IconGrid.SelectFirst did not select first item");
            onMouseMove.Invoke(grid, new object[] { new MouseEventArgs(MouseButtons.None, 0, 176, 64, 0) });
            grid.DrawToBitmap(surface, new Rectangle(0, 0, 400, 300));

            // Zoom to Large (2) + scroll wheel + repaint.
            grid.SetZoom(2);
            Assert(grid.ZoomLevel == 2, "IconGrid.SetZoom(2) did not update ZoomLevel");
            grid.DrawToBitmap(surface, new Rectangle(0, 0, 400, 300));
            onMouseWheel.Invoke(grid, new object[] { new MouseEventArgs(MouseButtons.None, 0, 176, 64, -120) });
            grid.DrawToBitmap(surface, new Rectangle(0, 0, 400, 300));

            // DPI scale change + repaint.
            grid.SetScale(1.5f);
            grid.DrawToBitmap(surface, new Rectangle(0, 0, 400, 300));

            // Empty-state paint.
            grid.Show(new List<Item>(), "Empty test message");
            grid.DrawToBitmap(surface, new Rectangle(0, 0, 400, 300));
        }
    }

    static void TestPickerReadRecentFileCapAndNetworkSkip(string dir)
    {
        string recentDir = Path.Combine(dir, "recent_test");
        Directory.CreateDirectory(recentDir);
        byte[] ico = WrapIcoPayload(16, 16, 32, BuildSolidPngBytes(16, 16, 40, 160, 220, 255));

        const int localCount = 50;
        string[] localFiles = new string[localCount];
        for (int i = 0; i < localCount; i++)
        {
            localFiles[i] = Path.Combine(recentDir, string.Format("rec_{0:D2}.ico", i));
            File.WriteAllBytes(localFiles[i], ico);
        }

        // Build a 100-line recent.txt mixing UNC network paths, duplicates, blanks, and 50 valid local .ico files.
        var lines = new List<string>(100);
        for (int i = 0; i < 10; i++)
            lines.Add(@"\\offline-server\share\top_" + i + ".ico");
        for (int i = 0; i < localCount; i++)
        {
            lines.Add(localFiles[i]);
            if (i < 15)
                lines.Add(@"\\offline-server\share\x.ico");
            else if (i < 25)
                lines.Add(localFiles[0]);
            else if (i < 35)
                lines.Add("//offline-server/share/fwd_" + i + ".ico");
            else if (i < 40)
                lines.Add("   ");
        }
        Assert(lines.Count == 100, string.Format("Expected 100 crafted lines, got {0}", lines.Count));

        string recentPath = Path.Combine(recentDir, "recent.txt");
        File.WriteAllLines(recentPath, lines.ToArray(), new UTF8Encoding(false));

        List<Item> result = PickerForm.ReadRecentFile(recentPath);
        Assert(result != null, "PickerForm.ReadRecentFile returned null");
        Assert(result.Count > 0 && result.Count <= 36,
            string.Format("PickerForm.ReadRecentFile must cap at 36 items (got {0})", result.Count));
        Assert(result.Count == 36,
            string.Format("Expected exactly 36 valid local items from 50 available (got {0})", result.Count));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < result.Count; i++)
        {
            string f = result[i].File;
            Assert(!string.IsNullOrEmpty(f), "Recent item had empty File");
            Assert(!f.StartsWith(@"\\", StringComparison.Ordinal) && !f.StartsWith("//", StringComparison.Ordinal),
                "ReadRecentFile must skip UNC/network paths, found: " + f);
            Assert(File.Exists(f), "ReadRecentFile returned non-existent file: " + f);
            Assert(seen.Add(f), "ReadRecentFile returned duplicate path: " + f);
        }
    }

    static void TestPickerFilterItemsSearchAndRanking()
    {
        var colorWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "plain", "yellow", "orange", "red", "pink", "purple",
            "blue", "teal", "green", "brown", "gray", "white", "black"
        };

        // Intentionally place "Shooting star" BEFORE "Star" to prove relevance ranking reorders them.
        var items = new List<Item>
        {
            new Item
            {
                Name = "Shooting star",
                File = @"C:\synth\shooting_star.ico",
                Category = "3D: Travel and Places",
                SearchKey = "shooting star 3d: travel and places",
                IsExtraColorFolder = false
            },
            new Item
            {
                Name = "Star",
                File = @"C:\synth\yellow_star.ico",
                Category = "Folders: Yellow",
                SearchKey = "star folders: yellow",
                IsExtraColorFolder = false
            },
            new Item
            {
                Name = "Code",
                File = @"C:\synth\purple_code.ico",
                Category = "Folders: Purple",
                SearchKey = "code folders: purple",
                IsExtraColorFolder = true
            },
            new Item
            {
                Name = "Code",
                File = @"C:\synth\gray_code.ico",
                Category = "Folders: Gray",
                SearchKey = "code folders: gray",
                IsExtraColorFolder = true
            },
            new Item
            {
                Name = "Code",
                File = @"C:\synth\yellow_code.ico",
                Category = "Folders: Yellow",
                SearchKey = "code folders: yellow",
                IsExtraColorFolder = false
            }
        };

        List<Item> purp = PickerForm.FilterItems(items, colorWords, "purp");
        Assert(purp != null && purp.Count == 1
            && purp[0].Name == "Code" && purp[0].Category == "Folders: Purple",
            "Partial color prefix 'purp' must return Purple 'Code'");

        List<Item> greyCode = PickerForm.FilterItems(items, colorWords, "grey code");
        Assert(greyCode != null && greyCode.Count == 1
            && greyCode[0].Name == "Code" && greyCode[0].Category == "Folders: Gray",
            "'grey code' alias must return Gray 'Code'");

        List<Item> star = PickerForm.FilterItems(items, colorWords, "star");
        Assert(star != null && star.Count == 2
            && star[0].Name == "Star" && star[1].Name == "Shooting star",
            "'star' must rank exact match 'Star' ahead of 'Shooting star'");

        List<Item> code = PickerForm.FilterItems(items, colorWords, "code");
        Assert(code != null && code.Count == 1
            && code[0].Name == "Code" && code[0].Category == "Folders: Yellow",
            "'code' without a color word must return Yellow 'Code' and exclude Purple/Gray extra-color folders");
    }

    static void TestPickerApplyDpiFontScaling(string dir)
    {
        string packDir = Path.Combine(dir, "dpi_pack");
        string plainDir = Path.Combine(packDir, @"1 Win11 Folders\Plain colors");
        string yellowDir = Path.Combine(packDir, @"1 Win11 Folders\Yellow");
        string menuDir = Path.Combine(packDir, "Folder color menu");
        string targetDir = Path.Combine(dir, "dpi_target");
        Directory.CreateDirectory(plainDir);
        Directory.CreateDirectory(yellowDir);
        Directory.CreateDirectory(menuDir);
        Directory.CreateDirectory(targetDir);

        byte[] ico = WrapIcoPayload(16, 16, 32, BuildSolidPngBytes(16, 16, 140, 80, 220, 255));
        File.WriteAllBytes(Path.Combine(plainDir, "Purple.ico"), ico);
        File.WriteAllBytes(Path.Combine(yellowDir, "Code.ico"), ico);

        using (var form = new PickerForm(packDir, targetDir, (icon, index) => { }))
        {
            form.ApplyDpi(1.0f);
            float size100 = form.Font.Size;
            GraphicsUnit unit100 = form.Font.Unit;

            form.ApplyDpi(1.5f);
            float size150 = form.Font.Size;
            GraphicsUnit unit150 = form.Font.Unit;

            Assert(unit100 == GraphicsUnit.Pixel && unit150 == GraphicsUnit.Pixel,
                string.Format("Expected pixel-scaled fonts from ApplyDpi, got units {0} / {1}", unit100, unit150));
            Assert(Math.Abs(size100 - 12f) < 0.5f,
                string.Format("Expected ~12px font at 1.0f DPI, got {0}", size100));
            Assert(Math.Abs(size150 - 18f) < 0.5f,
                string.Format("Expected ~18px font at 1.5f DPI, got {0}", size150));
            Assert(size150 > size100,
                string.Format("Font at 1.5f ({0}) must be strictly larger than at 1.0f ({1})", size150, size100));

            form.ApplyDpi(1.0f);
            float sizeBack = form.Font.Size;
            Assert(Math.Abs(sizeBack - size100) < 0.5f,
                string.Format("Font should scale back to ~12px at 1.0f DPI, got {0}", sizeBack));
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length < 1 || string.IsNullOrEmpty(args[0]))
        {
            Console.Error.WriteLine("Usage: IconPickerTests.exe <tempDir>");
            return 2;
        }

        string dir = args[0];
        Directory.CreateDirectory(dir);
        if (args.Length >= 2 && !string.IsNullOrEmpty(args[1]))
        {
            logWriter = new StreamWriter(args[1], false, new UTF8Encoding(false)) { AutoFlush = true };
        }

        try
        {
            RunTest("IconLoader PNG exact 48->48 and downscale 64->40 premultiplied pixels", () => TestPngExactAndDownscale(dir));
            RunTest("IconLoader non-square 64x32->48 PNG preserves aspect ratio", () => TestPngNonSquareAspectRatio(dir));
            RunTest("IconLoader rejects malformed/hostile ICOs safely (null, no throw)", () => TestMalformedAndHostileIcos(dir));
            RunTest("IconLoader 32bpp BI_RGB DIB bottom-up flip & premul (32->32 and 32->24)", () => TestDib32AlphaExactAndScaled(dir));
            RunTest("IconLoader legacy all-zero-alpha 32bpp DIB preserves AND mask", () => TestDib32LegacyZeroAlphaFallback(dir));
            RunTest("IconLoader.ReleaseThreadResources releases and allows subsequent decode", () => TestIconLoaderReleaseThreadResources(dir));
            RunTest("ThumbCache byte-budget LRU eviction, MRU promotion, minItems floor & disposal", () => TestThumbCacheLruBudgetAndDisposal());
            RunTest("ThumbCache replace, Clear(), and Dispose() dispose bitmaps", () => TestThumbCacheReplaceAndClearDisposes());
            RunTest("ThumbLoader Request() + Prefetch() decode synthetic ICOs via DrainReady()", () => TestThumbLoaderRequestAndPrefetch(dir));
            RunTest("ThumbLoader ClearPendingQueue() preserves ready, drops queued, LIFO prioritizes Request()", () => TestThumbLoaderClearPendingAndLifo(dir));
            RunTest("ThumbLoader Reset(newSize) drops stale results & Dispose() exits cleanly", () => TestThumbLoaderResetAndDispose(dir));
            RunTest("IconGrid 2-pass OnPaint text pixels, hover/selection, SetZoom(2), SetScale(1.5f), Dispose()", () => TestIconGridSmoke(dir));
            RunTest("PickerForm.ReadRecentFile caps at 36 entries and skips UNC network paths", () => TestPickerReadRecentFileCapAndNetworkSkip(dir));
            RunTest("PickerForm.FilterItems handles partial colors, 'grey' alias, extra-color filter & relevance ranking", () => TestPickerFilterItemsSearchAndRanking());
            RunTest("PickerForm.ApplyDpi scales pixel fonts cleanly (1.0f -> 1.5f -> 1.0f) and disposes cleanly", () => TestPickerApplyDpiFontScaling(dir));

            LogLine(string.Format("  ({0} headless IconPicker unit tests passed)", passedCount));
            return 0;
        }
        catch (Exception ex)
        {
            string msg = "  FAIL: " + ex.ToString();
            Console.Error.WriteLine(msg);
            if (logWriter != null) logWriter.WriteLine(msg);
            return 1;
        }
        finally
        {
            if (logWriter != null)
            {
                logWriter.Dispose();
                logWriter = null;
            }
        }
    }
}
'@
    [System.IO.File]::WriteAllText($pickerTestCs, $pickerTestSource, (New-Object System.Text.UTF8Encoding($false)))
    & $csc -nologo -warn:4 -warnaserror+ -optimize+ -target:exe "-out:$pickerTestExe" `
        '-r:System.Windows.Forms.dll' '-r:System.Drawing.dll' '-r:System.Core.dll' `
        (Join-Path $srcDir 'IconPicker.cs') $pickerTestCs
    Assert-Equal $LASTEXITCODE 0 'Headless IconPicker test harness compiles cleanly (-warn:4 -warnaserror+ -optimize+)'

    $pickerLogFile = Join-Path $pickerHarnessDir 'results.log'
    $rcPicker = -1
    try {
        $rcPicker = Invoke-ExeWithTimeout $pickerTestExe @($pickerWorkDir, $pickerLogFile) 25000
    } finally {
        if (Test-Path -LiteralPath $pickerLogFile) {
            Get-Content -LiteralPath $pickerLogFile | ForEach-Object { Write-Host $_ }
        }
    }
    Assert-Equal $rcPicker 0 'All 15 headless IconPicker unit tests passed'

    Write-Host "`nALL $($script:passed) CHECKS PASSED!"
} finally {
    if (Test-Path -LiteralPath $tmpRoot) {
        Get-ChildItem -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object {
            try { $_.Attributes = [System.IO.FileAttributes]::Normal } catch {}
        }
        Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
