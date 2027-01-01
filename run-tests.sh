#!/bin/bash
# Runs the independent test groups side by side, then the timing test alone so its numbers are trustworthy.
cd "$(dirname "$0")"; D="$1"; N="${2:-250}"; E=dist/SwiftPhoto.exe; mkdir -p "$D"; rc=0
./obj/Tests-x64.exe $E "$D" samples || exit 1
pids=(); logs=()
start() { local l="$D/out-$1.txt"; shift; "$@" > "$l" 2>&1 & pids+=($!); logs+=("$l"); }
start basic64 ./obj/Tests-x64.exe $E "$D" basic
start basic32 ./obj/Tests-x86.exe $E "$D" basic
start kill    ./obj/Tests-x64.exe $E "$D" kill
start fuzz1   ./obj/Tests-x64.exe $E "$D" corrupt $N 101
start fuzz2   ./obj/Tests-x64.exe $E "$D" corrupt $N 202
start fuzz3   ./obj/Tests-x86.exe $E "$D" corrupt $N 303
for i in "${!pids[@]}"; do wait "${pids[$i]}" || rc=1; cat "${logs[$i]}"; done
./obj/Tests-x64.exe $E "$D" speed || rc=1
exit $rc
