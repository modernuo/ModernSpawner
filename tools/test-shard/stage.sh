#!/usr/bin/env bash
# Stages a ModernUO test shard with ModernSpawner and ModernSpawner.Preview loaded, so gumps can be opened
# with [GumpPreview and screenshotted (tools/gump-screenshots). Run it with tools/test-shard/watch.sh.
#
#   tools/test-shard/stage.sh [shard-dir]        (default <repo>/.testshard, gitignored)
#
# Build ModernUO first: dotnet build ModernUO/ModernUO.slnx -c Release
# Re-running refreshes the ModernUO binaries and keeps the shard's Saves/ and Configuration/.
#
# ModernSpawner and the preview are not copied: Data/assemblies.json names their shard build output
# (bin/shard/Debug, which watch.sh builds; see Directory.Build.props) by a relative path, so the server
# loads exactly what dotnet watch patches, and the regular bin/Debug stays free for dotnet test.
# The first run seeds Saves/ and Configuration/ from SEED_FROM (default: the local bench shard), so the
# test accounts and characters exist, pins the listener to 127.0.0.1:$PORT (default 2594) and turns off
# the login reward notice (a server gump that would sit under every screenshot).
set -euo pipefail

REPO="$(cd "$(dirname "$0")/../.." && pwd)"
SHARD="${1:-$REPO/.testshard}"
SEED_FROM="${SEED_FROM:-C:/Repositories/ModernUO-Bench/Distribution}"
PORT="${PORT:-2594}"
DIST="$REPO/ModernUO/Distribution"
SPAWNER_DLL="$REPO/Projects/ModernSpawner/bin/shard/Debug/net11.0/ModernSpawner.dll"
PREVIEW_DLL="$REPO/Projects/ModernSpawner.Preview/bin/shard/Debug/net11.0/ModernSpawner.Preview.dll"
YAML_DLL="$(ls -d "$HOME"/.nuget/packages/yamldotnet/*/lib/net8.0/YamlDotNet.dll | sort -V | tail -1)"

[ -f "$DIST/ModernUO.dll" ] || { echo "no ModernUO build in $DIST"; exit 1; }

if netstat -ano | grep -q ":$PORT .*LISTENING"; then
  echo "something is listening on :$PORT; stop the test shard before staging"; exit 1
fi

mkdir -p "$SHARD"
# Everything but the shard's own state.
(cd "$DIST" && find . -mindepth 1 -maxdepth 1 ! -name Saves ! -name Configuration ! -name Logs ! -name Backups \
  -exec cp -r {} "$SHARD/" \;)
# Dependencies of ModernSpawner that ModernUO does not ship; resolved through assemblyDirectories (./Assemblies).
cp "$YAML_DLL" "$SHARD/Assemblies/"

python -I - "$SHARD" "$SPAWNER_DLL" "$PREVIEW_DLL" <<'EOF'
import json, os, sys
shard, spawner, preview = sys.argv[1:]
assemblies = os.path.join(shard, "Assemblies")
# ModernUO joins each entry onto <shard>/Assemblies, so a relative path reaches the build output.
entries = ["UOContent.dll"] + [os.path.relpath(p, assemblies).replace("\\", "/") for p in (spawner, preview)]
json.dump(entries, open(os.path.join(shard, "Data", "assemblies.json"), "w"), indent=2)
print("assemblies.json:", entries)
EOF

if [ ! -d "$SHARD/Configuration" ]; then
  echo "seeding Saves/ and Configuration/ from $SEED_FROM"
  cp -r "$SEED_FROM/Configuration" "$SHARD/Configuration"
  [ -d "$SEED_FROM/Saves" ] && cp -r "$SEED_FROM/Saves" "$SHARD/Saves"
  python -I - "$SHARD/Configuration/modernuo.json" "$PORT" <<'EOF'
import json, sys
path, port = sys.argv[1], sys.argv[2]
config = json.load(open(path))
config["listeners"] = [f"127.0.0.1:{port}"]
config.setdefault("settings", {})["vetRewards.enable"] = "False"
json.dump(config, open(path, "w"), indent=2)
EOF
fi

echo "staged $SHARD (port $PORT): $(git -C "$REPO" rev-parse --short HEAD), ModernUO $(git -C "$REPO/ModernUO" rev-parse --short HEAD)"
echo "start it with tools/test-shard/watch.sh"
