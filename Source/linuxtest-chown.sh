#!/usr/bin/env bash
# In-image results ownership helper for the Linux container test workflow.
#
# Run inside the primetime-linux-tests image by linuxtest.ps1 / linuxtest.sh (as 'bash /app/linuxtest-chown.sh'),
# after an unconstrained or constrained test container returns, on Linux and WSL hosts. The test process stays
# root so /nuget remains writable; this helper then changes ownership of the bind-mounted results tree to the
# invoking user.
#
#   LINUXTEST_HOST_UID  Required. Invoking user's numeric uid. Must match ^[0-9]+$.
#   LINUXTEST_HOST_GID  Required. Invoking user's numeric gid. Must match ^[0-9]+$.
#
# Changes ownership of the mounted results directory and everything under it, including wall-clock/ and
# coverage folders, to that uid and gid, without following symbolic links out of the mount. Grants the owner
# read and write permission, and execute permission on directories, so the owner can read and delete the tree.
# Does not change /nuget, /artifacts, or any path outside the results mount.
#
# Exit code 0 = ownership applied, 1 = helper could not apply ownership.
#
# Note: no 'set -e'. Control flow and exit codes are explicit.

set -u

results_dir="/app/Tst/linux-tests-results"

lt_fail() {
    printf 'linuxtest-chown: error: %s\n' "$1" >&2
    exit 1
}

if [ -z "${LINUXTEST_HOST_UID:-}" ]; then
    lt_fail "LINUXTEST_HOST_UID was not supplied (the host script must pass the invoking uid)."
fi
if [ -z "${LINUXTEST_HOST_GID:-}" ]; then
    lt_fail "LINUXTEST_HOST_GID was not supplied (the host script must pass the invoking gid)."
fi
if ! [[ "$LINUXTEST_HOST_UID" =~ ^[0-9]+$ ]]; then
    lt_fail "LINUXTEST_HOST_UID must be a numeric uid."
fi
if ! [[ "$LINUXTEST_HOST_GID" =~ ^[0-9]+$ ]]; then
    lt_fail "LINUXTEST_HOST_GID must be a numeric gid."
fi

if [ ! -d "$results_dir" ]; then
    lt_fail "results mount ${results_dir} is missing."
fi

host_uid="$LINUXTEST_HOST_UID"
host_gid="$LINUXTEST_HOST_GID"

# -P never follows symbolic links while descending; -h changes the link itself rather than its target.
if ! chown -R -h -P "${host_uid}:${host_gid}" "$results_dir"; then
    lt_fail "could not change ownership of ${results_dir}."
fi

if ! find -P "$results_dir" -type d -exec chmod u+rwx {} +; then
    lt_fail "could not grant owner permissions on directories under ${results_dir}."
fi
if ! find -P "$results_dir" -type f -exec chmod u+rw {} +; then
    lt_fail "could not grant owner permissions on files under ${results_dir}."
fi

exit 0
