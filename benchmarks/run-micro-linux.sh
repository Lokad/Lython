#!/usr/bin/env bash
set -euo pipefail
# Run in a dedicated systemd service with RuntimeMaxSec=45,
# TimeoutStopSec=0 and KillMode=control-group. Build and transfer first.
if (( $# < 8 || $# > 10 )); then
  printf '%s\n' 'Usage: run-micro-linux.sh <dotnet> <python> <baseline-worker.dll> <candidate-worker.dll> <catalog.json> <cpython-worker.py> <new-output-directory> <shared-lock-file> [case-id] [lane]' >&2
  exit 2
fi
dotnet=$1 python=$2 baseline=$3 candidate=$4 catalog=$5 python_worker=$6 notes=$7 lock=$8
case_id=${9:-loops.integer.large}
lane=${10:-warm}
for path in "$dotnet" "$python" "$baseline" "$candidate" "$catalog" "$python_worker" "$notes" "$lock"; do
  [[ "$path" == /* ]] || { printf '%s\n' 'All paths must be absolute.' >&2; exit 2; }
done
root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd "$root"
exec 9>"$lock"
/usr/bin/flock -n 9 || { printf '%s\n' 'The VM comparison lease is held.' >&2; exit 5; }
mkdir -p -- "$(dirname -- "$notes")"
mkdir -- "$notes" || { printf '%s\n' 'Choose a new microbenchmark output directory.' >&2; exit 5; }
date -u +%FT%TZ > "$notes/started.utc"
trap 'result=$?; printf "%s\n" "$result" > "$notes/exit-code.txt"; date -u +%FT%TZ > "$notes/stopped.utc"' EXIT
result=0
/usr/bin/env DOTNET_TieredCompilation=0 "$dotnet" "$candidate" --compare micro \
  --catalog "$catalog" --dotnet "$dotnet" --baseline-worker "$baseline" \
  --python "$python" --python-worker "$python_worker" \
  --out "$notes/micro.json" --case "$case_id" --lane "$lane" > "$notes/micro.log" 2>&1 || result=$?
cat "$notes/micro.log"
exit "$result"
