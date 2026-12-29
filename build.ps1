<#
.SYNOPSIS
    Builds the icon pack and the right-click menu tool.
.DESCRIPTION
    Downloads the two Microsoft icon repositories at pinned commits, generates the icons on this PC
    and compiles FolderColor.exe. Does not touch the registry and does not need admin rights.
.PARAMETER Output
    Folder to create. It must not exist yet. Default: .\out\Icon Pack
.PARAMETER NoLibraries
    Skip building Libraries\*.dll (cuts pack size by ~42% / ~117 MB for users who only use the Change Icon window).
.EXAMPLE
    .\build.ps1 -Output "$HOME\Documents\Icon Pack"
#>
param(
    [string]$Output = (Join-Path $PSScriptRoot 'out\Icon Pack'),
    [switch]$NoLibraries
)

$ErrorActionPreference = 'Stop'
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output).TrimEnd('\', '/')
if (-not $Output -or $Output -match '^[A-Za-z]:$') { throw "Output path must be a folder, not a drive root: $Output" }
$parent = Split-Path -Parent $Output
$leaf = Split-Path -Leaf $Output
if (-not $parent -or -not $leaf) { throw "Output path must have a valid parent folder (not a drive or UNC root): $Output" }
if (Test-Path -LiteralPath $Output) { throw "Output folder already exists: $Output" }

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "C# compiler not found: $csc" }
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw 'git is required and was not found in PATH.' }
if (-not (Get-Command python -ErrorAction SilentlyContinue)) { throw 'Python 3.11+ is required and was not found in PATH.' }

# Run python to verify version 3.11+ and catch the Windows Microsoft Store placeholder alias.
$prevEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
try {
    $pyOut = @(& python -c "import sys; print('%d.%d' % sys.version_info[:2]); sys.exit(0 if sys.version_info >= (3, 11) else 1)" 2>$null)
    $pyExit = $LASTEXITCODE
    $pyVer = if ($pyOut.Count -gt 0) { ([string]$pyOut[0]).Trim() } else { '' }
} finally {
    $ErrorActionPreference = $prevEap
}
if ($pyExit -ne 0 -or -not $pyVer) {
    if ($pyVer) { throw "Python 3.11+ is required (found Python $pyVer)." }
    throw 'Python 3.11+ is required (python failed to run; if this is the Microsoft Store alias, install Python 3.11+ from python.org).'
}

function Invoke-Tool([string]$Exe, [string[]]$Arguments) {
    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Exe failed with exit code $LASTEXITCODE" }
}

function Get-StringSha256([string]$Text) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($Text)
        return ([System.BitConverter]::ToString($sha.ComputeHash($bytes)) -replace '-', '').ToLowerInvariant()
    } finally {
        $sha.Dispose()
    }
}

function Get-SymbolSlugs([string]$BuildIconsPath) {
    $pyAst = 'import ast, pathlib, sys; ' +
        't = ast.parse(pathlib.Path(sys.argv[1]).read_text(encoding=''utf-8'')); ' +
        'n = next((x.value for x in t.body if (isinstance(x, ast.Assign) and any(isinstance(k, ast.Name) and k.id == ''SYMBOLS'' for k in x.targets)) or (isinstance(x, ast.AnnAssign) and isinstance(x.target, ast.Name) and x.target.id == ''SYMBOLS'' and x.value is not None)), None); ' +
        'n is not None or sys.exit(''SYMBOLS not found''); ' +
        'v = ast.literal_eval(n); ' +
        'isinstance(v, dict) or sys.exit(''SYMBOLS is not a dict''); ' +
        's = sorted(set(v.values())); ' +
        'sys.stdout.write(''''.join(x + ''\n'' for x in s))'
    $slugs = @(& python -c $pyAst $BuildIconsPath)
    if ($LASTEXITCODE -ne 0) { throw "Failed to read SYMBOLS from $BuildIconsPath (exit code $LASTEXITCODE)" }
    if ($slugs.Count -lt 1) { throw "No symbol slugs extracted from $BuildIconsPath" }
    foreach ($slug in $slugs) {
        if ($slug -cnotmatch '^[a-z0-9_]+$') {
            throw "Invalid symbol slug in ${BuildIconsPath}: $slug"
        }
    }
    return $slugs
}

$work = Join-Path $PSScriptRoot '.build'
$src = Join-Path $PSScriptRoot 'src'

# Only the needed files of one commit are downloaded.
function Get-Source([string]$Name, [string]$Url, [string]$Commit, [string[]]$Patterns) {
    $dir = Join-Path $work "dl\$Name"
    $gitDir = Join-Path $dir '.git'
    $patternHash = Get-StringSha256 ($Patterns -join "`n")
    $hashFile = Join-Path $gitDir 'wip-sparse-hash'

    if (Test-Path -LiteralPath $gitDir) {
        $savedHash = if (Test-Path -LiteralPath $hashFile) { ([System.IO.File]::ReadAllText($hashFile)).Trim() } else { '' }
        $hasFiles = [bool](Get-ChildItem -LiteralPath $dir -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne '.git' } | Select-Object -First 1)
        if ($savedHash -eq $patternHash -and $hasFiles) {
            $prevEap = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            try {
                $headOut = @(& git -C $dir --no-optional-locks rev-parse HEAD 2>$null)
                $headExit = $LASTEXITCODE
                $head = if ($headOut.Count -gt 0) { ([string]$headOut[0]).Trim() } else { '' }
                $cleanExit = 1
                if ($headExit -eq 0 -and $head -eq $Commit) {
                    & git -C $dir --no-optional-locks diff-index --quiet HEAD -- 2>$null
                    $cleanExit = $LASTEXITCODE
                }
            } finally {
                $ErrorActionPreference = $prevEap
            }
            if ($headExit -eq 0 -and $head -eq $Commit -and $cleanExit -eq 0 -and $hasFiles -and $savedHash -eq $patternHash) {
                return
            }
        }
        $prevEap = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            [void](& git -C $dir remote get-url origin 2>$null)
            $hasOrigin = ($LASTEXITCODE -eq 0)
        } finally {
            $ErrorActionPreference = $prevEap
        }
        if ($hasOrigin) {
            Invoke-Tool git @('-C', $dir, 'remote', 'set-url', 'origin', $Url)
        } else {
            Invoke-Tool git @('-C', $dir, 'remote', 'add', 'origin', $Url)
        }
    } else {
        Invoke-Tool git @('init', '-q', $dir)
        Invoke-Tool git @('-C', $dir, 'remote', 'add', 'origin', $Url)
    }

    Invoke-Tool git @('-C', $dir, 'config', 'core.longpaths', 'true')
    Invoke-Tool git @('-C', $dir, 'config', 'core.symlinks', 'false')

    $prevOutEnc = $OutputEncoding
    $OutputEncoding = New-Object System.Text.UTF8Encoding($false)
    try {
        $Patterns | & git -C $dir sparse-checkout set --no-cone --stdin
        $scExit = $LASTEXITCODE
    } finally {
        $OutputEncoding = $prevOutEnc
    }
    if ($scExit -ne 0) { throw "git sparse-checkout failed with exit code $scExit" }

    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & git -C $dir --no-optional-locks cat-file -e "$Commit^{commit}" 2>$null
        $hasCommit = ($LASTEXITCODE -eq 0)
    } finally {
        $ErrorActionPreference = $prevEap
    }
    if (-not $hasCommit) {
        Invoke-Tool git @('-C', $dir, 'fetch', '-q', '--depth', '1', '--filter=blob:none', 'origin', $Commit)
    }
    Invoke-Tool git @('-C', $dir, '-c', 'core.symlinks=false', '-c', 'advice.detachedHead=false', 'checkout', '-q', '--force', $Commit)
    [System.IO.File]::WriteAllText($hashFile, $patternHash)
}

$sysSlugs = @(Get-SymbolSlugs (Join-Path $src 'build_icons.py'))
$sysPatterns = [string[]]@($sysSlugs | ForEach-Object {
    "/assets/*/SVG/ic_fluent_${_}_48_filled.svg"
    "/assets/*/SVG/ic_fluent_${_}_24_filled.svg"
})

Write-Host 'Downloading icon sources...'
Get-Source 'emoji' 'https://github.com/microsoft/fluentui-emoji.git' '1ffb34c752ecf5d402f04cfb4b392c77f57c54bc' `
    @('/assets/*/metadata.json', '/assets/*/3D/*', '/assets/*/Default/3D/*')
Get-Source 'sys' 'https://github.com/microsoft/fluentui-system-icons.git' 'acc9fdaa5aa29883ff9acf9b5c944c18d2eb7331' `
    $sysPatterns

Write-Host 'Preparing Python packages...'
$venvDir = Join-Path $work 'venv'
$python = Join-Path $venvDir 'Scripts\python.exe'
$reqFile = Join-Path $PSScriptRoot 'requirements.txt'
$reqHashFile = Join-Path $venvDir '.req-hash'
$reqHash = (Get-FileHash -LiteralPath $reqFile -Algorithm SHA256).Hash.ToLowerInvariant()
if (-not (Test-Path -LiteralPath $python)) { Invoke-Tool python @('-m', 'venv', $venvDir) }
$savedReqHash = if (Test-Path -LiteralPath $reqHashFile) { ([System.IO.File]::ReadAllText($reqHashFile)).Trim() } else { '' }
if ($savedReqHash -ne $reqHash) {
    Invoke-Tool $python @('-m', 'pip', 'install', '-q', '--disable-pip-version-check', '-r', $reqFile)
    [System.IO.File]::WriteAllText($reqHashFile, $reqHash)
}

# Build into a sibling temp folder on the same drive and rename atomically on success.
if (-not (Test-Path -LiteralPath $parent)) { [void][System.IO.Directory]::CreateDirectory($parent) }
$staging = Join-Path $parent ('.{0}.tmp-{1}' -f $leaf, [Guid]::NewGuid().ToString('N').Substring(0, 8))

try {
    Write-Host 'Generating icons (this takes a few minutes)...'
    $buildArgs = if ($NoLibraries) {
        @((Join-Path $src 'build_icons.py'), '--no-libraries', $work, $staging)
    } else {
        @((Join-Path $src 'build_icons.py'), $work, $staging)
    }
    Invoke-Tool $python $buildArgs

    Write-Host 'Compiling FolderColor.exe...'
    $stagingMenu = Join-Path $staging 'Folder color menu'
    [void][System.IO.Directory]::CreateDirectory($stagingMenu)
    $cscArgs = @(
        '-nologo', '-optimize+', '-warn:4', '-warnaserror+', '-target:winexe',
        "-out:$stagingMenu\FolderColor.exe",
        '-r:System.Windows.Forms.dll', '-r:System.Drawing.dll', '-r:System.Core.dll'
    )
    $exeIcon = Join-Path $staging '1 Win11 Folders\Plain colors\Purple.ico'
    if (Test-Path -LiteralPath $exeIcon) { $cscArgs += "-win32icon:$exeIcon" }
    $cscArgs += @("$src\FolderColor.cs", "$src\IconPicker.cs")
    Invoke-Tool $csc $cscArgs

    Copy-Item -LiteralPath (Join-Path $src 'How to use.txt'), (Join-Path $PSScriptRoot 'LICENSE'), (Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.md') -Destination $staging

    if (Test-Path -LiteralPath $Output) { throw "Output folder already exists: $Output" }
    Move-Item -LiteralPath $staging -Destination $Output
} catch {
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    }
    throw
}

$menu = Join-Path $Output 'Folder color menu'
Write-Host "Done: $Output"
Write-Host 'To add the right-click menu, run:'
Write-Host "  & '$menu\FolderColor.exe' install"
