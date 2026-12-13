#!/usr/bin/env bash
# Runs PrimeTime tests in a Linux container.
#
# Entry point for the Linux container test workflow. This file lives next to linuxtest.dockerfile in the Source
# directory and has the same modes and options as linuxtest.ps1.
#
# Modes:
#   unit    Run the unconstrained Linux unit surface in the container (default): verify the setup, build the image,
#           verify the SDK and runtimes inside it, run the five unit projects on every derived test target framework
#           (net8.0 then net10.0 today), skip net481 visibly, and print a PASS or FAIL summary.
#           With --constrained-wall-clock, run only the constrained wall-clock tests. --tfm limits the run to one
#           derived test target framework, including constrained runs. --test-filter restricts unconstrained tests
#           with --filter and applies the constrained class/VSTest mapping when --constrained-wall-clock is set.
#   all     Run the same unconstrained Linux unit surface as 'unit'. Does not run the constrained wall-clock tests
#           unless --constrained-wall-clock is set; then it runs the unconstrained suite first, then the constrained
#           wall-clock tests. Reports every selected TFM failure and every constrained failure.
#           --tfm and --test-filter apply to the surfaces this mode runs.
#   check   Verify the setup without building or running tests: derive the SDK line and runtime channels from the
#           target frameworks, verify Source/global.json is on that SDK line, verify Docker is reachable in Linux
#           containers mode, and verify the results directory can be used.
#   clean   Remove the Linux test image (primetime-linux-tests). A missing image is not an error. Refuses (exit 2)
#           when containers created from the image exist; it never removes containers or host results.
#           Without --remove-nuget-volume the NuGet cache volume is left in place. With --remove-nuget-volume the
#           volume primetime-linux-nuget is also removed after the image. A missing volume is not an error.
#
# Options:
#   --results-dir <path>           Results directory (default: <repo>/TestResults/linux). Active for unit and all.
#   --tfm <tfm>                    Limit unit and all runs to one derived test target framework (for example net8.0),
#                                  including constrained runs.
#   --test-filter <expr>           Restrict unconstrained tests with a --filter expression. When
#                                  --constrained-wall-clock is set, a class name maps to -class and a VSTest-style
#                                  expression uses serialized dotnet test.
#   --coverage                     Collect Cobertura XML for unconstrained unit and for the unconstrained surface
#                                  of all (default off). May combine with --tfm, --test-filter, and --results-dir
#                                  on unconstrained runs. Cannot be used with constrained wall-clock unit runs.
#                                  On all --constrained-wall-clock --coverage, coverage applies only to the
#                                  unconstrained surface. Constrained runs stay coverage-off. Cannot be used
#                                  with clean.
#   --constrained-wall-clock       Run the constrained wall-clock tests with one CPU and serialized xUnit.
#                                  unit runs only those tests. all runs unconstrained tests first, then the
#                                  constrained tests. Default surface: entire KZDev.PrimeTime.UnitTests and
#                                  entire KZDev.SystemClock.PrimeTime.UnitTests, Release, net10.0.
#                                  all without this option does not run the constrained tests. clean does not
#                                  accept this option.
#   --remove-nuget-volume          Valid only with 'clean'. Also remove the NuGet cache volume
#                                  primetime-linux-nuget.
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
LT_SOLUTION_FILE_NAME='KZDev.PrimeTime.slnx'
LT_UNIT_PROJECTS=(
    'KZDev.PrimeTime.UnitTests'
    'KZDev.PrimeTime.Testing.UnitTests'
    'KZDev.SystemClock.PrimeTime.UnitTests'
    'KZDev.SystemClock.PrimeTime.Testing.UnitTests'
    'KZDev.PrimeTime.Tools.UnitTests'
)
LT_CONSTRAINED_PROJECTS=(
    'KZDev.PrimeTime.UnitTests'
    'KZDev.SystemClock.PrimeTime.UnitTests'
)
LT_CONSTRAINED_DEFAULT_TFM='net10.0'
LT_WALLCLOCK_DIRECTORY_NAME='wall-clock'
LT_CONTAINER_CHOWN_HELPER_PATH='/app/linuxtest-chown.sh'
LT_COVERAGE_COLLECT_ARGUMENT='XPlat Code Coverage;Format=cobertura'
LT_COVERAGE_FILE_SUFFIX='.cobertura.xml'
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
  unit     Run the unconstrained Linux unit surface in the container.
           With --constrained-wall-clock, run only the constrained wall-clock tests.
  all      Run the unconstrained Linux unit surface in the container.
           With --constrained-wall-clock, run unconstrained tests first, then the constrained wall-clock tests.
  check    Verify SDK/runtime derivation, global.json, Docker, and the results directory.
  clean    Remove the Linux test image (primetime-linux-tests).

Options:
  --results-dir <path>           Results directory (default: <repo>/TestResults/linux).
  --tfm <tfm>                    Limit unit and all runs to one derived test target framework
                                 (for example net8.0), including constrained runs.
  --test-filter <expr>           Restrict unconstrained tests with a --filter expression. When
                                 --constrained-wall-clock is set, a class name maps to -class and a
                                 VSTest-style expression uses serialized dotnet test.
  --coverage                     Collect Cobertura XML for unconstrained unit and for the unconstrained
                                 surface of all (default off). May combine with --tfm, --test-filter, and
                                 --results-dir on unconstrained runs. Cannot be used with constrained
                                 wall-clock unit runs. On all --constrained-wall-clock --coverage, coverage
                                 applies only to the unconstrained surface. Constrained runs stay
                                 coverage-off. Cannot be used with clean.
  --constrained-wall-clock       Run the constrained wall-clock tests with one CPU and serialized xUnit.
                                 unit runs only those tests. all runs unconstrained tests first, then the
                                 constrained tests. Default surface: entire KZDev.PrimeTime.UnitTests and
                                 entire KZDev.SystemClock.PrimeTime.UnitTests, Release, net10.0.
                                 all without this option does not run the constrained tests. clean does not
                                 accept this option.
  --remove-nuget-volume          Valid only with clean. Also remove the NuGet cache volume
                                 primetime-linux-nuget.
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
LT_FIRST_CLEAN_FILTER_SPELLING=""
LT_TFM_NORMALIZED=""
LT_TFM_REASON=""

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
                    if [ -z "$LT_TFM_SPELLING" ]; then
                        LT_TFM_SPELLING="$arg"
                    fi
                    if [ -z "$LT_FIRST_CLEAN_FILTER_SPELLING" ]; then
                        LT_FIRST_CLEAN_FILTER_SPELLING="$arg"
                    fi
                elif [ "$arg" = "--test-filter" ]; then
                    LT_TEST_FILTER_SPECIFIED=1
                    if [ -z "$LT_TEST_FILTER_SPELLING" ]; then
                        LT_TEST_FILTER_SPELLING="$arg"
                    fi
                    if [ -z "$LT_FIRST_CLEAN_FILTER_SPELLING" ]; then
                        LT_FIRST_CLEAN_FILTER_SPELLING="$arg"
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
                    if [ -z "$LT_TFM_SPELLING" ]; then
                        LT_TFM_SPELLING="$name"
                    fi
                    if [ -z "$LT_FIRST_CLEAN_FILTER_SPELLING" ]; then
                        LT_FIRST_CLEAN_FILTER_SPELLING="$arg"
                    fi
                elif [ "$name" = "--test-filter" ]; then
                    LT_TEST_FILTER_SPECIFIED=1
                    if [ -z "$LT_TEST_FILTER_SPELLING" ]; then
                        LT_TEST_FILTER_SPELLING="$name"
                    fi
                    if [ -z "$LT_FIRST_CLEAN_FILTER_SPELLING" ]; then
                        LT_FIRST_CLEAN_FILTER_SPELLING="$arg"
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
                LT_COVERAGE=1
                ;;
            --constrained-wall-clock)
                if [ -z "$LT_CONSTRAINED_WALL_CLOCK_SPELLING" ]; then
                    LT_CONSTRAINED_WALL_CLOCK_SPELLING="$arg"
                fi
                LT_CONSTRAINED_WALL_CLOCK=1
                ;;
            --remove-nuget-volume)
                if [ -z "$LT_REMOVE_NUGET_VOLUME_SPELLING" ]; then
                    LT_REMOVE_NUGET_VOLUME_SPELLING="$arg"
                fi
                LT_REMOVE_NUGET_VOLUME=1
                ;;
            --coverage=*)
                if [ -z "$LT_COVERAGE_SPELLING" ]; then
                    LT_COVERAGE_SPELLING="${arg%%=*}"
                fi
                lt_set_first_error "option '$arg' does not take a value"
                ;;
            --constrained-wall-clock=*)
                if [ -z "$LT_CONSTRAINED_WALL_CLOCK_SPELLING" ]; then
                    LT_CONSTRAINED_WALL_CLOCK_SPELLING="${arg%%=*}"
                fi
                lt_set_first_error "option '$arg' does not take a value"
                ;;
            --remove-nuget-volume=*)
                if [ -z "$LT_REMOVE_NUGET_VOLUME_SPELLING" ]; then
                    LT_REMOVE_NUGET_VOLUME_SPELLING="${arg%%=*}"
                fi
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
    local source_root="$1" results_dir="$2" resolved warning channel_text directory_warning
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
    directory_warning="$(lt_results_dir_warning "$resolved" "$source_root")"
    if [ -n "$directory_warning" ]; then
        lt_out "$directory_warning"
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
# Used by check, unit, and all.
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

# Prints the final FAIL summary line. Arguments: mode, reason, results-path (may be empty).
lt_fail_summary() {
    local text="linuxtest: FAIL ($1) - $2"
    if [ -n "${3:-}" ]; then
        text="${text} - results: $3"
    fi
    lt_out "$text"
}

# Shared guard sequence for the run modes: layout, derivation, global.json drift, Docker preflight, and results directory
# preflight, fail-fast. Prints the run header (and the failing labeled line on failure). Arguments: mode, source-root,
# results-dir. Sets LT_GUARD_REASON and LT_GUARD_RESULTS_PATH; returns 0 on success, 1 on failure. The derivation is left
# in the LT_DV_* variables.
LT_GUARD_REASON=""
LT_GUARD_RESULTS_PATH=""
lt_guard_sequence() {
    local mode="$1" source_root="$2" results_dir="$3" channel_text warning directory_warning
    LT_GUARD_REASON=""
    LT_GUARD_RESULTS_PATH=""

    lt_out "linuxtest ${mode}"
    lt_report_line "Source root" "$source_root"

    lt_check_layout "$source_root"
    if [ "$LT_STATUS" = "FAIL" ]; then
        lt_report_line "Layout" "$(lt_result_text)"
        LT_GUARD_REASON="layout check failed"
        return 1
    fi

    lt_derive "$source_root"
    if [ "$LT_DV_FAILURE" = "NoTfms" ]; then
        lt_report_line "Highest TFM" "FAIL: $(lt_no_tfms_message)"
        LT_GUARD_REASON="no target frameworks found"
        return 1
    fi
    lt_report_line "Highest TFM" "${LT_DV_HIGHEST} (declared in: $(printf '%s\n' "$LT_DV_SOURCES" | lt_join_lines ', '))"
    lt_report_line "SDK line" "$LT_DV_SDK_LINE"
    if [ "$LT_DV_FAILURE" = "NoTestTfms" ]; then
        lt_report_line "Test TFMs" "FAIL: $(lt_no_test_tfms_message)"
        LT_GUARD_REASON="no test target frameworks found"
        return 1
    fi
    lt_report_line "Test TFMs" "$(printf '%s\n' "$LT_DV_TEST_TFMS" | lt_tfm_list)"
    channel_text="$LT_DV_CHANNELS"
    if [ -z "$channel_text" ]; then
        channel_text="(none)"
    fi
    lt_report_line "Runtime channels" "$channel_text"

    lt_check_global_json "$source_root"
    if [ "$LT_STATUS" = "FAIL" ]; then
        lt_report_line "global.json SDK" "$(lt_result_text)"
        LT_GUARD_REASON="global.json check failed"
        return 1
    fi

    lt_check_docker
    if [ "$LT_STATUS" = "FAIL" ]; then
        lt_report_line "Docker" "$(lt_result_text)"
        LT_GUARD_REASON="Docker preflight failed"
        return 1
    fi

    LT_GUARD_RESULTS_PATH="$(lt_resolve_results_dir "$results_dir" "$source_root")"
    lt_check_results_dir "$LT_GUARD_RESULTS_PATH"
    if [ "$LT_STATUS" = "FAIL" ]; then
        lt_report_line "Results directory" "$(lt_result_text)"
        LT_GUARD_REASON="results directory check failed"
        return 1
    fi

    lt_report_line "Image" "$LT_IMAGE_NAME"
    lt_report_line "NuGet volume" "$LT_NUGET_VOLUME_NAME"
    lt_report_line "Results directory" "$LT_GUARD_RESULTS_PATH"
    if [ -n "$LT_DV_WARNINGS" ]; then
        while IFS= read -r warning; do
            lt_out "$warning"
        done <<< "$LT_DV_WARNINGS"
    fi
    directory_warning="$(lt_results_dir_warning "$LT_GUARD_RESULTS_PATH" "$source_root")"
    if [ -n "$directory_warning" ]; then
        lt_out "$directory_warning"
    fi
    return 0
}

# Validates LT_TFM against the derived test target frameworks. Sets LT_TFM_NORMALIZED on success and LT_TFM_REASON
# on failure. Returns 0 on success, 1 on failure.
lt_validate_tfm() {
    local value="$1" lowered major minor normalized tfm found=0
    LT_TFM_REASON=""
    LT_TFM_NORMALIZED=""
    lowered="$(lt_lower "$value")"
    if [ "$lowered" = "net481" ]; then
        LT_TFM_REASON="unknown test target framework '${value}'"
        return 1
    fi
    if ! [[ "$lowered" =~ ^net([0-9]+)\.([0-9]+)$ ]]; then
        LT_TFM_REASON="invalid target framework filter '${value}'"
        return 1
    fi
    major=$((10#${BASH_REMATCH[1]}))
    minor=$((10#${BASH_REMATCH[2]}))
    normalized="net${major}.${minor}"
    while IFS= read -r tfm; do
        [ -z "$tfm" ] && continue
        if [ "$tfm" = "$normalized" ]; then
            found=1
            break
        fi
    done <<< "$LT_DV_TEST_TFMS"
    if [ "$found" -ne 1 ]; then
        LT_TFM_REASON="unknown test target framework '${value}'"
        return 1
    fi
    LT_TFM_NORMALIZED="$normalized"
    return 0
}

# Shared prepare sequence of the run modes: guard sequence, TFM filter validation, results directory creation,
# one image build, and one in-image assertion. Prints the FAIL summary itself when a step fails. Arguments: mode,
# source-root, results-dir, fail-prefix. Returns 0 on success and sets LT_PREPARE_RESULTS_PATH; returns 1 on failure.
LT_PREPARE_RESULTS_PATH=""
lt_prepare() {
    local mode="$1" source_root="$2" results_dir="$3" fail_prefix="${4:-}" results_path rc line
    local -a build_args=() assert_args=()
    LT_PREPARE_RESULTS_PATH=""
    LT_TFM_NORMALIZED=""

    if ! lt_guard_sequence "$mode" "$source_root" "$results_dir"; then
        lt_fail_summary "$mode" "${fail_prefix}${LT_GUARD_REASON}" ""
        return 1
    fi
    results_path="$LT_GUARD_RESULTS_PATH"

    if [ "$LT_TFM_SPECIFIED" -eq 1 ]; then
        if ! lt_validate_tfm "$LT_TFM"; then
            lt_fail_summary "$mode" "${fail_prefix}${LT_TFM_REASON}" ""
            return 1
        fi
    fi

    if ! mkdir -p "$results_path"; then
        lt_err "linuxtest: error: cannot create '${results_path}'"
        lt_fail_summary "$mode" "${fail_prefix}could not create the results directory" ""
        return 1
    fi

    lt_out "linuxtest: building image '${LT_IMAGE_NAME}' ..."
    while IFS= read -r line; do
        build_args+=("$line")
    done < <(lt_docker_build_args)
    docker build "${build_args[@]}" -t "$LT_IMAGE_NAME" -f "${source_root}/linuxtest.dockerfile" "$source_root"
    rc=$?
    if [ "$rc" -ne 0 ]; then
        lt_fail_summary "$mode" "${fail_prefix}image build failed (docker build exit code ${rc})" "$results_path"
        return 1
    fi

    lt_out "linuxtest: verifying image SDK and runtimes ..."
    while IFS= read -r line; do
        assert_args+=("$line")
    done < <(lt_docker_assert_args)
    docker run --rm "${assert_args[@]}" "$LT_IMAGE_NAME" bash /app/linuxtest-assert.sh
    rc=$?
    if [ "$rc" -ne 0 ]; then
        lt_fail_summary "$mode" "${fail_prefix}image assertion failed" "$results_path"
        return 1
    fi

    LT_PREPARE_RESULTS_PATH="$results_path"
    return 0
}

lt_is_result_file() {
    local name
    name="$(printf '%s' "$(basename "$1")" | tr '[:upper:]' '[:lower:]')"
    case "$name" in
        *.results.xml) return 0 ;;
    esac
    return 1
}

# Prints result files directly in the results directory, one per line.
lt_result_files() {
    local results_path="$1" file
    if [ ! -d "$results_path" ]; then
        return 0
    fi
    while IFS= read -r file; do
        [ -z "$file" ] && continue
        if lt_is_result_file "$file"; then
            printf '%s\n' "$file"
        fi
    done < <(find "$results_path" -maxdepth 1 -type f -print)
}

lt_file_identifies() {
    local file_name lowered needle
    file_name="$(basename "$1")"
    needle="$2"
    lowered="$(printf '%s' "$file_name" | tr '[:upper:]' '[:lower:]')"
    needle="$(printf '%s' "$needle" | tr '[:upper:]' '[:lower:]')"
    case "$lowered" in
        *"$needle"*) return 0 ;;
    esac
    return 1
}

lt_file_identifies_tfm() {
    local file="$1" tfm="$2" major minor token
    if lt_file_identifies "$file" "$tfm"; then
        return 0
    fi
    if [[ "$(lt_lower "$tfm")" =~ ^net([0-9]+)\.([0-9]+)$ ]]; then
        major=$((10#${BASH_REMATCH[1]}))
        minor=$((10#${BASH_REMATCH[2]}))
        token="NETCoreApp${major}${minor}"
        if lt_file_identifies "$file" "$token"; then
            return 0
        fi
    fi
    return 1
}

lt_result_file_shows_executed_tests() {
    grep -E -i -q 'result[[:space:]]*=[[:space:]]*["'\''](Pass|Fail)["'\'']' "$1"
}

# After a TFM command exits 0, require result files that identify each of the five unit projects for that TFM and show
# executed tests. Arguments: results-path, tfm. Sets LT_EVIDENCE_REASON and LT_EVIDENCE_FILES. Returns 0 on success.
LT_EVIDENCE_REASON=""
LT_EVIDENCE_FILES=0
lt_tfm_result_evidence() {
    local results_path="$1" tfm="$2" file project matched executed total=0
    local -a files=() tfm_files=()
    LT_EVIDENCE_REASON=""
    LT_EVIDENCE_FILES=0

    while IFS= read -r file; do
        [ -z "$file" ] && continue
        files+=("$file")
        total=$((total + 1))
        if lt_file_identifies_tfm "$file" "$tfm"; then
            tfm_files+=("$file")
        fi
    done < <(lt_result_files "$results_path")

    if [ "$total" -eq 0 ]; then
        LT_EVIDENCE_REASON="no test result files were produced"
        return 1
    fi
    if [ "${#tfm_files[@]}" -eq 0 ]; then
        LT_EVIDENCE_REASON="result files did not show executed tests"
        return 1
    fi

    for project in "${LT_UNIT_PROJECTS[@]}"; do
        matched=0
        executed=0
        for file in "${tfm_files[@]}"; do
            if lt_file_identifies "$file" "$project" && lt_file_identifies_tfm "$file" "$tfm"; then
                matched=1
                if lt_result_file_shows_executed_tests "$file"; then
                    executed=1
                    break
                fi
            fi
        done
        if [ "$matched" -eq 0 ] || [ "$executed" -eq 0 ]; then
            LT_EVIDENCE_REASON="result files did not show executed tests"
            return 1
        fi
    done

    LT_EVIDENCE_FILES="${#tfm_files[@]}"
    return 0
}

# Filtered unconstrained evidence after exit 0. Does not require the five-project unfiltered set.
lt_filtered_unconstrained_evidence() {
    local results_path="$1" tfm="$2" file total=0 tfm_count=0
    local -a files=() tfm_files=() inspect=()
    LT_EVIDENCE_REASON=""
    LT_EVIDENCE_FILES=0

    while IFS= read -r file; do
        [ -z "$file" ] && continue
        files+=("$file")
        total=$((total + 1))
        if lt_file_identifies_tfm "$file" "$tfm"; then
            tfm_files+=("$file")
            tfm_count=$((tfm_count + 1))
        fi
    done < <(lt_result_files "$results_path")

    if [ "$total" -eq 0 ]; then
        LT_EVIDENCE_REASON="no test result files were produced"
        return 1
    fi
    if [ "$tfm_count" -gt 0 ]; then
        inspect=("${tfm_files[@]}")
    else
        inspect=("${files[@]}")
    fi
    LT_EVIDENCE_FILES="${#inspect[@]}"
    return 0
}

# Removes prior Cobertura artifacts so the coverage evidence check refers to this run. Leaves unit XML, wall-clock/,
# and the results directory itself.
lt_remove_prior_coverage() {
    local results_path="$1" file directory nested found
    if [ ! -d "$results_path" ]; then
        return 0
    fi
    while IFS= read -r file; do
        [ -z "$file" ] && continue
        rm -f "$file"
    done < <(find "$results_path" -maxdepth 1 -type f -name "*${LT_COVERAGE_FILE_SUFFIX}")
    while IFS= read -r directory; do
        [ -z "$directory" ] && continue
        if [ "$(basename "$directory")" = "$LT_WALLCLOCK_DIRECTORY_NAME" ]; then
            continue
        fi
        found=0
        while IFS= read -r nested; do
            [ -z "$nested" ] && continue
            found=1
            break
        done < <(find "$directory" -type f -name "*${LT_COVERAGE_FILE_SUFFIX}")
        if [ "$found" -eq 1 ]; then
            rm -rf "$directory"
        fi
    done < <(find "$results_path" -mindepth 1 -maxdepth 1 -type d)
}

# Prints Cobertura files under the results tree, excluding anything under wall-clock/. Argument: results-path.
lt_coverage_files() {
    local results_path="$1" file
    if [ ! -d "$results_path" ]; then
        return 0
    fi
    while IFS= read -r file; do
        [ -z "$file" ] && continue
        case "$file" in
            "${results_path}/${LT_WALLCLOCK_DIRECTORY_NAME}" | "${results_path}/${LT_WALLCLOCK_DIRECTORY_NAME}/"*) continue ;;
        esac
        printf '%s\n' "$file"
    done < <(find "$results_path" -type f -name "*${LT_COVERAGE_FILE_SUFFIX}")
}

# Returns 0 when a filtered unconstrained run executed at least one test. Arguments: results-path, tfm.
lt_filtered_unconstrained_executed_tests() {
    local results_path="$1" tfm="$2" file
    local -a files=() tfm_files=() inspect=()
    while IFS= read -r file; do
        [ -z "$file" ] && continue
        files+=("$file")
        if lt_file_identifies_tfm "$file" "$tfm"; then
            tfm_files+=("$file")
        fi
    done < <(lt_result_files "$results_path")
    if [ "${#tfm_files[@]}" -gt 0 ]; then
        inspect=("${tfm_files[@]}")
    else
        inspect=("${files[@]}")
    fi
    for file in "${inspect[@]}"; do
        if lt_result_file_shows_executed_tests "$file"; then
            return 0
        fi
    done
    return 1
}

# Applies host-friendly ownership of the bind-mounted results tree to the invoking uid:gid. Returns 0 on success.
lt_apply_results_ownership() {
    local results_path="$1" uid gid rc
    uid="$(id -u)"
    gid="$(id -g)"
    docker run --rm --mount "type=bind,source=${results_path},target=${LT_CONTAINER_RESULTS_PATH}" \
        -e "LINUXTEST_HOST_UID=${uid}" -e "LINUXTEST_HOST_GID=${gid}" \
        "$LT_IMAGE_NAME" bash "$LT_CONTAINER_CHOWN_HELPER_PATH"
    rc=$?
    if [ "$rc" -ne 0 ]; then
        return 1
    fi
    return 0
}

# Applies results ownership after an unconstrained segment outcome is known. A passing segment becomes ERROR when
# ownership fails; a failed or errored segment keeps its status and prints a warning.
lt_apply_ownership_to_segment() {
    local results_path="$1"
    if lt_apply_results_ownership "$results_path"; then
        return 0
    fi
    if [ "$LT_SEG_STATUS" = "PASS" ]; then
        LT_SEG_STATUS="ERROR"
        LT_SEG_REASON="could not set results ownership"
        return 0
    fi
    lt_out "linuxtest: warning: could not set results ownership"
}

# Applies results ownership after a constrained segment outcome is known.
lt_apply_ownership_to_constrained() {
    local results_path="$1"
    if lt_apply_results_ownership "$results_path"; then
        return 0
    fi
    if [ "$LT_WC_STATUS" = "PASS" ]; then
        LT_WC_STATUS="ERROR"
        LT_WC_REASON="could not set results ownership"
        return 0
    fi
    lt_out "linuxtest: warning: could not set results ownership"
}

# Segment outcome: LT_SEG_STATUS is PASS, FAIL, or ERROR; LT_SEG_REASON explains FAIL and ERROR; LT_SEG_FILES is the
# number of result files counted for PASS; LT_SEG_EXIT is the docker run exit code.
LT_SEG_STATUS=""
LT_SEG_REASON=""
LT_SEG_FILES=0
LT_SEG_EXIT=0

lt_unconstrained_tfm() {
    local results_path="$1" tfm="$2" source_root="$3" rc readme_path
    local -a run_args=()
    LT_SEG_STATUS="PASS"
    LT_SEG_REASON=""
    LT_SEG_FILES=0
    LT_SEG_EXIT=0

    if [ "$LT_TEST_FILTER_SPECIFIED" -eq 1 ]; then
        if [ "$LT_COVERAGE" -eq 1 ]; then
            lt_out "linuxtest: running unit tests in the container (Release, ${tfm}, filter: ${LT_TEST_FILTER}, coverage: Cobertura) ..."
        else
            lt_out "linuxtest: running unit tests in the container (Release, ${tfm}, filter: ${LT_TEST_FILTER}) ..."
        fi
    elif [ "$LT_COVERAGE" -eq 1 ]; then
        lt_out "linuxtest: running unit tests in the container (Release, ${tfm}, coverage: Cobertura) ..."
    else
        lt_out "linuxtest: running unit tests in the container (Release, ${tfm}) ..."
    fi
    readme_path="$(dirname "$source_root")/README.md"
    # TZ=America/Chicago so SystemClock Local DST Advance Facts see US Central spring/fall transitions (C7 / VZ-148).
    run_args=(run --rm
        --mount "type=volume,source=${LT_NUGET_VOLUME_NAME},target=${LT_NUGET_PACKAGES_PATH}"
        -e "NUGET_PACKAGES=${LT_NUGET_PACKAGES_PATH}"
        -e "TZ=America/Chicago"
        --mount "type=bind,source=${results_path},target=${LT_CONTAINER_RESULTS_PATH}"
        --mount "type=bind,source=${readme_path},target=/README.md,readonly"
        "$LT_IMAGE_NAME"
        bash -c 'ln -sfn /app /Source && exec "$@"' --
        dotnet test "$LT_SOLUTION_FILE_NAME" -c Release --no-build -f "$tfm"
        --logger "xunit;LogFileName={assembly}.{framework}.results.xml"
        --results-directory "$LT_CONTAINER_RESULTS_PATH")
    # -f and --framework are aliases. Supplying both is rejected by this SDK
    # ("Option '-f' expects a single argument but 2 were provided."). Keep -f so
    # framework selection cannot be omitted; the selected TFM is already passed via -f.
    if [ "$LT_TEST_FILTER_SPECIFIED" -eq 1 ]; then
        run_args+=(--filter "$LT_TEST_FILTER")
    fi
    if [ "$LT_COVERAGE" -eq 1 ]; then
        run_args+=(--collect "$LT_COVERAGE_COLLECT_ARGUMENT")
    fi
    docker "${run_args[@]}"
    rc=$?
    LT_SEG_EXIT="$rc"
    if [ "$rc" -ge 125 ] && [ "$rc" -le 127 ]; then
        LT_SEG_STATUS="ERROR"
        LT_SEG_REASON="container could not run the test command (docker run exit code ${rc})"
        lt_apply_ownership_to_segment "$results_path"
        return 0
    fi
    if [ "$rc" -ne 0 ]; then
        LT_SEG_STATUS="FAIL"
        LT_SEG_REASON="tests failed (container exit code ${rc})"
        lt_apply_ownership_to_segment "$results_path"
        return 0
    fi
    if [ "$LT_TEST_FILTER_SPECIFIED" -eq 1 ]; then
        if ! lt_filtered_unconstrained_evidence "$results_path" "$tfm"; then
            LT_SEG_STATUS="ERROR"
            LT_SEG_REASON="$LT_EVIDENCE_REASON"
            lt_apply_ownership_to_segment "$results_path"
            return 0
        fi
    elif ! lt_tfm_result_evidence "$results_path" "$tfm"; then
        LT_SEG_STATUS="ERROR"
        LT_SEG_REASON="$LT_EVIDENCE_REASON"
        lt_apply_ownership_to_segment "$results_path"
        return 0
    fi
    LT_SEG_FILES="$LT_EVIDENCE_FILES"
    if [ "$LT_COVERAGE" -eq 1 ]; then
        local require_coverage=1 coverage_count=0 coverage_file
        if [ "$LT_TEST_FILTER_SPECIFIED" -eq 1 ] && ! lt_filtered_unconstrained_executed_tests "$results_path" "$tfm"; then
            require_coverage=0
        fi
        if [ "$require_coverage" -eq 1 ]; then
            while IFS= read -r coverage_file; do
                [ -z "$coverage_file" ] && continue
                coverage_count=$((coverage_count + 1))
            done < <(lt_coverage_files "$results_path")
            if [ "$coverage_count" -eq 0 ]; then
                LT_SEG_STATUS="ERROR"
                LT_SEG_REASON="no coverage files were produced"
                lt_apply_ownership_to_segment "$results_path"
                return 0
            fi
        fi
    fi
    lt_apply_ownership_to_segment "$results_path"
}

lt_join_names() {
    local separator="$1"
    shift
    local result="" first=1 name
    for name in "$@"; do
        [ -z "$name" ] && continue
        if [ "$first" -eq 1 ]; then
            result="$name"
            first=0
        else
            result="${result}${separator}${name}"
        fi
    done
    printf '%s' "$result"
}

LT_UC_FAILED_COUNT=0
LT_UC_ERRORED_COUNT=0
LT_UC_PASSED_COUNT=0
LT_UC_OUTCOME_COUNT=0
LT_UC_FAILED_NAMES=""
LT_UC_RESULT_COUNT=0
LT_UC_FAILED_TFMS=()
LT_UC_ERRORED_TFMS=()

# Runs every selected unconstrained Linux TFM and continues after a TFM failure. Does not print the final summary.
lt_run_unconstrained_segments() {
    local results_path="$1" source_root="$2" tfm file
    local -a execution_tfms=()
    LT_UC_FAILED_COUNT=0
    LT_UC_ERRORED_COUNT=0
    LT_UC_PASSED_COUNT=0
    LT_UC_OUTCOME_COUNT=0
    LT_UC_FAILED_NAMES=""
    LT_UC_RESULT_COUNT=0
    LT_UC_FAILED_TFMS=()
    LT_UC_ERRORED_TFMS=()

    if [ -n "$LT_TFM_NORMALIZED" ]; then
        execution_tfms+=("$LT_TFM_NORMALIZED")
    else
        while IFS= read -r tfm; do
            [ -z "$tfm" ] && continue
            execution_tfms+=("$tfm")
        done < <(printf '%s\n' "$LT_DV_TEST_TFMS" | sed 's/^net//' | lt_versions_asc | sed 's/^/net/')
    fi

    if [ "$LT_COVERAGE" -eq 1 ]; then
        lt_remove_prior_coverage "$results_path"
    fi

    for tfm in "${execution_tfms[@]}"; do
        lt_unconstrained_tfm "$results_path" "$tfm" "$source_root"
        LT_UC_OUTCOME_COUNT=$((LT_UC_OUTCOME_COUNT + 1))
        if [ "$LT_SEG_STATUS" = "PASS" ]; then
            lt_out "linuxtest: ${tfm} - PASS (${LT_SEG_FILES} result file(s))"
            LT_UC_PASSED_COUNT=$((LT_UC_PASSED_COUNT + 1))
        else
            lt_out "linuxtest: ${tfm} - ${LT_SEG_STATUS} (${LT_SEG_REASON})"
            if [ "$LT_SEG_STATUS" = "FAIL" ]; then
                LT_UC_FAILED_COUNT=$((LT_UC_FAILED_COUNT + 1))
                LT_UC_FAILED_TFMS+=("$tfm")
                LT_UC_FAILED_NAMES="$LT_SEG_REASON"
            else
                LT_UC_ERRORED_COUNT=$((LT_UC_ERRORED_COUNT + 1))
                LT_UC_ERRORED_TFMS+=("$tfm")
            fi
        fi
    done

    while IFS= read -r file; do
        [ -z "$file" ] && continue
        LT_UC_RESULT_COUNT=$((LT_UC_RESULT_COUNT + 1))
    done < <(lt_result_files "$results_path")
}

# Unconstrained runner shared by unit and all. Attempts every selected Linux TFM and continues after a TFM failure.
lt_run_unconstrained() {
    local mode="$1" source_root="$2" results_dir="$3" results_path
    local failed_count=0 errored_count=0 passed_count=0 outcome_count=0
    local failed_names="" result_count=0 reason
    local -a failed_tfms=() errored_tfms=()

    if ! lt_prepare "$mode" "$source_root" "$results_dir"; then
        return 2
    fi
    results_path="$LT_PREPARE_RESULTS_PATH"

    lt_out "linuxtest: net481 skipped (Windows-only)."
    lt_run_unconstrained_segments "$results_path" "$source_root"
    failed_count="$LT_UC_FAILED_COUNT"
    errored_count="$LT_UC_ERRORED_COUNT"
    passed_count="$LT_UC_PASSED_COUNT"
    outcome_count="$LT_UC_OUTCOME_COUNT"
    failed_names="$LT_UC_FAILED_NAMES"
    result_count="$LT_UC_RESULT_COUNT"
    failed_tfms=("${LT_UC_FAILED_TFMS[@]}")
    errored_tfms=("${LT_UC_ERRORED_TFMS[@]}")

    if [ "$failed_count" -eq 0 ] && [ "$errored_count" -eq 0 ]; then
        lt_out "linuxtest: PASS (${mode}) - results: ${results_path} (${result_count} result file(s))"
        return 0
    fi

    if [ "$errored_count" -gt 0 ]; then
        reason="$(lt_join_names ', ' "${errored_tfms[@]}")"
        if [ "$failed_count" -gt 0 ]; then
            reason="${reason}; tests failed: $(lt_join_names ', ' "${failed_tfms[@]}")"
        fi
        lt_fail_summary "$mode" "$reason" "$results_path"
        return 2
    fi

    if [ "$mode" = "unit" ] && [ "$failed_count" -eq 1 ]; then
        lt_fail_summary "$mode" "$failed_names" "$results_path"
        return 1
    fi
    if [ "$mode" = "all" ] && [ "$failed_count" -eq 1 ] && [ "$passed_count" -eq 0 ] && [ "$failed_count" -eq "$outcome_count" ]; then
        lt_fail_summary "$mode" "$failed_names" "$results_path"
        return 1
    fi
    lt_fail_summary "$mode" "tests failed: $(lt_join_names ', ' "${failed_tfms[@]}")" "$results_path"
    return 1
}

lt_wallclock_result_files() {
    local results_path="$1" wallclock_path file
    wallclock_path="${results_path}/${LT_WALLCLOCK_DIRECTORY_NAME}"
    if [ ! -d "$wallclock_path" ]; then
        return 0
    fi
    while IFS= read -r file; do
        [ -z "$file" ] && continue
        if lt_is_result_file "$file"; then
            printf '%s\n' "$file"
        fi
    done < <(find "$wallclock_path" -maxdepth 1 -type f -print)
}

lt_count_wallclock_result_files() {
    local results_path="$1" file count=0
    while IFS= read -r file; do
        [ -z "$file" ] && continue
        count=$((count + 1))
    done < <(lt_wallclock_result_files "$results_path")
    printf '%s' "$count"
}

lt_constrained_project_evidence() {
    local results_path="$1" project="$2" tfm="$3" expected_name expected_path
    expected_name="${project}.${tfm}.results.xml"
    expected_path="${results_path}/${LT_WALLCLOCK_DIRECTORY_NAME}/${expected_name}"
    if [ ! -f "$expected_path" ]; then
        LT_EVIDENCE_REASON="no test result files were produced"
        return 1
    fi
    if ! lt_file_identifies "$expected_path" "$project" || ! lt_file_identifies_tfm "$expected_path" "$tfm"; then
        LT_EVIDENCE_REASON="result files did not show executed tests"
        return 1
    fi
    if ! lt_result_file_shows_executed_tests "$expected_path"; then
        LT_EVIDENCE_REASON="result files did not show executed tests"
        return 1
    fi
    return 0
}

lt_constrained_result_evidence() {
    local results_path="$1" tfm="$2" project
    LT_EVIDENCE_REASON=""
    LT_EVIDENCE_FILES=0
    for project in "${LT_CONSTRAINED_PROJECTS[@]}"; do
        if ! lt_constrained_project_evidence "$results_path" "$project" "$tfm"; then
            return 1
        fi
    done
    LT_EVIDENCE_FILES="$(lt_count_wallclock_result_files "$results_path")"
    return 0
}

lt_filtered_constrained_result_evidence() {
    local results_path="$1" tfm="$2" project expected_name expected_path
    LT_EVIDENCE_REASON=""
    LT_EVIDENCE_FILES=0
    for project in "${LT_CONSTRAINED_PROJECTS[@]}"; do
        expected_name="${project}.${tfm}.results.xml"
        expected_path="${results_path}/${LT_WALLCLOCK_DIRECTORY_NAME}/${expected_name}"
        if [ ! -f "$expected_path" ]; then
            LT_EVIDENCE_REASON="no test result files were produced"
            return 1
        fi
    done
    LT_EVIDENCE_FILES="$(lt_count_wallclock_result_files "$results_path")"
    return 0
}

lt_is_derived_test_tfm() {
    local tfm="$1" candidate
    while IFS= read -r candidate; do
        [ -z "$candidate" ] && continue
        if [ "$(lt_lower "$candidate")" = "$(lt_lower "$tfm")" ]; then
            return 0
        fi
    done <<< "$LT_DV_TEST_TFMS"
    return 1
}

LT_WC_STATUS=""
LT_WC_REASON=""
LT_WC_FILES=0
LT_WC_EXIT=0

lt_run_constrained_segment() {
    local results_path="$1" tfm="$2" rc wallclock_path
    local -a run_args=()
    LT_WC_STATUS="PASS"
    LT_WC_REASON=""
    LT_WC_FILES=0
    LT_WC_EXIT=0

    if ! lt_is_derived_test_tfm "$tfm"; then
        LT_WC_STATUS="ERROR"
        LT_WC_REASON="constrained target framework '${tfm}' is not a derived test target framework"
        return 0
    fi

    wallclock_path="${results_path}/${LT_WALLCLOCK_DIRECTORY_NAME}"
    if ! mkdir -p "$wallclock_path"; then
        lt_err "linuxtest: error: cannot create '${wallclock_path}'"
        LT_WC_STATUS="ERROR"
        LT_WC_REASON="constrained wall-clock runner failed"
        return 0
    fi

    if [ "$LT_TEST_FILTER_SPECIFIED" -eq 1 ]; then
        lt_out "linuxtest: running constrained wall-clock tests in the container (Release, ${tfm}, one CPU, serialized xUnit, filter: ${LT_TEST_FILTER}) ..."
    else
        lt_out "linuxtest: running constrained wall-clock tests in the container (Release, ${tfm}, one CPU, serialized xUnit) ..."
    fi
    # TZ=America/Chicago so SystemClock Local DST Advance Facts see US Central spring/fall transitions (C7 / VZ-148).
    run_args=(run --rm
        --cpus=1
        -e "DOTNET_PROCESSOR_COUNT=1"
        --mount "type=volume,source=${LT_NUGET_VOLUME_NAME},target=${LT_NUGET_PACKAGES_PATH}"
        -e "NUGET_PACKAGES=${LT_NUGET_PACKAGES_PATH}"
        -e "TZ=America/Chicago"
        --mount "type=bind,source=${results_path},target=${LT_CONTAINER_RESULTS_PATH}"
        -e "LINUXTEST_WALLCLOCK_TFM=${tfm}")
    if [ "$LT_TEST_FILTER_SPECIFIED" -eq 1 ]; then
        run_args+=(-e "LINUXTEST_TEST_FILTER=${LT_TEST_FILTER}")
    fi
    run_args+=("$LT_IMAGE_NAME" bash /app/linuxtest-wallclock.sh)
    docker "${run_args[@]}"
    rc=$?
    LT_WC_EXIT="$rc"
    if [ "$rc" -ge 125 ] && [ "$rc" -le 127 ]; then
        LT_WC_STATUS="ERROR"
        LT_WC_REASON="container could not run the test command (docker run exit code ${rc})"
        lt_apply_ownership_to_constrained "$results_path"
        return 0
    fi
    if [ "$rc" -eq 2 ]; then
        LT_WC_STATUS="ERROR"
        LT_WC_REASON="constrained wall-clock runner failed"
        lt_apply_ownership_to_constrained "$results_path"
        return 0
    fi
    if [ "$rc" -ne 0 ]; then
        LT_WC_STATUS="FAIL"
        LT_WC_REASON="tests failed (container exit code ${rc})"
        lt_apply_ownership_to_constrained "$results_path"
        return 0
    fi
    if [ "$LT_TEST_FILTER_SPECIFIED" -eq 1 ]; then
        if ! lt_filtered_constrained_result_evidence "$results_path" "$tfm"; then
            LT_WC_STATUS="ERROR"
            LT_WC_REASON="$LT_EVIDENCE_REASON"
            lt_apply_ownership_to_constrained "$results_path"
            return 0
        fi
    elif ! lt_constrained_result_evidence "$results_path" "$tfm"; then
        LT_WC_STATUS="ERROR"
        LT_WC_REASON="$LT_EVIDENCE_REASON"
        lt_apply_ownership_to_constrained "$results_path"
        return 0
    fi
    LT_WC_FILES="$LT_EVIDENCE_FILES"
    lt_apply_ownership_to_constrained "$results_path"
}

lt_print_constrained_outcome() {
    if [ "$LT_WC_STATUS" = "PASS" ]; then
        lt_out "linuxtest: wall-clock - PASS (${LT_WC_FILES} result file(s))"
        return 0
    fi
    lt_out "linuxtest: wall-clock - ${LT_WC_STATUS} (${LT_WC_REASON})"
}

lt_all_constrained_failure_reason() {
    local parts="" failed_names="" errored_names=""
    if [ "$LT_UC_ERRORED_COUNT" -gt 0 ] || [ "$LT_WC_STATUS" = "ERROR" ]; then
        if [ "$LT_UC_ERRORED_COUNT" -gt 0 ]; then
            errored_names="$(lt_join_names ', ' "${LT_UC_ERRORED_TFMS[@]}")"
            parts="$errored_names"
        fi
        if [ "$LT_WC_STATUS" = "ERROR" ]; then
            if [ -n "$parts" ]; then
                parts="${parts}; wall-clock ERROR (${LT_WC_REASON})"
            else
                parts="wall-clock ERROR (${LT_WC_REASON})"
            fi
        fi
        if [ "$LT_UC_FAILED_COUNT" -gt 0 ]; then
            failed_names="$(lt_join_names ', ' "${LT_UC_FAILED_TFMS[@]}")"
            parts="${parts}; tests failed: ${failed_names}"
        fi
        if [ "$LT_WC_STATUS" = "FAIL" ]; then
            parts="${parts}; wall-clock ${LT_WC_REASON}"
        fi
        printf '%s' "$parts"
        return 0
    fi
    if [ "$LT_UC_FAILED_COUNT" -gt 0 ] && [ "$LT_WC_STATUS" = "PASS" ]; then
        printf '%s' "tests failed: $(lt_join_names ', ' "${LT_UC_FAILED_TFMS[@]}")"
        return 0
    fi
    if [ "$LT_UC_FAILED_COUNT" -eq 0 ] && [ "$LT_WC_STATUS" = "FAIL" ]; then
        printf '%s' "wall-clock tests failed (container exit code ${LT_WC_EXIT})"
        return 0
    fi
    if [ "$LT_UC_FAILED_COUNT" -gt 0 ] && [ "$LT_WC_STATUS" = "FAIL" ]; then
        printf '%s' "tests failed: $(lt_join_names ', ' "${LT_UC_FAILED_TFMS[@]}"); wall-clock ${LT_WC_REASON}"
        return 0
    fi
    printf '%s' "tests failed"
}

lt_run_constrained_unit() {
    local source_root="$1" results_dir="$2" results_path result_count constrained_tfm
    if ! lt_prepare unit "$source_root" "$results_dir" "constrained wall-clock - "; then
        return 2
    fi
    results_path="$LT_PREPARE_RESULTS_PATH"
    lt_out "linuxtest: net481 skipped (Windows-only)."
    constrained_tfm="$LT_CONSTRAINED_DEFAULT_TFM"
    if [ "$LT_TFM_SPECIFIED" -eq 1 ]; then
        constrained_tfm="$LT_TFM_NORMALIZED"
    fi
    lt_run_constrained_segment "$results_path" "$constrained_tfm"
    lt_print_constrained_outcome
    result_count="$(lt_count_wallclock_result_files "$results_path")"
    if [ "$LT_WC_STATUS" = "PASS" ]; then
        lt_out "linuxtest: PASS (unit) - constrained wall-clock - results: ${results_path} (${result_count} result file(s))"
        return 0
    fi
    lt_fail_summary unit "constrained wall-clock - ${LT_WC_REASON}" "$results_path"
    if [ "$LT_WC_STATUS" = "ERROR" ]; then
        return 2
    fi
    return 1
}

lt_run_all_constrained() {
    local source_root="$1" results_dir="$2" results_path unit_count wallclock_count reason constrained_tfm
    if ! lt_prepare all "$source_root" "$results_dir"; then
        return 2
    fi
    results_path="$LT_PREPARE_RESULTS_PATH"
    lt_out "linuxtest: net481 skipped (Windows-only)."
    lt_run_unconstrained_segments "$results_path" "$source_root"
    unit_count="$LT_UC_RESULT_COUNT"
    lt_out "linuxtest: net481 skipped (Windows-only)."
    constrained_tfm="$LT_CONSTRAINED_DEFAULT_TFM"
    if [ "$LT_TFM_SPECIFIED" -eq 1 ]; then
        constrained_tfm="$LT_TFM_NORMALIZED"
    fi
    lt_run_constrained_segment "$results_path" "$constrained_tfm"
    lt_print_constrained_outcome
    wallclock_count="$(lt_count_wallclock_result_files "$results_path")"

    if [ "$LT_UC_ERRORED_COUNT" -eq 0 ] && [ "$LT_WC_STATUS" != "ERROR" ] &&
        [ "$LT_UC_FAILED_COUNT" -eq 0 ] && [ "$LT_WC_STATUS" != "FAIL" ]; then
        lt_out "linuxtest: PASS (all) - results: ${results_path} (unit: ${unit_count} result file(s); wall-clock: ${wallclock_count} result file(s) in ${results_path}/wall-clock)"
        return 0
    fi

    reason="$(lt_all_constrained_failure_reason)"
    lt_fail_summary all "$reason" "$results_path"
    if [ "$LT_UC_ERRORED_COUNT" -gt 0 ] || [ "$LT_WC_STATUS" = "ERROR" ]; then
        return 2
    fi
    return 1
}

lt_run_clean() {
    local containers images rc container_id count=0 image_absent=0

    lt_out "linuxtest clean"

    lt_check_docker
    if [ "$LT_STATUS" = "FAIL" ]; then
        lt_report_line "Docker" "$(lt_result_text)"
        lt_fail_summary clean "Docker preflight failed" ""
        return 2
    fi

    containers="$(docker ps -a -q --filter "ancestor=${LT_IMAGE_NAME}")"
    rc=$?
    if [ "$rc" -ne 0 ]; then
        lt_fail_summary clean "could not list containers (docker ps exit code ${rc})" ""
        return 2
    fi
    if [ -n "$(lt_trim "$containers")" ]; then
        lt_out "linuxtest: containers created from image '${LT_IMAGE_NAME}' exist and were not stopped or removed:"
        while IFS= read -r container_id; do
            container_id="$(lt_trim "$container_id")"
            [ -z "$container_id" ] && continue
            count=$((count + 1))
            lt_out "  ${container_id}   (remove with: docker rm -f ${container_id})"
        done <<< "$containers"
        lt_fail_summary clean "leftover container(s) use the image (${count})" ""
        return 2
    fi

    images="$(docker image ls -q "$LT_IMAGE_NAME")"
    rc=$?
    if [ "$rc" -ne 0 ]; then
        lt_fail_summary clean "could not query the image (docker image ls exit code ${rc})" ""
        return 2
    fi
    if [ -z "$(lt_trim "$images")" ]; then
        image_absent=1
    else
        docker rmi "$LT_IMAGE_NAME"
        rc=$?
        if [ "$rc" -ne 0 ]; then
            lt_fail_summary clean "could not remove the image (docker rmi exit code ${rc})" ""
            return 2
        fi
    fi

    if [ "$LT_REMOVE_NUGET_VOLUME" -ne 1 ]; then
        if [ "$image_absent" -eq 1 ]; then
            lt_out "linuxtest: PASS (clean) - image '${LT_IMAGE_NAME}' not found; nothing to remove"
        else
            lt_out "linuxtest: PASS (clean) - image '${LT_IMAGE_NAME}' removed"
        fi
        return 0
    fi

    local volume_absent=0 image_text volume_text
    if ! docker volume inspect "$LT_NUGET_VOLUME_NAME" > /dev/null 2>&1; then
        volume_absent=1
    else
        docker volume rm "$LT_NUGET_VOLUME_NAME"
        rc=$?
        if [ "$rc" -ne 0 ]; then
            lt_fail_summary clean "could not remove the NuGet volume (docker volume rm exit code ${rc})" ""
            return 2
        fi
    fi

    if [ "$image_absent" -eq 1 ]; then
        image_text="image '${LT_IMAGE_NAME}' not found; nothing to remove"
    else
        image_text="image '${LT_IMAGE_NAME}' removed"
    fi
    if [ "$volume_absent" -eq 1 ]; then
        volume_text="NuGet volume '${LT_NUGET_VOLUME_NAME}' not found; nothing to remove"
    else
        volume_text="NuGet volume '${LT_NUGET_VOLUME_NAME}' removed"
    fi
    lt_out "linuxtest: PASS (clean) - ${image_text}; ${volume_text}"
    return 0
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

    if [ "$LT_MODE" = "clean" ] && [ "$LT_CONSTRAINED_WALL_CLOCK" -eq 1 ]; then
        local spelling="$LT_CONSTRAINED_WALL_CLOCK_SPELLING"
        if [ -z "$spelling" ]; then
            spelling="--constrained-wall-clock"
        fi
        lt_err "linuxtest: error: option '${spelling}' cannot be used with 'clean'."
        lt_usage_lines >&2
        return 2
    fi

    if { [ "$LT_MODE" = "unit" ] || [ "$LT_MODE" = "all" ] || [ "$LT_MODE" = "clean" ]; } && [ -n "$LT_FIRST_RESERVED" ]; then
        lt_err "linuxtest: error: option '${LT_FIRST_RESERVED}' is not implemented yet and cannot be used with '${LT_MODE}'."
        lt_usage_lines >&2
        return 2
    fi

    if [ "$LT_MODE" = "clean" ] && [ -n "$LT_FIRST_CLEAN_FILTER_SPELLING" ]; then
        lt_err "linuxtest: error: option '${LT_FIRST_CLEAN_FILTER_SPELLING}' cannot be used with 'clean'."
        lt_usage_lines >&2
        return 2
    fi
    if { [ "$LT_MODE" = "unit" ] || [ "$LT_MODE" = "all" ]; } && [ "$LT_REMOVE_NUGET_VOLUME" -eq 1 ]; then
        local spelling="$LT_REMOVE_NUGET_VOLUME_SPELLING"
        if [ -z "$spelling" ]; then
            spelling="--remove-nuget-volume"
        fi
        lt_err "linuxtest: error: option '${spelling}' cannot be used with '${LT_MODE}'."
        lt_usage_lines >&2
        return 2
    fi

    if [ "$LT_MODE" = "clean" ] && [ "$LT_COVERAGE" -eq 1 ]; then
        local spelling="$LT_COVERAGE_SPELLING"
        if [ -z "$spelling" ]; then
            spelling="--coverage"
        fi
        lt_err "linuxtest: error: option '${spelling}' cannot be used with 'clean'."
        lt_usage_lines >&2
        return 2
    fi
    if [ "$LT_MODE" = "unit" ] && [ "$LT_CONSTRAINED_WALL_CLOCK" -eq 1 ] && [ "$LT_COVERAGE" -eq 1 ]; then
        local spelling="$LT_COVERAGE_SPELLING"
        if [ -z "$spelling" ]; then
            spelling="--coverage"
        fi
        lt_err "linuxtest: error: option '${spelling}' cannot be used with constrained wall-clock unit runs."
        lt_usage_lines >&2
        return 2
    fi

    case "$LT_MODE" in
        check)
            lt_run_check "$(lt_source_root)" "$LT_RESULTS_DIR"
            return $?
            ;;
        unit | all)
            if [ "$LT_CONSTRAINED_WALL_CLOCK" -eq 1 ]; then
                if [ "$LT_MODE" = "unit" ]; then
                    lt_run_constrained_unit "$(lt_source_root)" "$LT_RESULTS_DIR"
                    return $?
                fi
                lt_run_all_constrained "$(lt_source_root)" "$LT_RESULTS_DIR"
                return $?
            fi
            lt_run_unconstrained "$LT_MODE" "$(lt_source_root)" "$LT_RESULTS_DIR"
            return $?
            ;;
        clean)
            lt_run_clean
            return $?
            ;;
    esac
}

#endregion

trap lt_cleanup EXIT
lt_main "$@"
exit_code=$?
exit "$exit_code"
