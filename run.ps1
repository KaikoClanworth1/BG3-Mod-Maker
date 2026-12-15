# Builds (when needed) and starts BG3 Mod Maker from source, in your browser.
#   .\run.ps1            build what is missing, then run
#   .\run.ps1 -Rebuild   rebuild the screens and the engine first
param([switch]$Rebuild)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$server = Join-Path $root 'src\ModMaker.Server'
$web = Join-Path $root 'src\web'
if (-not (Test-Path (Join-Path $root 'third_party\ExportTool\Packed\LSLib.dll'))) { & (Join-Path $root 'get-dependencies.ps1') }

if ($Rebuild -or -not (Test-Path (Join-Path $server 'wwwroot\index.html'))) {
    Push-Location $web
    if (-not (Test-Path 'node_modules')) { npm install }
    npm run build
    Pop-Location
}

Push-Location $server
dotnet build -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { Pop-Location; throw 'The engine did not build.' }
dotnet run -c Release --no-build
Pop-Location
