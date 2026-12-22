#!/usr/bin/env bash
set -euo pipefail

export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
export DOTNET_NOLOGO=1

root="$(cd "$(dirname "$0")/.." && pwd)"
app="$root/src/SpecMission.App"
out="$root/publish/linux-x64"

if [[ -d "$out" ]]; then rm -rf "$out"; fi

dotnet publish "$app" -r linux-x64 -c Release -p:PublishSingleFile=true --self-contained -o "$out"

echo ""
echo "✅ SpecMission (Linux x64) -> $out/SpecMission"
echo "   Self-contained, single-file. Run: ./SpecMission"
