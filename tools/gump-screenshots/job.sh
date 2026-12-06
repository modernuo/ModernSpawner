#!/usr/bin/env bash
exec >>"$JOB_DIR/out.log" 2>&1
# ModernSpawner gump screenshots on the local test shard (:2594, tools/test-shard/stage.sh), POC client.
# Submit:  rf-agent job submit --owner modernspawner-gumps --name gump-shots --timeout 420 --script <this file>
# Shots land in $JOB_DIR/shots (<gump>.<scenario>_{gpu,ui,screen}.png); the client log is $JOB_DIR/client.log.
set -u
TOOLS="${MS_GUMP_TOOLS:-C:/Repositories/ModernSpawner-wt-muo-update/tools/gump-screenshots}"
EXE="${MS_CUO_EXE:-C:/Users/kamron/cuo-builds/clean-03b184cf8-aot/cuo.exe}"
# The pack must match the client binary. The default client (clean 03b184cf8 AOT build) reads the current
# pack (uo-packs/CURRENT, classic-1.6). The older published client (cuo-fps-test, 19b659975) predates the
# classic-1.6 gumps codec ("gumps.bin: record 0 has a bad codec") and needs MS_PACK=classic-1.4.
case "${MS_PACK:-current}" in
  current) PACK="C:/Repositories/uo-packs/$(tr -d '\r\n' < C:/Repositories/uo-packs/CURRENT)" ;;
  *) PACK="C:/Repositories/uo-packs/${MS_PACK}" ;;
esac
export DOTNET_GCHeapHardLimit=0x200000000

if ! netstat -ano | grep -q "127.0.0.1:2594 .*LISTENING"; then
  echo "test shard not listening on :2594 (start C:/Repositories/ModernSpawner-TestShard/start.cmd)"; exit 1
fi

mkdir -p "$JOB_DIR/shots"
python -I "$TOOLS/run_client.py" --exe "$EXE" --pack "$PACK" --script "$TOOLS/scene.txt" --out "$JOB_DIR/client.log" \
  --port 2594 --timeout 300 --env "CUO_BENCH_SHOTS=$(cygpath -w "$JOB_DIR/shots")"
rc=$?
echo "client rc $rc, $(ls "$JOB_DIR/shots" | wc -l) shot files"
grep -q 'driver> quit' "$JOB_DIR/client.log" || echo "NOTE: scene never reached quit"
grep -iE "exception|unknown command|not a valid command|Unknown case" "$JOB_DIR/client.log" | head -20
exit $rc
