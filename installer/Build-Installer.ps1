param(
    [Parameter(Mandatory)][string]$Version,
    [string]$AppBinary = "$PSScriptRoot/../dist/app/LogiBatteryTray-WinUI.exe",
    [string]$OutputDirectory = "$PSScriptRoot/../dist/installer"
)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Expected a version in major.minor.patch format."
}

$compiler = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
if (-not $compiler) {
    $compiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'
}
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'Install Inno Setup 6 to build the installer.'
}

$appPath = (Resolve-Path -LiteralPath $AppBinary).Path
$outputPath = (New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
& $compiler "/DAppVersion=$Version" "/DAppBinary=$appPath" "/O$outputPath" "$PSScriptRoot/LogiBatteryTray.iss"
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup failed with exit code $LASTEXITCODE."
}
