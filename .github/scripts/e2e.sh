#!/usr/bin/env bash
# Android emulator <-> RemoteLock server (DevHost). The emulator reaches the host at 10.0.2.2.
set -euo pipefail
cd "$(dirname "$0")/../.."
uri="$RUNNER_TEMP/pairing.txt"

dotnet windows/tools/RemoteLock.DevHost/bin/Release/net10.0/RemoteLock.DevHost.dll \
  --no-mdns --host 10.0.2.2 --uri-file "$uri" > "$RUNNER_TEMP/devhost.log" 2>&1 &
server=$!
trap 'kill $server' EXIT
for _ in $(seq 60); do [ -s "$uri" ] && break; sleep 1; done

adb install -r android/app/build/outputs/apk/debug/app-debug.apk
adb install -r android/app/build/outputs/apk/androidTest/debug/app-debug-androidTest.apk
out="$RUNNER_TEMP/instrument.log"
adb shell am instrument -w -e pairing "$(base64 -w0 "$uri")" \
  com.sanezire.remotelock.test/androidx.test.runner.AndroidJUnitRunner | tee "$out"

mkdir -p screenshots
for name in 1-pairing 2-locked 3-unlocked 4-settings; do
  adb exec-out run-as com.sanezire.remotelock cat "files/$name.png" > "screenshots/android-$name.png" || true
done
grep -q "OK (1 test)" "$out"
