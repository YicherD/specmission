# 发布 SpecMission - Windows x64
Set-StrictMode -Off
$ErrorActionPreference = "Stop"

$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = "1"
$env:DOTNET_NOLOGO = "1"

$root = Split-Path -Parent $PSScriptRoot
$app  = Join-Path $root "src\SpecMission.App"
$out  = Join-Path $PSScriptRoot "win-x64"

if (Test-Path $out) { Remove-Item $out -Recurse -Force }

dotnet publish $app -r win-x64 -c Release -p:PublishSingleFile=true --self-contained -o $out
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

Write-Host ""
Write-Host "✅ SpecMission (Win x64) -> $out\SpecMission.exe" -ForegroundColor Green
Write-Host "   Self-contained, single-file, no .NET install required on target machine."
