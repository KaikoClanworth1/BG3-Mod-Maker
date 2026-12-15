# Builds everything and makes the installer: out\BG3ModMakerSetup-<version>.exe
# Needs: .NET 8 SDK, Node.js, Visual Studio C++ build tools. Run .\get-dependencies.ps1 once first.
param([string]$Version = '1.0.0')
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = Join-Path $root 'out'
$app = Join-Path $out 'app'
if (-not (Test-Path (Join-Path $root 'third_party\ExportTool\Packed\LSLib.dll'))) { & (Join-Path $root 'get-dependencies.ps1') }
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $app | Out-Null

'1/5  the screens'
Push-Location (Join-Path $root 'src\web')
if (-not (Test-Path 'node_modules')) { npm install --no-audit --no-fund | Out-Null }
npm run build | Out-Null
if ($LASTEXITCODE -ne 0) { Pop-Location; throw 'The screens did not build.' }
Pop-Location

'2/5  the engine'
dotnet publish (Join-Path $root 'src\ModMaker.Server\ModMaker.Server.csproj') -c Release -r win-x64 --self-contained -o (Join-Path $app 'engine') -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'The engine did not build.' }
# The model reader (granny2.dll) is not handed on: the installer and the app fetch it from LSLib's release.
Remove-Item (Join-Path $app 'engine\granny2.dll') -ErrorAction SilentlyContinue
Get-ChildItem (Join-Path $app 'engine') -Filter *.pdb -Recurse | Remove-Item

'3/5  the app window'
cmd /c "`"$(Join-Path $root 'src\App\build.bat')`" `"$app`""
if ($LASTEXITCODE -ne 0) { throw 'The app window did not build.' }

'4/5  the setup program'
cmd /c "`"$(Join-Path $root 'installer\build.bat')`" `"$out`""
if ($LASTEXITCODE -ne 0) { throw 'The setup program did not build.' }

'5/5  packing'
$zip = Join-Path $out 'payload.zip'
& "$env:SystemRoot\System32\tar.exe" -a -cf $zip -C $app .
if ($LASTEXITCODE -ne 0) { throw 'Packing failed.' }
$setup = Join-Path $out "BG3ModMakerSetup-$Version.exe"
$stub = [IO.File]::ReadAllBytes((Join-Path $out 'setup-stub.exe'))
$payload = [IO.File]::ReadAllBytes($zip)
$stream = [IO.File]::Create($setup)
$stream.Write($stub, 0, $stub.Length)
$stream.Write($payload, 0, $payload.Length)
$stream.Write([BitConverter]::GetBytes([long]$payload.Length), 0, 8)
$stream.Write([Text.Encoding]::ASCII.GetBytes('BG3MMPAY'), 0, 8)
$stream.Close()
Remove-Item $zip, (Join-Path $out 'setup-stub.exe'), (Join-Path $out 'setup-stub.exe.manifest') -ErrorAction SilentlyContinue
"Done: $setup ($([math]::Round((Get-Item $setup).Length / 1MB)) MB)"
