#!/usr/bin/env bash
# Usage: bash tests/PlatformSmoke/run.sh android-build|android-run|browser|browser-remote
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
  browser)
    SPO_REQUIRE_CLEAN_TRIM=1 bash "$ROOT/scripts/platforms/wasm-sqlite.sh"
    grep -Fx "PLATFORM-SQLITE $expected" "$WORK/browser-sqlite.log" \
        || { echo "Browser SQLite checksum did not match" >&2; exit 1; }
    ;;
  browser-remote)
    bash "$ROOT/scripts/platforms/wasm-roundtrip.sh"
    ;;
  *)
    echo "Usage: $0 android-build|android-run|browser|browser-remote" >&2
    exit 2
    ;;
esac
