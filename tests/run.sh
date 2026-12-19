#!/usr/bin/env bash
# Builds the suite and runs all of it, in parts side by side. Prints only what failed or was slow, and the totals.
cd "$(dirname "$0")" || exit 1
N=${1:-4}
dotnet build -c Release -v q --nologo -clp:ErrorsOnly || exit 1
exe=bin/Release/net10.0-windows/win-x64/Ombra.Tests.exe
out=$(mktemp -d); pids=()
for i in $(seq "$N"); do "$exe" --part "$i/$N" > "$out/$i" 2>&1 & pids+=($!); done
failed=0
for p in "${pids[@]}"; do wait "$p" || failed=1; done
cat "$out"/* | grep -vE "^  pass  [^(]|^$"
rm -r "$out"
exit $failed
