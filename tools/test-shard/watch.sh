#!/usr/bin/env bash
# Runs the staged test shard (stage.sh) under `dotnet watch`, in its own minimized console, so edits to
# ModernSpawner and ModernSpawner.Preview apply to the running server. A DynamicGump rebuilds its layout on
# every send: edit a gump, save, and the next [GumpPreview shows it. An edit hot reload cannot apply (a new
# field, a changed signature) restarts the server instead.
#
#   tools/test-shard/watch.sh [shard-dir]        (default <repo>/.testshard)
#
# The dev host (Projects/ModernSpawner.DevServer) builds ModernUO's entry point into the shard folder.
# TestShardDir in the environment also moves ModernSpawner's output to bin/shard (Directory.Build.props),
# where the shard's Data/assemblies.json points, so dotnet test can still build while it runs.
# Stop: type `save` in its console, then close the window.
set -euo pipefail

REPO="$(cd "$(dirname "$0")/../.." && pwd)"
SHARD="${1:-$REPO/.testshard}"
PORT="${PORT:-2594}"

[ -f "$SHARD/Data/assemblies.json" ] || { echo "no staged shard in $SHARD: run tools/test-shard/stage.sh first"; exit 1; }
if netstat -ano | grep -q ":$PORT .*LISTENING"; then
  echo "something is listening on :$PORT; stop it first"; exit 1
fi

WIN_SHARD="$(cygpath -w "$SHARD")"
WIN_PROJECT="$(cygpath -w "$REPO/Projects/ModernSpawner.DevServer/ModernSpawner.DevServer.csproj")"
CMD="$SHARD/watch.cmd"
# MSBuild reads TestShardDir from the environment, so the dev host builds into this shard.
printf '@echo off\r\nset TestShardDir=%s\\\r\nset DOTNET_WATCH_RESTART_ON_RUDE_EDIT=1\r\ndotnet watch --project "%s" --non-interactive run\r\n' \
  "$WIN_SHARD" "$WIN_PROJECT" > "$CMD"

# Started from a .cmd file: Git Bash would rewrite the /min and /k switches as paths.
# Its output goes to NUL: the new console would otherwise inherit this script's stdout and keep it open.
printf '@echo off\r\nstart "ModernSpawner test shard (watch)" /min cmd /k "%s"\r\n' "$(cygpath -w "$CMD")" > "$SHARD/watch-start.cmd"
cmd.exe //c "$(cygpath -w "$SHARD/watch-start.cmd")" </dev/null >/dev/null 2>&1
for i in $(seq 1 60); do
  netstat -ano | grep -q "127.0.0.1:$PORT .*LISTENING" && { echo "test shard listening on :$PORT after $((i * 3)) s (dotnet watch)"; exit 0; }
  sleep 3
done
echo "test shard did not open :$PORT within 180 s; check the watch console"; exit 1
