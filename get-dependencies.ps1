# Fetches the one thing the source does not carry: LSLib (by Norbyte), which reads and writes the game's files.
# It is downloaded from LSLib's own release page and unpacked into third_party\ExportTool.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$target = Join-Path $root 'third_party\ExportTool'
if (Test-Path (Join-Path $target 'Packed\LSLib.dll')) { 'LSLib is already there.'; return }
$url = 'https://github.com/Norbyte/lslib/releases/download/v1.20.4/ExportTool-v1.20.4.zip'
$zip = Join-Path $env:TEMP 'ExportTool-v1.20.4.zip'
"Downloading LSLib from $url"
Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing
New-Item -ItemType Directory -Force $target | Out-Null
Expand-Archive -Path $zip -DestinationPath $target -Force
Remove-Item $zip
if (-not (Test-Path (Join-Path $target 'Packed\LSLib.dll'))) { throw 'The download did not contain LSLib.' }
'LSLib is in place.'
