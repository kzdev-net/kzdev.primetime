#!/usr/bin/env bash
# In-image constrained wall-clock runner for the Linux container test workflow.
#
# Run inside the primetime-linux-tests image by linuxtest.ps1 / linuxtest.sh
# (as 'bash /app/linuxtest-wallclock.sh').
#
#   LINUXTEST_WALLCLOCK_TFM  Optional. Constrained target framework folder name, for example net10.0.
#                            When unset or empty, net10.0 is used.
#
# Runs KZDev.PrimeTime.UnitTests, then KZDev.SystemClock.PrimeTime.UnitTests, from Release outputs under
# /artifacts/bin/<Project>/release_<tfm>, using the xUnit v3 in-process runner with serialized settings.
# XML results are written under /app/Tst/linux-tests-results/wall-clock/.
#
# Exit codes:
#   0  both projects passed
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

had_harness_failure=0
had_test_failure=0

if ! mkdir -p "$wallclock_dir"; then
    printf '%s\n' "linuxtest: constrained harness failure: cannot create ${wallclock_dir}"
    exit 2
fi

if ! cd /app; then
    printf '%s\n' "linuxtest: constrained harness failure: cannot change directory to /app"
    exit 2
fi

# Invokes the serialized xUnit v3 runner. Kept in one place so later phases can add -class or switch to
# the serialized dotnet test path without changing project order or result names.
lt_invoke_constrained_runner() {
    local executable="$1"
    shift
    "$executable" "$@" -parallel none -maxThreads 1 -parallelAlgorithm conservative -noColor -xml "$result_file"
}

lt_invoke_constrained_dotnet_exec() {
    local assembly="$1"
    dotnet exec "$assembly" -parallel none -maxThreads 1 -parallelAlgorithm conservative -noColor -xml "$result_file"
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

    result_file="${wallclock_dir}/${project}.${tfm}.results.xml"
    if [ -f "$result_file" ]; then
        rm -f "$result_file"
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
        lt_invoke_constrained_dotnet_exec "$assembly"
        rc=$?
    else
        lt_invoke_constrained_runner "$runner"
        rc=$?
        if { [ "$rc" -eq 126 ] || [ "$rc" -eq 127 ]; } && [ -f "$assembly" ]; then
            lt_invoke_constrained_dotnet_exec "$assembly"
            rc=$?
        fi
    fi

    printf '%s\n' "linuxtest: constrained ${project} (${tfm}) finished with exit code ${rc}"

    if [ "$rc" -eq 0 ]; then
        if [ ! -f "$result_file" ]; then
            printf '%s\n' "linuxtest: constrained harness failure: missing result file for ${project}"
            return 2
        fi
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
