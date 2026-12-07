#!/usr/bin/env bash
# P1.F26.13: builds the Android client (net10.0-android) of the platform sample. The run on a phone is manual:
#   1. Start the test server on all interfaces:  dotnet run --project samples/MiddleTier.Platforms/Platforms.Server -c Release -- --urls http://0.0.0.0:5080
#   2. Install and start:  adb install -r <apk>;  adb shell am start -n dev.frankenspo.platforms/.MainActivity --es server http://<computer-ip>:5080/spo/
#   3. Read the result:  adb logcat -d -s SpoPlatforms   (expect "ROUNDTRIP OK number=<n>")
# On a USB phone without network to the computer: `adb reverse tcp:5080 tcp:5080` and server http://127.0.0.1:5080/spo/ (server on 127.0.0.1).
# Needs: the android workload (`dotnet workload list`), a JDK and the Android SDK (found automatically or via $ANDROID_HOME).
# Usage: scripts/platforms/android-build.sh [--aot]   (--aot publishes the Release APK with the AOT compiler, as a store build does)
source "$(dirname "${BASH_SOURCE[0]}")/common.sh"
dotnet workload list 2>/dev/null | grep -q "^android" || { echo "MISSING: the android workload (dotnet workload install android)" >&2; exit 2; }
sdk="${ANDROID_HOME:-${ANDROID_SDK_ROOT:-$HOME/Android/Sdk}}"
args=(-c Release -nologo)
[ -d "$sdk" ] && args+=("-p:AndroidSdkDirectory=$sdk")
if [ "${1:-}" = "--aot" ]; then
  capped dotnet publish "$SAMPLES/Platforms.Android" "${args[@]}" -p:RunAOTCompilation=true -p:PublishTrimmed=true -o "$WORK/android" >"$WORK/android.log" 2>&1 \
    || { tail -40 "$WORK/android.log"; echo "android publish FAILED" >&2; exit 1; }
else
  capped dotnet build "$SAMPLES/Platforms.Android" "${args[@]}" -o "$WORK/android" >"$WORK/android.log" 2>&1 \
    || { tail -40 "$WORK/android.log"; echo "android build FAILED" >&2; exit 1; }
fi
if grep -E "warning (IL[23][0-9]{3}|XA|CS|CA)" "$WORK/android.log" | sort -u | grep .; then
  echo "android: warnings above" >&2; exit 1
fi
ls "$WORK"/android/*.apk
echo "android-build OK"
