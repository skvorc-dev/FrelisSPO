#!/usr/bin/env bash
# Usage: bash tests/PlatformSmoke/run.sh android-build|android-run|ios-build|ios-run|browser|browser-remote
source "$(dirname "${BASH_SOURCE[0]}")/../../scripts/platforms/common.sh"

# SHA-256 of beta:20|gamma:30|30|2:25|3:30 from the committed fixture.
expected=236578C8E798F81B4CDF695CEAE0FBE8F38DA44E07BADDDC4F5F9F022574E4C8
export SPO_PLATFORMS_WORK="$WORK"

case "${1:-}" in
  android-build)
    project="$ROOT/tests/PlatformSmoke/Android/AndroidSmoke.csproj"
    sdk="${ANDROID_HOME:-${ANDROID_SDK_ROOT:-$HOME/Android/Sdk}}"
    if ! capped dotnet publish "$project" -c Release -m:1 --nologo -p:RestoreLockedMode=true \
        -p:AndroidSdkDirectory="$sdk" -o "$WORK/android" >"$WORK/android-publish.log" 2>&1; then
      tail -60 "$WORK/android-publish.log" >&2
      echo "Android SQLite publish FAILED" >&2
      exit 1
    fi
    if grep -E 'warning (IL[23][0-9]{3}|XA[0-9]+)' "$WORK/android-publish.log"; then
      echo "Android SQLite publish: trim or Android warnings" >&2
      exit 1
    fi
    test -f "$WORK/android/dev.frelisspo.smoke-Signed.apk" \
        || { echo "Android SQLite publish: signed APK missing" >&2; exit 1; }
    ;;
  android-run)
    package=dev.frelisspo.smoke
    run="smoke-$RANDOM-$RANDOM"
    adb install -r "$WORK/android/$package-Signed.apk" \
        || { echo "Android SQLite APK install FAILED" >&2; exit 1; }
    launch="$(adb shell am start -W -n "$package/.MainActivity" --es run "$run")" \
        || { echo "Android SQLite launch FAILED" >&2; exit 1; }
    printf '%s\n' "$launch"
    grep -q '^Status: ok' <<<"$launch" \
        || { echo "Android SQLite launch did not complete" >&2; exit 1; }
    for _ in {1..60}; do
      adb logcat -d -v brief -s 'SpoPlatformSmoke:I' '*:S' >"$WORK/android-run.log" \
          || { echo "Android SQLite logcat FAILED" >&2; exit 1; }
      if grep -E ": $run OK $expected$" "$WORK/android-run.log"; then
        exit 0
      fi
      if grep -F ": $run " "$WORK/android-run.log" >&2; then
        echo "Android SQLite run failed or returned the wrong checksum" >&2
        exit 1
      fi
      sleep 1
    done
    adb logcat -d -t 120 -s 'AndroidRuntime:E' '*:S' >&2 || true
    echo "Android SQLite run timed out waiting for its checksum" >&2
    exit 1
    ;;
  ios-build)
    project="$ROOT/tests/PlatformSmoke/iOS/IosSmoke.csproj"
    test -f "$ROOT/tests/PlatformSmoke/iOS/packages.lock.json" \
        || { echo "iOS SQLite: committed lock file required" >&2; exit 1; }
    if ! capped dotnet build "$project" -c Release -m:1 --nologo -p:RestoreLockedMode=true >"$WORK/ios-build.log" 2>&1; then
      tail -60 "$WORK/ios-build.log" >&2
      echo "iOS SQLite Native AOT build FAILED" >&2
      exit 1
    fi
    if grep -E 'warning (IL[23][0-9]{3}|MT[0-9]+|ILC)' "$WORK/ios-build.log"; then
      echo "iOS SQLite build: trim or AOT warnings" >&2
      exit 1
    fi
    app="$ROOT/tests/PlatformSmoke/iOS/bin/Release/net10.0-ios27.0/iossimulator-arm64/IosSmoke.app"
    test -d "$app" || { echo "iOS SQLite: simulator app missing" >&2; exit 1; }
    mkdir -p "$WORK/ios"
    cp -R "$app" "$WORK/ios/"
    ;;
  ios-run)
    package=dev.frelisspo.smoke
    app="$WORK/ios/IosSmoke.app"
    test -d "$app" || { echo "iOS SQLite: simulator app missing" >&2; exit 1; }
    device=$(xcrun simctl list devices available -j | python3 -c '
import json,sys
items=json.load(sys.stdin)["devices"].get("com.apple.CoreSimulator.SimRuntime.iOS-27-0", [])
for item in items:
    if item.get("isAvailable") and item["name"].startswith("iPhone"):
        print(item["udid"], item["state"])
        break
else:
    sys.exit("No available iPhone running iOS 27.0")
')
    read -r simulator state <<<"$device"
    started=false
    cleanup_ios() {
      xcrun simctl terminate "$simulator" "$package" >/dev/null 2>&1 || true
      if [[ "$started" == true ]]; then xcrun simctl shutdown "$simulator" >/dev/null 2>&1 || true; fi
    }
    trap cleanup_ios EXIT
    if [[ "$state" == Shutdown ]]; then
      xcrun simctl boot "$simulator"
      started=true
    fi
    xcrun simctl bootstatus "$simulator" -b
    xcrun simctl uninstall "$simulator" "$package" >/dev/null 2>&1 || true
    xcrun simctl install "$simulator" "$app"
    container=$(xcrun simctl get_app_container "$simulator" "$package" data)
    result="$container/Documents/spo-platform-smoke-result.txt"
    test ! -e "$result" || { echo "iOS SQLite: stale result in new installation" >&2; exit 1; }
    xcrun simctl launch "$simulator" "$package"
    for _ in {1..90}; do
      if [[ -f "$result" ]]; then
        cp "$result" "$WORK/ios-run.log"
        cat "$WORK/ios-run.log"
        if [[ $(cat "$WORK/ios-run.log") == "OK $expected" ]]; then exit 0; fi
        echo "iOS SQLite run failed or returned the wrong checksum" >&2
        exit 1
      fi
      sleep 1
    done
    xcrun simctl spawn "$simulator" log show --last 2m --predicate 'process == "IosSmoke"' | tail -100 >&2 || true
    echo "iOS SQLite run timed out waiting for its checksum" >&2
    exit 1
    ;;
  browser)
    SPO_REQUIRE_CLEAN_TRIM=1 bash "$ROOT/scripts/platforms/wasm-sqlite.sh"
    grep -Fx "PLATFORM-SQLITE $expected" "$WORK/browser-sqlite.log" \
        || { echo "Browser SQLite checksum did not match" >&2; exit 1; }
    ;;
  browser-remote)
    bash "$ROOT/scripts/platforms/wasm-roundtrip.sh"
    ;;
  *)
    echo "Usage: $0 android-build|android-run|ios-build|ios-run|browser|browser-remote" >&2
    exit 2
    ;;
esac
