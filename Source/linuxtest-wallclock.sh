#!/usr/bin/env bash
# In-image constrained wall-clock runner for the Linux container test workflow.
#
# Run inside the primetime-linux-tests image by linuxtest.ps1 / linuxtest.sh
# (as 'bash /app/linuxtest-wallclock.sh').
#
#   LINUXTEST_WALLCLOCK_TFM  Optional. Constrained target framework folder name, for example net10.0.
#                            When unset or empty, net10.0 is used.
#   LINUXTEST_TEST_FILTER    Optional. When unset or empty, every test in each constrained project runs.
#                            A class-name value maps to -class on the in-process runner. Any other
#                            non-empty value is a VSTest-style expression and uses serialized dotnet test.
#
# Runs KZDev.PrimeTime.UnitTests, then KZDev.SystemClock.PrimeTime.UnitTests, from Release outputs under
# /artifacts/bin/<Project>/release_<tfm>, using the xUnit v3 in-process runner with serialized settings.
# XML results are written under /app/Tst/linux-tests-results/wall-clock/.
#
# Exit codes:
#   0  both projects passed, or a filtered project matched nothing with the observed no-match outcome
#   1  any project had test failures and no project had a harness failure
#   2  any project had a harness failure
#
# Note: no 'set -e'. Control flow is explicit so a project failure does not skip the next project.

set -u

results_root="/app/Tst/linux-tests-results"
wallclock_dir="${results_root}/wall-clock"
tfm="${LINUXTEST_WALLCLOCK_TFM:-}"
if [ -z "$tfm" ]; then
    tfm="net10.0"
fi

filter_value=""
has_filter=0
filter_is_class=0
if [ -n "${LINUXTEST_TEST_FILTER+x}" ]; then
    filter_value="${LINUXTEST_TEST_FILTER}"
    filter_value="${filter_value#"${filter_value%%[![:space:]]*}"}"
    filter_value="${filter_value%"${filter_value##*[![:space:]]}"}"
    if [ -n "$filter_value" ]; then
        has_filter=1
    fi
fi

had_harness_failure=0
had_test_failure=0
result_file=""

if ! mkdir -p "$wallclock_dir"; then
    printf '%s\n' "linuxtest: constrained harness failure: cannot create ${wallclock_dir}"
    exit 2
fi

if ! cd /app; then
    printf '%s\n' "linuxtest: constrained harness failure: cannot change directory to /app"
    exit 2
fi

lt_is_class_name_filter() {
    local value="$1"
    case "$value" in
        *[[:space:]]*) return 1 ;;
        *'='*|*'~'*|*'!'*|*'&'*|*'|'*|*'('*|*')'*) return 1 ;;
    esac
    [[ "$value" =~ ^[A-Za-z_][A-Za-z0-9_]*([.+][A-Za-z_][A-Za-z0-9_]*)*$ ]]
}

if [ "$has_filter" -eq 1 ]; then
    if lt_is_class_name_filter "$filter_value"; then
        filter_is_class=1
    fi
fi

lt_output_indicates_no_match() {
    local text="$1"
    printf '%s' "$text" | grep -E -i -q \
        'no test matches|no matching test|no tests matched|did not match any|matches the given testcase filter|No test matches the command|Zero tests ran|No test is available'
}

lt_file_shows_executed_tests() {
    local path="$1"
    if [ ! -f "$path" ]; then
        return 1
    fi
    grep -E -i -q 'result[[:space:]]*=[[:space:]]*["'\''](Pass|Fail)["'\'']' "$path"
}

# Invokes the serialized xUnit v3 runner. Kept in one place so later phases can add -class or switch to
# the serialized dotnet test path without changing project order or result names.
lt_invoke_constrained_runner() {
    local executable="$1"
    shift
    if [ "$has_filter" -eq 1 ] && [ "$filter_is_class" -eq 1 ]; then
        "$executable" -class "$filter_value" "$@" -parallel none -maxThreads 1 -parallelAlgorithm conservative \
            -noColor -xml "$result_file"
    else
        "$executable" "$@" -parallel none -maxThreads 1 -parallelAlgorithm conservative -noColor -xml "$result_file"
    fi
}

lt_invoke_constrained_dotnet_exec() {
    local assembly="$1"
    if [ "$has_filter" -eq 1 ] && [ "$filter_is_class" -eq 1 ]; then
        dotnet exec "$assembly" -class "$filter_value" -parallel none -maxThreads 1 -parallelAlgorithm conservative \
            -noColor -xml "$result_file"
    else
        dotnet exec "$assembly" -parallel none -maxThreads 1 -parallelAlgorithm conservative -noColor -xml "$result_file"
    fi
}

lt_run_constrained_vstest() {
    local project="$1"
    local csproj="/app/Tst/${project}/${project}.csproj"
    local rc=0
    local output=""

    if [ ! -f "$csproj" ]; then
        printf '%s\n' "linuxtest: constrained harness failure: missing project file ${csproj}"
        return 2
    fi

    output="$(dotnet test "$csproj" -c Release --no-build -f "$tfm" --filter "$filter_value" \
        --logger "xunit;LogFileName=${project}.${tfm}.results.xml" \
        --results-directory "$wallclock_dir" \
        -- xUnit.MaxParallelThreads=1 xUnit.ParallelizeAssembly=false xUnit.ParallelizeTestCollections=false 2>&1)"
    rc=$?
    printf '%s\n' "$output"
    printf '%s\n' "linuxtest: constrained ${project} (${tfm}) finished with exit code ${rc}"

    if [ "$rc" -eq 0 ]; then
        if [ ! -f "$result_file" ]; then
            if [ "$has_filter" -eq 1 ]; then
                return 0
            fi
            printf '%s\n' "linuxtest: constrained harness failure: missing result file for ${project}"
            return 2
        fi
        return 0
    fi
    if [ "$has_filter" -eq 1 ] && lt_output_indicates_no_match "$output"; then
        return 0
    fi
    return 1
}

# Resolves and runs one constrained project. Returns 0 on pass, 1 on test failure, 2 on harness failure.
lt_run_constrained_project() {
    local project="$1"
    local output_dir="/artifacts/bin/${project}/release_${tfm}"
    local apphost="${output_dir}/${project}"
    local apphost_exe="${output_dir}/${project}.exe"
    local assembly="${output_dir}/${project}.dll"
    local runner=""
    local use_dotnet_exec=0
    local rc=0
    local output=""

    result_file="${wallclock_dir}/${project}.${tfm}.results.xml"
    if [ -f "$result_file" ]; then
        rm -f "$result_file"
    fi

    if [ "$has_filter" -eq 1 ] && [ "$filter_is_class" -eq 0 ]; then
        lt_run_constrained_vstest "$project"
        return $?
    fi

    if [ ! -d "$output_dir" ]; then
        printf '%s\n' "linuxtest: constrained harness failure: missing output directory ${output_dir}"
        return 2
    fi

    if [ -f "$apphost" ]; then
        runner="$apphost"
        if [ ! -x "$runner" ]; then
            if [ -f "$assembly" ]; then
                use_dotnet_exec=1
            else
                printf '%s\n' "linuxtest: constrained harness failure: missing runner for ${project}"
                return 2
            fi
        fi
    elif [ -f "$apphost_exe" ]; then
        runner="$apphost_exe"
        if [ ! -x "$runner" ]; then
            if [ -f "$assembly" ]; then
                use_dotnet_exec=1
            else
                printf '%s\n' "linuxtest: constrained harness failure: missing runner for ${project}"
                return 2
            fi
        fi
    elif [ -f "$assembly" ]; then
        use_dotnet_exec=1
    else
        printf '%s\n' "linuxtest: constrained harness failure: missing runner for ${project}"
        return 2
    fi

    if [ "$use_dotnet_exec" -eq 1 ]; then
        if [ ! -f "$assembly" ]; then
            printf '%s\n' "linuxtest: constrained harness failure: missing runner for ${project}"
            return 2
        fi
        output="$(lt_invoke_constrained_dotnet_exec "$assembly" 2>&1)"
        rc=$?
        printf '%s\n' "$output"
    else
        output="$(lt_invoke_constrained_runner "$runner" 2>&1)"
        rc=$?
        printf '%s\n' "$output"
        if { [ "$rc" -eq 126 ] || [ "$rc" -eq 127 ]; } && [ -f "$assembly" ]; then
            output="$(lt_invoke_constrained_dotnet_exec "$assembly" 2>&1)"
            rc=$?
            printf '%s\n' "$output"
        fi
    fi

    printf '%s\n' "linuxtest: constrained ${project} (${tfm}) finished with exit code ${rc}"

    if [ "$rc" -eq 0 ]; then
        if [ ! -f "$result_file" ]; then
            if [ "$has_filter" -eq 1 ]; then
                return 0
            fi
            printf '%s\n' "linuxtest: constrained harness failure: missing result file for ${project}"
            return 2
        fi
        return 0
    fi
    if [ "$has_filter" -eq 1 ] && lt_output_indicates_no_match "$output"; then
        return 0
    fi
    if [ "$has_filter" -eq 1 ] && [ -f "$result_file" ] && ! lt_file_shows_executed_tests "$result_file"; then
        return 0
    fi
    return 1
}

for project in KZDev.PrimeTime.UnitTests KZDev.SystemClock.PrimeTime.UnitTests; do
    lt_run_constrained_project "$project"
    project_rc=$?
    if [ "$project_rc" -eq 2 ]; then
        had_harness_failure=1
    elif [ "$project_rc" -ne 0 ]; then
        had_test_failure=1
    fi
done

if [ "$had_harness_failure" -eq 1 ]; then
    exit 2
fi
if [ "$had_test_failure" -eq 1 ]; then
    exit 1
fi
exit 0
