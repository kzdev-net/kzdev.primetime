#!/usr/bin/env bash
# Runs PrimeTime tests in a Linux container.
#
# Entry point for the Linux container test workflow. This file lives next to linuxtest.dockerfile in the Source
# directory and has the same modes and options as linuxtest.ps1.
#
# Modes:
#   unit    Run the unconstrained unit suite in the Linux container (default). Not implemented yet.
#   all     Run the unconstrained unit suite in the Linux container. Not implemented yet.
#   check   Verify the setup without building or running tests: derive the SDK line and runtime channels from the
#           target frameworks, verify Source/global.json is on that SDK line, verify Docker is reachable in Linux
#           containers mode, and verify the results directory can be used.
#   clean   Remove the Linux test image (primetime-linux-tests). Not implemented yet.
#
# Options:
#   --results-dir <path>           Results directory (default: <repo>/TestResults/linux).
#   --tfm <tfm>                    Limit unit and all runs to one derived test target framework (for example net8.0).
#   --test-filter <expr>           Restrict tests with a filter expression.
#   --coverage                     Collect Cobertura coverage for unconstrained unit and all runs (default off).
#   --constrained-wall-clock       Run the constrained wall-clock tests with one CPU and serialized xUnit.
#   --remove-nuget-volume          With 'clean', also remove the NuGet cache volume primetime-linux-nuget.
#   -h, --help                     Show usage and exit 0.
#
# Exit codes: 0 = pass, 1 = the test run executed and failed, 2 = no test verdict exists (guard, usage, or environment
# problem, image build or assertion failure, the container could not run, no result files were produced).
#
# Note: no 'set -e'. The check mode aggregates failures and the run modes map exit codes themselves, so control flow is
# explicit.

set -u

LT_LABEL_WIDTH=19
LT_IMAGE_NAME='primetime-linux-tests'
LT_NUGET_VOLUME_NAME='primetime-linux-nuget'
LT_NUGET_PACKAGES_PATH='/nuget'
LT_CONTAINER_RESULTS_PATH='/app/Tst/linux-tests-results'
LT_PROBLEMS=0
LT_TMP_FILES=""

#region Output helpers

lt_out() {
    printf '%s\n' "$1"
}

lt_err() {
    printf '%s\n' "$1" >&2
}

lt_usage_lines() {
    cat <<'EOF'
Usage: linuxtest.sh [unit|all|check|clean] [options]

Modes (default: unit):
  unit     Run the unconstrained unit suite in the Linux container (not implemented yet).
  all      Run the unconstrained unit suite in the Linux container (not implemented yet).
  check    Verify SDK/runtime derivation, global.json, Docker, and the results directory.
  clean    Remove the Linux test image (primetime-linux-tests) (not implemented yet).

Options:
  --results-dir <path>           Results directory (default: <repo>/TestResults/linux).
  --tfm <tfm>                    Limit unit and all runs to one test target framework (for example net8.0).
  --test-filter <expr>           Restrict tests with a filter expression.
  --coverage                     Collect Cobertura coverage for unconstrained unit and all runs (default off).
  --constrained-wall-clock       Run the constrained wall-clock tests with one CPU and serialized xUnit.
  --remove-nuget-volume          With clean, also remove the NuGet cache volume primetime-linux-nuget.
  -h, --help                     Show this help and exit 0.

Exit codes: 0 = pass, 1 = test failure, 2 = guard, usage, or environment problem (nothing was tested).
EOF
}

lt_report_line() {
    printf '  %-*s: %s\n' "$LT_LABEL_WIDTH" "$1" "$2"
}

lt_cleanup() {
    local file
    for file in $LT_TMP_FILES; do
        rm -f "$file"
    done
}

#endregion

#region Result helpers

# Each check sets LT_STATUS (PASS|FAIL|SKIPPED), LT_MESSAGE, and LT_VALUE (see lt_result_text).
lt_result() {
    LT_STATUS="$1"
    LT_MESSAGE="$2"
    LT_VALUE="$3"
}

lt_result_text() {
    if [ "$LT_STATUS" = "PASS" ]; then
        printf '%s' "$LT_VALUE"
    elif [ "$LT_STATUS" = "SKIPPED" ]; then
        printf 'SKIPPED (%s)' "$LT_MESSAGE"
    elif [ -z "$LT_VALUE" ]; then
        printf 'FAIL: %s' "$LT_MESSAGE"
    else
        printf '%s - FAIL: %s' "$LT_VALUE" "$LT_MESSAGE"
    fi
}

#endregion

#region Text helpers

lt_lower() {
    printf '%s' "$1" | tr '[:upper:]' '[:lower:]'
}

lt_trim() {
    local text="$1"
    text="${text#"${text%%[![:space:]]*}"}"
    text="${text%"${text##*[![:space:]]}"}"
    printf '%s' "$text"
}

# Prints the first non-blank line of stdin (trimmed), or nothing.
lt_first_line() {
    local line
    while IFS= read -r line || [ -n "$line" ]; do
        line="$(lt_trim "$(printf '%s' "$line" | tr -d '\r')")"
        if [ -n "$line" ]; then
            printf '%s' "$line"
            return 0
        fi
    done
    return 0
}

# Joins stdin lines with the given separator.
lt_join_lines() {
    local separator="$1" result="" line first=1
    while IFS= read -r line; do
        [ -z "$line" ] && continue
        if [ "$first" -eq 1 ]; then
            result="$line"
            first=0
        else
            result="${result}${separator}${line}"
        fi
    done
    printf '%s' "$result"
}

# Sorts "major.minor" version lines numerically (descending, unique).
lt_versions_desc() {
    grep -v '^$' | sort -t. -k1,1nr -k2,2nr -u
}

# Sorts "major.minor" version lines numerically (ascending, unique).
lt_versions_asc() {
    grep -v '^$' | sort -t. -k1,1n -k2,2n -u
}

#endregion

#region Argument parsing

LT_MODE=""
LT_RESULTS_DIR=""
LT_TFM=""
LT_TEST_FILTER=""
LT_COVERAGE=0
LT_CONSTRAINED_WALL_CLOCK=0
LT_REMOVE_NUGET_VOLUME=0
LT_HELP=0
LT_PARSE_ERROR=""
LT_FIRST_RESERVED=""
LT_TFM_SPECIFIED=0
LT_TEST_FILTER_SPECIFIED=0
LT_TFM_SPELLING=""
LT_TEST_FILTER_SPELLING=""
LT_REMOVE_NUGET_VOLUME_SPELLING=""
LT_COVERAGE_SPELLING=""
LT_CONSTRAINED_WALL_CLOCK_SPELLING=""

# Records the spelling of the first unimplemented option seen.
lt_note_reserved() {
    if [ -z "$LT_FIRST_RESERVED" ]; then
        LT_FIRST_RESERVED="$1"
    fi
}

lt_set_first_error() {
    if [ -z "$LT_PARSE_ERROR" ]; then
        LT_PARSE_ERROR="$1"
    fi
}

# Stores a value option. Arguments: option-name, variable-name, value.
lt_store_value() {
    if [ -z "$(lt_trim "$3")" ]; then
        lt_set_first_error "option '$1' requires a non-empty value"
        return 0
    fi
    printf -v "$2" '%s' "$3"
}

lt_parse_args() {
    local arg
    while [ $# -gt 0 ]; do
        arg="$1"
        shift
        case "$arg" in
            -h | --help)
                LT_HELP=1
                ;;
            --results-dir | --tfm | --test-filter)
                local var
                case "$arg" in
                    --results-dir) var=LT_RESULTS_DIR ;;
                    --tfm) var=LT_TFM ;;
                    *) var=LT_TEST_FILTER ;;
                esac
                if [ "$arg" = "--tfm" ]; then
                    LT_TFM_SPECIFIED=1
                    lt_note_reserved "$arg"
                    if [ -z "$LT_TFM_SPELLING" ]; then
                        LT_TFM_SPELLING="$arg"
                    fi
                elif [ "$arg" = "--test-filter" ]; then
                    LT_TEST_FILTER_SPECIFIED=1
                    lt_note_reserved "$arg"
                    if [ -z "$LT_TEST_FILTER_SPELLING" ]; then
                        LT_TEST_FILTER_SPELLING="$arg"
                    fi
                fi
                if [ $# -ge 1 ] && [ "${1#-}" = "$1" ]; then
                    lt_store_value "$arg" "$var" "$1"
                    shift
                else
                    lt_set_first_error "option '$arg' requires a value"
                fi
                ;;
            --results-dir=* | --tfm=* | --test-filter=*)
                local name="${arg%%=*}"
                if [ "$name" = "--tfm" ]; then
                    LT_TFM_SPECIFIED=1
                    lt_note_reserved "$arg"
                    if [ -z "$LT_TFM_SPELLING" ]; then
                        LT_TFM_SPELLING="$name"
                    fi
                elif [ "$name" = "--test-filter" ]; then
                    LT_TEST_FILTER_SPECIFIED=1
                    lt_note_reserved "$arg"
                    if [ -z "$LT_TEST_FILTER_SPELLING" ]; then
                        LT_TEST_FILTER_SPELLING="$name"
                    fi
                fi
                case "$name" in
                    --results-dir) lt_store_value "$name" LT_RESULTS_DIR "${arg#*=}" ;;
                    --tfm) lt_store_value "$name" LT_TFM "${arg#*=}" ;;
                    *) lt_store_value "$name" LT_TEST_FILTER "${arg#*=}" ;;
                esac
                ;;
            --coverage)
                if [ -z "$LT_COVERAGE_SPELLING" ]; then
                    LT_COVERAGE_SPELLING="$arg"
                fi
                lt_note_reserved "$arg"
                LT_COVERAGE=1
                ;;
            --constrained-wall-clock)
                if [ -z "$LT_CONSTRAINED_WALL_CLOCK_SPELLING" ]; then
                    LT_CONSTRAINED_WALL_CLOCK_SPELLING="$arg"
                fi
                lt_note_reserved "$arg"
                LT_CONSTRAINED_WALL_CLOCK=1
                ;;
            --remove-nuget-volume)
                if [ -z "$LT_REMOVE_NUGET_VOLUME_SPELLING" ]; then
                    LT_REMOVE_NUGET_VOLUME_SPELLING="$arg"
                fi
                lt_note_reserved "$arg"
                LT_REMOVE_NUGET_VOLUME=1
                ;;
            --coverage=*)
                if [ -z "$LT_COVERAGE_SPELLING" ]; then
                    LT_COVERAGE_SPELLING="${arg%%=*}"
                fi
                lt_note_reserved "${arg%%=*}"
                lt_set_first_error "option '$arg' does not take a value"
                ;;
            --constrained-wall-clock=*)
                if [ -z "$LT_CONSTRAINED_WALL_CLOCK_SPELLING" ]; then
                    LT_CONSTRAINED_WALL_CLOCK_SPELLING="${arg%%=*}"
                fi
                lt_note_reserved "${arg%%=*}"
                lt_set_first_error "option '$arg' does not take a value"
                ;;
            --remove-nuget-volume=*)
                if [ -z "$LT_REMOVE_NUGET_VOLUME_SPELLING" ]; then
                    LT_REMOVE_NUGET_VOLUME_SPELLING="${arg%%=*}"
                fi
                lt_note_reserved "${arg%%=*}"
                lt_set_first_error "option '$arg' does not take a value"
                ;;
            -*)
                lt_set_first_error "unknown option '$arg'"
                ;;
            *)
                if [ -n "$LT_MODE" ]; then
                    lt_set_first_error "more than one mode specified ('$LT_MODE' and '$arg')"
                else
                    LT_MODE="$arg"
                fi
                ;;
        esac
    done

    if [ -z "$LT_MODE" ]; then
        LT_MODE="unit"
    else
        LT_MODE="$(lt_lower "$LT_MODE")"
        case "$LT_MODE" in
            unit | all | check | clean) ;;
            *) lt_set_first_error "unknown mode '$LT_MODE'" ;;
        esac
    fi
}

#endregion

#region Paths

# Prints an absolute, normalized path (no trailing slash except for the root). Does not touch the file system.
lt_abs_path() (
    path="$1"
    case "$path" in
        /*) ;;
        *) path="$PWD/$path" ;;
    esac
    result=""
    IFS='/'
    set -f
    for segment in $path; do
        case "$segment" in
            '' | .) ;;
            ..) result="${result%/*}" ;;
            *) result="$result/$segment" ;;
        esac
    done
    if [ -z "$result" ]; then
        result="/"
    fi
    printf '%s' "$result"
)

lt_source_root() {
    local script_path="${BASH_SOURCE[0]}"
    local script_dir
    script_dir="$(cd "$(dirname "$script_path")" > /dev/null 2>&1 && pwd)"
    lt_abs_path "$script_dir"
}

# Arguments: results-dir (may be empty), source-root.
lt_resolve_results_dir() {
    local path="$1" source_root="$2"
    if [ -z "$path" ]; then
        path="$(dirname "$source_root")/TestResults/linux"
    fi
    lt_abs_path "$path"
}

#endregion

#region Derivation

# Prints the relative paths (using / separators) of the files that can declare target frameworks, sorted ordinally.
lt_scan_files() {
    local root="$1" file
    find "$root" \
        \( -type d \( -name bin -o -name obj -o -name .vs -o -name .idea -o -name .vscode -o -name TestResults \
        -o -name linux-tests-results -o -name BenchmarkDotNet.Artifacts -o -name node_modules -o -name .git \) -prune \) \
        -o -type f \( -name Directory.Build.props -o -name Directory.Build.targets -o -name '*.csproj' \) -print 2> /dev/null |
        while IFS= read -r file; do
            printf '%s\n' "${file#"$root"/}"
        done | LC_ALL=C sort
}

# Prints the text content of every TargetFramework/TargetFrameworks element in a file, one per line.
lt_extract_tfm_values() {
    awk '
        { s = s $0 " " }
        END {
            out = ""
            while ((i = index(s, "<!--")) > 0) {
                out = out substr(s, 1, i - 1)
                s = substr(s, i + 4)
                j = index(s, "-->")
                if (j == 0) { s = ""; break }
                s = substr(s, j + 3)
            }
            print out s
        }' "$1" |
        tr '\t\r' '  ' |
        grep -o -i -E '<TargetFrameworks?([[:space:]][^>]*)?>[^<]*</TargetFrameworks?[[:space:]]*>' |
        sed -E 's/^<[^>]*>//; s/<[^<]*$//'
}

# Derivation outputs (set by lt_derive).
LT_DV_FAILURE=""
LT_DV_HIGHEST=""
LT_DV_SDK_LINE=""
LT_DV_TEST_TFMS=""
LT_DV_CHANNELS=""
LT_DV_SOURCES=""
LT_DV_IGNORED=""
LT_DV_WARNINGS=""

lt_derive() {
    local root="$1" rel file value token trimmed major minor version suffix
    local declarations="" ignored="" warnings="" nl=$'\n'
    local token_pattern='^net([0-9]+)\.([0-9]+)(-.+)?$'

    while IFS= read -r rel; do
        [ -z "$rel" ] && continue
        file="$root/$rel"
        while IFS= read -r value; do
            while IFS= read -r token; do
                trimmed="$(lt_trim "$token")"
                [ -z "$trimmed" ] && continue
                case "$trimmed" in
                    *'$('*)
                        ignored="${ignored}${trimmed}${nl}"
                        warnings="${warnings}WARNING: unresolved MSBuild property in target framework value '${trimmed}' in ${rel}; it was ignored.${nl}"
                        continue
                        ;;
                esac
                if [[ "$(lt_lower "$trimmed")" =~ $token_pattern ]] && [ $((10#${BASH_REMATCH[1]})) -ge 5 ]; then
                    major=$((10#${BASH_REMATCH[1]}))
                    minor=$((10#${BASH_REMATCH[2]}))
                    suffix="${BASH_REMATCH[3]}"
                    version="${major}.${minor}"
                    if [ -n "$suffix" ]; then
                        warnings="${warnings}WARNING: platform-specific target framework '${trimmed}' in ${rel} was normalized to net${version}; it generally cannot build in a Linux container.${nl}"
                    fi
                    declarations="${declarations}${rel}|${version}${nl}"
                else
                    ignored="${ignored}${trimmed}${nl}"
                fi
            done <<< "$(printf '%s\n' "$value" | tr ';' '\n')"
        done <<< "$(lt_extract_tfm_values "$file")"
    done <<< "$(lt_scan_files "$root")"

    local all_versions test_versions
    all_versions="$(printf '%s' "$declarations" | awk -F'|' 'NF == 2 { print $2 }' | lt_versions_desc)"
    test_versions="$(printf '%s' "$declarations" | awk -F'|' 'NF == 2 && index($1, "Tst/") == 1 { print $2 }' | lt_versions_desc)"

    LT_DV_FAILURE=""
    LT_DV_HIGHEST=""
    LT_DV_SDK_LINE=""
    LT_DV_TEST_TFMS=""
    LT_DV_CHANNELS=""
    LT_DV_SOURCES=""
    if [ -z "$all_versions" ]; then
        LT_DV_FAILURE="NoTfms"
    else
        LT_DV_SDK_LINE="$(printf '%s\n' "$all_versions" | head -n 1)"
        LT_DV_HIGHEST="net${LT_DV_SDK_LINE}"
        LT_DV_SOURCES="$(printf '%s' "$declarations" | awk -F'|' -v v="$LT_DV_SDK_LINE" 'NF == 2 && $2 == v && !seen[$1]++ { print $1 }')"
        if [ -z "$test_versions" ]; then
            LT_DV_FAILURE="NoTestTfms"
        else
            LT_DV_TEST_TFMS="$(printf '%s\n' "$test_versions" | sed 's/^/net/')"
            LT_DV_CHANNELS="$(printf '%s\n' "$test_versions" | grep -v -x -F "$LT_DV_SDK_LINE" | lt_versions_asc | lt_join_lines ',')"
        fi
    fi
    LT_DV_IGNORED="$(printf '%s' "$ignored" | grep -v '^$' | LC_ALL=C sort -u)"
    LT_DV_WARNINGS="$(printf '%s' "$warnings" | grep -v '^$' | awk '!seen[$0]++')"
}

# Prints the docker build argument list (one argument per line). The only place SDK_VERSION and RUNTIME_CHANNELS
# build arguments are constructed; both are always emitted, and RUNTIME_CHANNELS may be empty.
lt_docker_build_args() {
    printf '%s\n' '--build-arg' "SDK_VERSION=${LT_DV_SDK_LINE}" '--build-arg' "RUNTIME_CHANNELS=${LT_DV_CHANNELS}"
}

# Prints the docker run arguments (one per line) that supply the run-time expectations for linuxtest-assert.sh. The only
# place they are constructed; they come from the same derivation as the build arguments, and
# LINUXTEST_RUNTIME_CHANNELS is always supplied (possibly empty).
lt_docker_assert_args() {
    printf '%s\n' '-e' "LINUXTEST_SDK_LINE=${LT_DV_SDK_LINE}" '-e' "LINUXTEST_RUNTIME_CHANNELS=${LT_DV_CHANNELS}"
}

lt_no_tfms_message() {
    printf '%s' "no .NET 5+ target framework is declared in Directory.Build.props, Directory.Build.targets, or *.csproj files under the Source directory."
}

lt_no_test_tfms_message() {
    printf '%s' "no .NET 5+ target framework is declared under Tst; runtime channels cannot be derived."
}

#endregion

#region Guard checks

lt_check_layout() {
    local root="$1" missing="" name
    for name in linuxtest.dockerfile global.json; do
        if [ ! -f "$root/$name" ]; then
            if [ -z "$missing" ]; then
                missing="$name"
            else
                missing="${missing}, ${name}"
            fi
        fi
    done
    if [ -n "$missing" ]; then
        lt_result FAIL "missing required file(s) in ${root}: ${missing}. linuxtest must run from the Source directory next to linuxtest.dockerfile and global.json." ""
        return 0
    fi
    lt_result PASS "" "OK"
}

lt_check_global_json() {
    local root="$1" path="$1/global.json" text actual actual_line value message
    local version_pattern='^([0-9]+)\.([0-9]+)([.-].*)?$'
    if [ ! -f "$path" ]; then
        lt_result SKIPPED "global.json is missing" ""
        return 0
    fi
    text="$(tr '\n\r\t' '   ' < "$path")"
    actual="$(printf '%s' "$text" | sed -n -E 's/.*"sdk"[[:space:]]*:[[:space:]]*\{[^}]*"version"[[:space:]]*:[[:space:]]*"([^"]*)".*/\1/p')"
    if [ -z "$(printf '%s' "$text" | grep -E '"sdk"[[:space:]]*:[[:space:]]*\{[^}]*"version"[[:space:]]*:[[:space:]]*"[^"]*"')" ]; then
        lt_result FAIL "Source/global.json has no sdk.version value. Set sdk.version to a ${LT_DV_SDK_LINE}.x SDK." ""
        return 0
    fi
    if ! [[ "$actual" =~ $version_pattern ]]; then
        lt_result FAIL "Source/global.json sdk.version '${actual}' is not a parsable version (expected <major>.<minor>.<patch>). Set it to a ${LT_DV_SDK_LINE}.x SDK." ""
        return 0
    fi
    actual_line="$((10#${BASH_REMATCH[1]})).$((10#${BASH_REMATCH[2]}))"
    value="${actual} (line ${actual_line})"
    if [ "$actual_line" != "$LT_DV_SDK_LINE" ]; then
        message="DRIFT: highest target framework is ${LT_DV_HIGHEST} (SDK line ${LT_DV_SDK_LINE}, declared in $(printf '%s\n' "$LT_DV_SOURCES" | head -n 1)), but Source/global.json sdk.version is ${actual} (line ${actual_line}). Update sdk.version in Source/global.json to a ${LT_DV_SDK_LINE}.x SDK, or correct the TargetFrameworks declaration."
        lt_result FAIL "$message" "$value"
        return 0
    fi
    lt_result PASS "" "${value} - OK"
}

lt_check_docker() {
    local err_file output error_line output_line rc os_type server_version message
    if ! command -v docker > /dev/null 2>&1; then
        lt_result FAIL "Docker CLI not found on PATH." ""
        return 0
    fi

    err_file="$(mktemp "${TMPDIR:-/tmp}/linuxtest.XXXXXX")"
    LT_TMP_FILES="$LT_TMP_FILES $err_file"
    output="$(docker info --format '{{.OSType}}|{{.ServerVersion}}' 2> "$err_file")"
    rc=$?
    error_line="$(lt_first_line < "$err_file")"
    output_line="$(printf '%s\n' "$output" | lt_first_line)"
    rm -f "$err_file"

    if [ "$rc" -ne 0 ] || [ -z "$output_line" ] || [ "${output_line#*|}" = "$output_line" ]; then
        message="Cannot reach the Docker daemon"
        if [ -n "$error_line" ]; then
            message="${message}: ${error_line%.}"
        fi
        message="${message}. Start Docker Desktop or the Docker service."
        lt_result FAIL "$message" ""
        return 0
    fi

    os_type="$(lt_trim "${output_line%%|*}")"
    server_version="$(lt_trim "${output_line#*|}")"
    if [ "$(lt_lower "$os_type")" != "linux" ]; then
        lt_result FAIL "Docker is not in Linux containers mode (OSType=${os_type}). Switch Docker to Linux containers." ""
        return 0
    fi
    lt_result PASS "" "OK - Linux containers, server ${server_version}"
}

# Creates and removes a probe file in the directory. Returns 0 when the directory is writable.
lt_probe_writable() {
    local probe="$1/.linuxtest-probe-$$-${RANDOM}${RANDOM}"
    if (set -C; : > "$probe") 2> /dev/null; then
        rm -f "$probe"
        return 0
    fi
    rm -f "$probe"
    return 1
}

lt_check_results_dir() {
    local path="$1" probe_dir ancestor will_create=0
    case "$path" in
        *,* | *'"'*)
            lt_result FAIL "the path contains ',' or '\"', which cannot be used in a Docker --mount value." "$path"
            return 0
            ;;
    esac
    if [ -f "$path" ]; then
        lt_result FAIL "the path exists and is a file, not a directory." "$path"
        return 0
    fi
    if [ -d "$path" ]; then
        probe_dir="$path"
    else
        will_create=1
        ancestor="$(dirname "$path")"
        while [ ! -e "$ancestor" ] && [ "$ancestor" != "/" ] && [ "$ancestor" != "." ]; do
            ancestor="$(dirname "$ancestor")"
        done
        if [ ! -d "$ancestor" ]; then
            lt_result FAIL "cannot create the results directory because '${ancestor}' is not a directory." "$path"
            return 0
        fi
        probe_dir="$ancestor"
    fi
    if ! lt_probe_writable "$probe_dir"; then
        lt_result FAIL "'${probe_dir}' is not writable." "$path"
        return 0
    fi
    if [ "$will_create" -eq 1 ]; then
        lt_result PASS "" "${path} - OK (will be created)"
    else
        lt_result PASS "" "${path} - OK"
    fi
}

#endregion

#region Modes

lt_count_if_failed() {
    if [ "$LT_STATUS" = "FAIL" ]; then
        LT_PROBLEMS=$((LT_PROBLEMS + 1))
    fi
}

# Prints a list of "net<version>" lines (stdin) joined with ", ".
lt_tfm_list() {
    lt_join_lines ', '
}

lt_run_check() {
    local source_root="$1" results_dir="$2" resolved warning channel_text
    LT_PROBLEMS=0

    lt_out "linuxtest check"
    lt_report_line "Source root" "$source_root"

    lt_check_layout "$source_root"
    if [ "$LT_STATUS" = "FAIL" ]; then
        lt_report_line "Layout" "$(lt_result_text)"
        lt_count_if_failed
    fi

    lt_derive "$source_root"

    if [ "$LT_DV_FAILURE" = "NoTfms" ]; then
        lt_report_line "Highest TFM" "FAIL: $(lt_no_tfms_message)"
        lt_report_line "SDK line" "SKIPPED (no TFMs)"
        lt_report_line "Test TFMs" "SKIPPED (no TFMs)"
        lt_report_line "Runtime channels" "SKIPPED (no TFMs)"
        LT_PROBLEMS=$((LT_PROBLEMS + 1))
    else
        lt_report_line "Highest TFM" "${LT_DV_HIGHEST} (declared in: $(printf '%s\n' "$LT_DV_SOURCES" | lt_join_lines ', '))"
        lt_report_line "SDK line" "$LT_DV_SDK_LINE"
        if [ "$LT_DV_FAILURE" = "NoTestTfms" ]; then
            lt_report_line "Test TFMs" "FAIL: $(lt_no_test_tfms_message)"
            lt_report_line "Runtime channels" "SKIPPED (no test TFMs)"
            LT_PROBLEMS=$((LT_PROBLEMS + 1))
        else
            lt_report_line "Test TFMs" "$(printf '%s\n' "$LT_DV_TEST_TFMS" | lt_tfm_list)"
            channel_text="$LT_DV_CHANNELS"
            if [ -z "$channel_text" ]; then
                channel_text="(none)"
            fi
            lt_report_line "Runtime channels" "$channel_text"
        fi
    fi

    if [ -n "$LT_DV_IGNORED" ]; then
        lt_report_line "Ignored TFMs" "$(printf '%s\n' "$LT_DV_IGNORED" | lt_tfm_list)"
    else
        lt_report_line "Ignored TFMs" "(none)"
    fi

    if [ "$LT_DV_FAILURE" = "NoTfms" ]; then
        lt_report_line "global.json SDK" "SKIPPED (no TFMs)"
        lt_report_line "Docker build args" "SKIPPED (no TFMs)"
    elif [ "$LT_DV_FAILURE" = "NoTestTfms" ]; then
        lt_report_line "global.json SDK" "SKIPPED (no test TFMs)"
        lt_report_line "Docker build args" "SKIPPED (no test TFMs)"
    else
        lt_check_global_json "$source_root"
        lt_report_line "global.json SDK" "$(lt_result_text)"
        lt_count_if_failed
        lt_report_line "Docker build args" "$(lt_docker_build_args | lt_join_lines ' ')"
    fi

    lt_check_docker
    lt_report_line "Docker" "$(lt_result_text)"
    lt_count_if_failed

    resolved="$(lt_resolve_results_dir "$results_dir" "$source_root")"
    lt_check_results_dir "$resolved"
    lt_report_line "Results directory" "$(lt_result_text)"
    lt_count_if_failed

    if [ -n "$LT_DV_WARNINGS" ]; then
        while IFS= read -r warning; do
            lt_out "$warning"
        done <<< "$LT_DV_WARNINGS"
    fi

    if [ "$LT_PROBLEMS" -eq 0 ]; then
        lt_out "linuxtest: PASS (check)"
        return 0
    fi
    lt_out "linuxtest: FAIL (check) - ${LT_PROBLEMS} problem(s)"
    return 2
}

# Prints the warning text when the results directory is inside the Source build context and no path segment below Source
# is excluded by Source/.dockerignore; prints nothing otherwise. Arguments: results-path, source-root.
# Unused by check in this phase.
lt_results_dir_warning() (
    results="$1"
    root="${2%/}"
    relative=""
    case "$results" in
        "$root") ;;
        "$root"/*) relative="${results#"$root"/}" ;;
        *) exit 0 ;;
    esac
    IFS='/'
    set -f
    for segment in $relative; do
        case "$segment" in
            bin | obj | TestResults | linux-tests-results | BenchmarkDotNet.Artifacts | .vs | .idea | .vscode) exit 0 ;;
        esac
    done
    printf "WARNING: results directory '%s' is inside the Source build context and is not excluded by Source/.dockerignore; it will be sent to Docker on every build and will invalidate the image cache layers after the source copy. Use the default location or a path outside Source." "$results"
)

lt_run_unimplemented() {
    local mode="$1"
    lt_out "linuxtest: '${mode}' is not implemented yet."
    lt_out "linuxtest: FAIL (${mode}) - mode not implemented yet"
    return 2
}

lt_main() {
    lt_parse_args "$@"

    if [ "$LT_HELP" -eq 1 ]; then
        lt_usage_lines
        return 0
    fi
    if [ -n "$LT_PARSE_ERROR" ]; then
        lt_err "linuxtest: error: ${LT_PARSE_ERROR}"
        lt_usage_lines >&2
        return 2
    fi

    if { [ "$LT_MODE" = "unit" ] || [ "$LT_MODE" = "all" ] || [ "$LT_MODE" = "clean" ]; } && [ -n "$LT_FIRST_RESERVED" ]; then
        lt_err "linuxtest: error: option '${LT_FIRST_RESERVED}' is not implemented yet and cannot be used with '${LT_MODE}'."
        lt_usage_lines >&2
        return 2
    fi

    case "$LT_MODE" in
        check)
            lt_run_check "$(lt_source_root)" "$LT_RESULTS_DIR"
            return $?
            ;;
        unit | all | clean)
            lt_run_unimplemented "$LT_MODE"
            return $?
            ;;
    esac
}

#endregion

trap lt_cleanup EXIT
lt_main "$@"
exit_code=$?
exit "$exit_code"
