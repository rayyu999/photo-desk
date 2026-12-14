#!/usr/bin/env bash
# Exercise the native layer under a separate package / UID on an explicit emulator.
set -euo pipefail
cd "$(dirname "$0")/../.."
: "${ANDROID_SERIAL:?Set ANDROID_SERIAL to an isolated Android emulator}"
if [[ "$ANDROID_SERIAL" != emulator-* ]]; then echo 'Use an emulator for this test' >&2; exit 1; fi
export PATH="$ANDROID_HOME/platform-tools:$PATH"
android/build.sh --test
adb install --no-incremental -r -g dist/PhotoDesk-Tests.apk
pkg=io.github.rayyu999.photodesk.tests
adb shell am start -W -S -n "$pkg/io.github.rayyu999.photodesk.Smoke"
pid="$(adb shell pidof "$pkg" | tr -d '\r')"
for n in {1..90}; do
    log=$(adb logcat -d --pid="$pid" -s PhotoDeskSmoke)
    if grep -q 'PASS all' <<< "$log"; then echo "$log"; exit 0; fi
    if grep -q 'FAIL' <<< "$log"; then break; fi
    sleep 2
done
echo "$log" >&2
exit 1
