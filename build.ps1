<#
.SYNOPSIS
    Builds the icon pack and the right-click menu tool.
.DESCRIPTION
    Downloads the two Microsoft icon repositories at pinned commits, generates the icons on this PC
    and compiles FolderColor.exe. Does not touch the registry and does not need admin rights.
.PARAMETER Output
    Folder to create. It must not exist yet. Default: .\out\Icon Pack
.EXAMPLE
    .\build.ps1 -Output "$HOME\Documents\Icon Pack"
#>
param([string]$Output = (Join-Path $PSScriptRoot 'out\Icon Pack'))

$ErrorActionPreference = 'Stop'
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if (Test-Path -LiteralPath $Output) { throw "Output folder already exists: $Output" }

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found: $csc" }
foreach ($tool in 'git', 'python') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool is required and was not found in PATH." }
}

function Invoke-Tool([string]$Exe, [string[]]$Arguments) {
    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Exe failed with exit code $LASTEXITCODE" }
}

$work = Join-Path $PSScriptRoot '.build'
$src = Join-Path $PSScriptRoot 'src'

# Only the needed files of one commit are downloaded.
function Get-Source([string]$Name, [string]$Url, [string]$Commit, [string[]]$Patterns) {
    $dir = Join-Path $work "dl\$Name"
    if (-not (Test-Path (Join-Path $dir '.git'))) {
        Invoke-Tool git @('init', '-q', $dir)
        Invoke-Tool git @('-C', $dir, 'remote', 'add', 'origin', $Url)
    }
    Invoke-Tool git @('-C', $dir, 'config', 'core.longpaths', 'true')
    Invoke-Tool git (@('-C', $dir, 'sparse-checkout', 'set', '--no-cone') + $Patterns)
    Invoke-Tool git @('-C', $dir, 'fetch', '-q', '--depth', '1', '--filter=blob:none', 'origin', $Commit)
    Invoke-Tool git @('-C', $dir, '-c', 'advice.detachedHead=false', 'checkout', '-q', '--force', $Commit)
}

Write-Host 'Downloading icon sources...'
Get-Source 'emoji' 'https://github.com/microsoft/fluentui-emoji.git' '1ffb34c752ecf5d402f04cfb4b392c77f57c54bc' `
    @('/assets/*/metadata.json', '/assets/*/3D/*', '/assets/*/Default/3D/*')
Get-Source 'sys' 'https://github.com/microsoft/fluentui-system-icons.git' 'acc9fdaa5aa29883ff9acf9b5c944c18d2eb7331' `
    @('/assets/*/SVG/*_48_filled.svg', '/assets/*/SVG/*_24_filled.svg')

Write-Host 'Preparing Python packages...'
$python = Join-Path $work 'venv\Scripts\python.exe'
if (-not (Test-Path $python)) { Invoke-Tool python @('-m', 'venv', (Join-Path $work 'venv')) }
Invoke-Tool $python @('-m', 'pip', 'install', '-q', '--disable-pip-version-check', '-r', (Join-Path $PSScriptRoot 'requirements.txt'))

Write-Host 'Generating icons (this takes a few minutes)...'
Invoke-Tool $python @((Join-Path $src 'build_icons.py'), $work, $Output)

Write-Host 'Compiling FolderColor.exe...'
$menu = Join-Path $Output 'Folder color menu'
New-Item -ItemType Directory -Path $menu | Out-Null
Invoke-Tool $csc @('-nologo', '-target:winexe', "-out:$menu\FolderColor.exe",
    '-r:System.Windows.Forms.dll', '-r:System.Drawing.dll', '-r:System.Core.dll', '-r:Microsoft.CSharp.dll',
    "$src\FolderColor.cs", "$src\IconPicker.cs")

Copy-Item -LiteralPath (Join-Path $src 'How to use.txt'), (Join-Path $PSScriptRoot 'LICENSE'), (Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.md') -Destination $Output

Write-Host "Done: $Output"
Write-Host 'To add the right-click menu, run:'
Write-Host "  & '$menu\FolderColor.exe' install"
