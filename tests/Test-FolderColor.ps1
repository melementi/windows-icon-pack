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

    Write-Host '=== 3b. build_icons.py safe_segment / traversal guard checks ==='
    $pyExe = $null
    $venvPy = Join-Path $repoRoot '.build\venv\Scripts\python.exe'
    if (Test-Path -LiteralPath $venvPy) {
        $pyExe = $venvPy
    } elseif (Get-Command python -ErrorAction SilentlyContinue) {
        $pyExe = 'python'
    }
    Assert-True ([bool]$pyExe) 'Python interpreter available for build_icons.py guard checks'
    $pyGuardScript = @'
import pathlib, sys, types
sys.path.insert(0, sys.argv[1])
if 'resvg_py' not in sys.modules:
    sys.modules['resvg_py'] = types.ModuleType('resvg_py')
if 'PIL' not in sys.modules:
    pil = types.ModuleType('PIL')
    pil.Image = types.ModuleType('PIL.Image')
    pil.ImageDraw = types.ModuleType('PIL.ImageDraw')
    pil.ImageFont = types.ModuleType('PIL.ImageFont')
    sys.modules['PIL'] = pil
import build_icons

for ok in ('Smileys and Emotion', 'Grinning face', '1st place medal', 'Mrs. Claus'):
    assert build_icons.safe_segment(ok, 'test') == ok

bad_values = ['', '   ', '.', '..', '..\\Startup', 'a/b', 'a\\b', 'C:foo', 'a<b', 'a>b', 'a|b', 'a?b', 'a*b', 'a"b', 'bad\x00name', 'bad\nname']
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
'@
    $pyGuardFile = Join-Path $tmpRoot 'test_build_guards.py'
    [System.IO.File]::WriteAllText($pyGuardFile, $pyGuardScript, (New-Object System.Text.UTF8Encoding($false)))
    & $pyExe $pyGuardFile $srcDir $tmpRoot
    Assert-Equal $LASTEXITCODE 0 'build_icons.py safe_segment and ensure_child reject traversal and invalid chars'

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

    # Reset to default
    Assert-Equal (Invoke-ExeWithTimeout $exe @('reset', $f1)) 0 'Reset folder to default'
    $txtReset = Read-IniText $ini1
    Assert-True (-not $txtReset -or ($txtReset -notlike '*IconResource=*' -and $txtReset -notlike '*`[IconPack`]*')) 'Reset cleared IconResource and [IconPack]'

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

    Write-Host "`nALL $($script:passed) CHECKS PASSED!"
} finally {
    if (Test-Path -LiteralPath $tmpRoot) {
        Get-ChildItem -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object {
            try { $_.Attributes = [System.IO.FileAttributes]::Normal } catch {}
        }
        Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
