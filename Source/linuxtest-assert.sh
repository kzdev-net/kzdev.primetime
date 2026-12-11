#!/usr/bin/env bash
# In-image assertion for the Linux container test workflow.
#
# Run inside the primetime-linux-tests image by linuxtest.ps1 / linuxtest.sh (as 'bash /app/linuxtest-assert.sh'),
# after the image is built. The expected values are supplied at run time by the host script (the image carries no
# SDK or runtime metadata):
#
#   LINUXTEST_SDK_LINE          Required, non-empty. Expected SDK line (major.minor), for example 10.0.
#   LINUXTEST_RUNTIME_CHANNELS  Required to be set; may be empty. Comma-separated Microsoft.NETCore.App runtime
#                               channels (major.minor) that must be installed in addition to the SDK line.
#
# It reports the SDK that resolves under /app/global.json and verifies that every required Microsoft.NETCore.App
# runtime channel (the listed channels plus the SDK line) is installed. Exit code 0 = OK, 1 = assertion failed.
#
# Note: no 'set -e'. Every failure is collected and reported, so control flow is explicit.

set -u

LT_LABEL_WIDTH=19
app_dir="/app"
failed=0

lt_report_line() {
    printf '  %-*s: %s\n' "$LT_LABEL_WIDTH" "$1" "$2"
}

lt_trim() {
    local text="$1"
    text="${text#"${text%%[![:space:]]*}"}"
    text="${text%"${text##*[![:space:]]}"}"
    printf '%s' "$text"
}

if [ -z "${LINUXTEST_SDK_LINE:-}" ]; then
    lt_report_line "Image SDK" "FAIL: LINUXTEST_SDK_LINE was not supplied (the host script must pass the expected SDK line)."
    exit 1
fi
if [ -z "${LINUXTEST_RUNTIME_CHANNELS+x}" ]; then
    lt_report_line "Image runtimes" "FAIL: LINUXTEST_RUNTIME_CHANNELS was not supplied (it may be empty, but it must be set)."
    exit 1
fi

sdk_line="$LINUXTEST_SDK_LINE"

# SDK that resolves under global.json.
sdk_output="$(cd "$app_dir" 2>&1 && dotnet --version 2>&1)"
sdk_rc=$?
if [ "$sdk_rc" -ne 0 ]; then
    first_error="$(printf '%s\n' "$sdk_output" | tr -d '\r' | grep -v '^[[:space:]]*$' | head -n 1)"
    lt_report_line "Image SDK" "FAIL: 'dotnet --version' failed in ${app_dir} (exit code ${sdk_rc}): ${first_error}"
    failed=1
else
    sdk_version="$(printf '%s\n' "$sdk_output" | tr -d '\r' | grep -v '^[[:space:]]*$' | head -n 1)"
    sdk_version="$(lt_trim "$sdk_version")"
    actual_line="$(printf '%s' "$sdk_version" | sed -n -E 's/^([0-9]+)\.([0-9]+)\..*$/\1.\2/p')"
    if [ "$actual_line" = "$sdk_line" ]; then
        lt_report_line "Image SDK" "${sdk_version} (global.json, line ${sdk_line}) - OK"
    else
        lt_report_line "Image SDK" "${sdk_version} (global.json, line ${sdk_line}) - FAIL: SDK '${sdk_version}' is not on the expected line ${sdk_line}"
        failed=1
    fi
fi

# Required runtimes: the SDK line plus every listed channel (unique, in the order given).
required=""
channel_list="$(printf '%s' "$LINUXTEST_RUNTIME_CHANNELS" | tr ',' '\n')"
while IFS= read -r channel; do
    channel="$(lt_trim "$channel")"
    [ -z "$channel" ] && continue
    case " $required " in
        *" $channel "*) ;;
        *) required="${required:+$required }$channel" ;;
    esac
done <<< "$channel_list"
case " $required " in
    *" $sdk_line "*) ;;
    *) required="${required:+$required }$sdk_line" ;;
esac

runtimes_output="$(dotnet --list-runtimes 2>&1)"
runtimes_rc=$?
if [ "$runtimes_rc" -ne 0 ]; then
    first_error="$(printf '%s\n' "$runtimes_output" | tr -d '\r' | grep -v '^[[:space:]]*$' | head -n 1)"
    lt_report_line "Image runtimes" "FAIL: 'dotnet --list-runtimes' failed (exit code ${runtimes_rc}): ${first_error}"
    failed=1
else
    installed=""
    missing=""
    for channel in $required; do
        matches="$(printf '%s\n' "$runtimes_output" | tr -d '\r' |
            awk -v channel="$channel" '$1 == "Microsoft.NETCore.App" && index($2, channel ".") == 1 { print $2 }')"
        if [ -z "$matches" ]; then
            missing="${missing:+$missing, }Microsoft.NETCore.App ${channel}.x"
        else
            while IFS= read -r version; do
                installed="${installed:+$installed,}${version}"
            done <<< "$matches"
        fi
    done
    if [ -n "$missing" ]; then
        lt_report_line "Image runtimes" "${installed:-(none)} - FAIL: missing runtime(s): ${missing}"
        failed=1
    else
        lt_report_line "Image runtimes" "${installed} - OK"
    fi
fi

exit "$failed"
