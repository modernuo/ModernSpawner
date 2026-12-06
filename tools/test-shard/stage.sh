#!/usr/bin/env bash
# Stages a ModernUO test shard with ModernSpawner and ModernSpawner.Preview loaded, outside the repo,
# so Data/assemblies.json can name them without touching the ModernUO submodule.
#
#   tools/test-shard/stage.sh [shard-dir]        (default C:/Repositories/ModernSpawner-TestShard)
#
# Build first: dotnet build ModernUO/ModernUO.slnx -c Release && dotnet build Projects/ModernSpawner.Preview -c Release
# Re-running refreshes the binaries and keeps the shard's Saves/ and Configuration/.
# The first run seeds Saves/ and Configuration/ from SEED_FROM (default: the local bench shard), so the
# test accounts and characters exist, and pins the listener to 127.0.0.1:$PORT (default 2594).
# Start it with <shard-dir>/start.cmd (minimized console). Stop: type `save` in the console, then close it.
set -euo pipefail

REPO="$(cd "$(dirname "$0")/../.." && pwd)"
SHARD="${1:-C:/Repositories/ModernSpawner-TestShard}"
SEED_FROM="${SEED_FROM:-C:/Repositories/ModernUO-Bench/Distribution}"
PORT="${PORT:-2594}"
DIST="$REPO/ModernUO/Distribution"
PREVIEW_BIN="$REPO/Projects/ModernSpawner.Preview/bin/Release/net11.0"
YAML_DLL="$(ls -d "$HOME"/.nuget/packages/yamldotnet/*/lib/net8.0/YamlDotNet.dll | sort -V | tail -1)"

[ -f "$DIST/ModernUO.dll" ] || { echo "no ModernUO build in $DIST"; exit 1; }
[ -f "$PREVIEW_BIN/ModernSpawner.Preview.dll" ] || { echo "no Preview build in $PREVIEW_BIN"; exit 1; }

if netstat -ano | grep -q ":$PORT .*LISTENING"; then
  echo "something is listening on :$PORT; stop the test shard before staging"; exit 1
fi

mkdir -p "$SHARD"
# Everything but the shard's own state.
(cd "$DIST" && find . -mindepth 1 -maxdepth 1 ! -name Saves ! -name Configuration ! -name Logs ! -name Backups \
  -exec cp -r {} "$SHARD/" \;)

cp "$PREVIEW_BIN/ModernSpawner.dll" "$PREVIEW_BIN/ModernSpawner.Preview.dll" "$YAML_DLL" "$SHARD/Assemblies/"
printf '[\n  "UOContent.dll",\n  "ModernSpawner.dll",\n  "ModernSpawner.Preview.dll"\n]\n' > "$SHARD/Data/assemblies.json"

if [ ! -d "$SHARD/Configuration" ]; then
  echo "seeding Saves/ and Configuration/ from $SEED_FROM"
  cp -r "$SEED_FROM/Configuration" "$SHARD/Configuration"
  [ -d "$SEED_FROM/Saves" ] && cp -r "$SEED_FROM/Saves" "$SHARD/Saves"
  python -I - "$SHARD/Configuration/modernuo.json" "$PORT" <<'EOF'
import json, sys
path, port = sys.argv[1], sys.argv[2]
config = json.load(open(path))
config["listeners"] = [f"127.0.0.1:{port}"]
json.dump(config, open(path, "w"), indent=2)
EOF
fi

WIN_SHARD="$(cygpath -w "$SHARD")"
printf '@echo off\r\nstart "ModernSpawner-TestShard" /min /d "%s" "%s\\ModernUO.exe"\r\n' "$WIN_SHARD" "$WIN_SHARD" > "$SHARD/start.cmd"

echo "staged $SHARD (port $PORT): $(git -C "$REPO" rev-parse --short HEAD), ModernUO $(git -C "$REPO/ModernUO" rev-parse --short HEAD)"
