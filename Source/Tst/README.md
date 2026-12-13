# Tests folder

This document covers local orientation from `Source/` and **Linux Docker** runs.

Unless noted otherwise, run commands from the **`Source`** directory (the folder that contains `KZDev.PrimeTime.slnx`). The solution uses artifacts output. Host build outputs live under repository-root `artifacts/`, not under each project’s `bin` folder. Container build output lands at `/artifacts`.

Host `dotnet test` of the solution is a separate local workflow. The Linux container path below is the supported way to run the Linux-capable tests, including the constrained wall-clock case.

---

## Linux: Docker-based test run

The supported Linux container path is the pair of entry-point scripts in `Source/`: `linuxtest.ps1` on Windows, and `linuxtest.sh` on Linux or WSL. The scripts derive the container SDK line from the repository, run the setup guards, build the image `primetime-linux-tests`, run tests, and write results under the repository-root `TestResults/linux/` folder by default. This tooling is local only. CI does not run these scripts or the drift check, and `.github/workflows/ci.yml` is independent of this path.

Commands in this section run from the **`Source`** directory. Paths used by the scripts themselves resolve from the script location. A relative `-ResultsDir` / `--results-dir` is resolved against the caller's current directory, which is why the examples below start from `Source/`.

### What this path does

`unit` (the default mode) runs the unconstrained Linux unit surface inside a Linux container on every derived test target framework (`net10.0` and `net8.0` today). `all` runs that same unconstrained surface and does **not** run the constrained wall-clock tests unless the constrained option is requested. `check` verifies setup without building. `clean` removes the tagged image and, when asked, the NuGet cache volume.

The scripts derive the SDK major.minor line from the highest modern target framework declared anywhere under `Source/` (`Directory.Build.props`, `Directory.Build.targets`, and `*.csproj`, including `Dev` and `Tools`). Today that highest value is `net10.0`, so the SDK line is `10.0`. Runtime channels come from the unique modern test TFMs under `Source/Tst`, minus the SDK line. Today that extra channel is `8.0`. The Dockerfile requires `SDK_VERSION` and has no default. The scripts always pass both `SDK_VERSION` and `RUNTIME_CHANNELS`. A host .NET SDK is not required for this path, because the scripts read TFM files as text and the tests run inside the image. Private-feed credentials are not required.

### Prerequisites

- Docker Desktop on Windows, using **Linux containers**. The WSL 2 backend is the expected Windows setup.
- Docker Engine on Linux, or Docker reachable from WSL with Linux containers. Git Bash/MSYS is not a supported host for `linuxtest.sh` runs. Linux and WSL are the supported `.sh` hosts.
- Give Docker Desktop enough CPU and memory for a .NET SDK image build and a full unit run. Optional Docker `--memory` / `--cpus` limits are not part of this tooling. Constrained runs themselves pass `--cpus=1` inside the script; that is not a host minimum.
- `docker` on `PATH`, and the daemon running. The scripts do not start Docker.
- A checkout of this repository. Commands in this section run from the `Source` directory.
- Windows: Windows PowerShell 5.1 or PowerShell 7+. If `.\linuxtest.ps1` is blocked by ExecutionPolicy, run it for that invocation with `powershell -ExecutionPolicy Bypass -File .\linuxtest.ps1` or `pwsh -File .\linuxtest.ps1`. A permanent machine-wide policy change is not required.
- Linux/WSL: `./linuxtest.sh` or `bash ./linuxtest.sh`. The file is executable in the repository (`100755`) and stored with LF endings (`*.sh text eol=lf` in `.gitattributes`).
- A host .NET SDK is not required for this container path.
- You do not choose an SDK version for the supported path. The scripts derive it.
- Private-feed credentials are not required.

WSL must be able to reach Docker. If WSL reports that Docker integration is not active, enable Docker Desktop WSL integration for that distro, or run from a Linux host with Docker. Git Bash is not the workaround.

### Getting started (zero to a passing `unit` run)

1. Install and start Docker as described in Prerequisites. Confirm that Docker is using Linux containers.
2. Open a shell in `Source/`.
3. Run the recommended first command, `check`. It does not build the image and does not create `TestResults/linux/`.

   PowerShell:

   ```powershell
   .\linuxtest.ps1 check
   ```

   bash (Linux or WSL):

   ```bash
   ./linuxtest.sh check
   ```

   On a healthy tree, `check` reports highest TFM `net10.0`, SDK line `10.0`, `global.json` (`10.0.100`) consistent, Docker Linux mode OK, ignored TFMs including `netstandard2.0` and `net481`, then `linuxtest: PASS (check)` and exit code `0`.

4. Run the standard unconstrained suite:

   PowerShell:

   ```powershell
   .\linuxtest.ps1
   ```

   or:

   ```powershell
   .\linuxtest.ps1 unit
   ```

   bash (Linux or WSL):

   ```bash
   ./linuxtest.sh
   ```

   or:

   ```bash
   ./linuxtest.sh unit
   ```

5. A successful run builds the image with the derived SDK line, asserts the expected SDK and runtimes inside the image, prints `linuxtest: net481 skipped (Windows-only).`, runs the five unit projects on `net8.0` then `net10.0`, writes xUnit XML under `TestResults/linux/`, prints `linuxtest: PASS (unit) - results: ...`, and exits `0`.
6. Results appear in the repository-root `TestResults/linux/` folder. The script creates that folder, including missing parents. Do not create it by hand first.
7. For anything beyond the first passing `unit` run, see Modes, Constrained wall-clock option, Options, Results, ownership, and coverage, Exit codes and summary lines, and Teardown.
8. Print the in-script usage text with `-Help` / `-h` / `--help` on PowerShell, or `-h` / `--help` on bash. Help exits `0`.

The first-run path is unconstrained default `unit`. Constrained runs are documented after that path.

### Modes

Mode is positional, defaults to `unit`, and is case-insensitive. PowerShell and bash expose the same modes. Omitting the mode runs `unit`.

| Mode | What it does |
|---|---|
| `unit` | Runs the unconstrained Linux unit surface. With `-ConstrainedWallClock` / `--constrained-wall-clock`, runs only the constrained wall-clock tests. One build and one in-image assertion run per invocation. `docker build` always runs, with no `--pull` and no `--no-cache`. |
| `all` | Runs the same unconstrained Linux unit surface as `unit`. Default `all` does not run the constrained wall-clock tests. With the constrained option, it runs the unconstrained suite first, then the constrained tests, and reports every failure. |
| `check` | Verifies layout, derivation, `global.json` drift, Docker preflight, and the results directory. It never builds, never runs tests, and never creates the results directory. |
| `clean` | Removes the tagged image `primetime-linux-tests`. It needs only Docker preflight, so a drifted repository can still be cleaned. |

Unconstrained `unit` and unconstrained `all` run the five unit projects `KZDev.PrimeTime.UnitTests`, `KZDev.PrimeTime.Testing.UnitTests`, `KZDev.SystemClock.PrimeTime.UnitTests`, `KZDev.SystemClock.PrimeTime.Testing.UnitTests`, and `KZDev.PrimeTime.Tools.UnitTests` on `net10.0` and `net8.0`. They print `linuxtest: net481 skipped (Windows-only).` and start no emulator containers. Unconstrained `all` equals unconstrained `unit`. Skipping `net481` is success behavior for Linux when the skip is stated in the output. The container never attempts to execute `net481`. Windows `net481` validation remains the path in [Source/Reference/local-net481-testing.md](../Reference/local-net481-testing.md).

**`check`** prints aligned labels: Source root, Highest TFM, SDK line, Test TFMs, Runtime channels, Ignored TFMs, global.json SDK, Docker build args, Docker, Results directory. Warnings print before the summary and never change the exit code. Success is `linuxtest: PASS (check)`. Failure is `linuxtest: FAIL (check) - <n> problem(s)` with exit `2`. A missing but creatable results path reports `OK (will be created)`. `check` uses `-ResultsDir` / `--results-dir` for the results-directory preflight only. It accepts and ignores filter, coverage, volume, and constrained options. It warns when the resolved results directory is inside `Source/` and no path segment below `Source/` is a name `Source/.dockerignore` excludes.

**`unit`** without the constrained option runs layout, derivation, drift, Docker preflight, and results-directory preflight; creates the results directory if missing; builds with the derived `SDK_VERSION` and `RUNTIME_CHANNELS`; asserts the image; then runs the script-owned unconstrained command (Release, selected Linux TFMs). Unconstrained execution is one `docker run --rm` per selected TFM: `dotnet test KZDev.PrimeTime.slnx -c Release --no-build -f <tfm>` with the xunit logger and `--results-directory /app/Tst/linux-tests-results`. Selected TFMs run in numeric ascending order, today `net8.0` then `net10.0`. Scripted unconstrained and constrained test containers set `TZ=America/Chicago` (also baked into the image `ENV`) so SystemClock Local DST Advance Facts see US Central spring/fall transitions; without that, containers default to UTC and those Facts fail loudly. Scripted unconstrained containers bind-mount repo-root `README.md` at `/README.md` read-only and create `/Source` as a symlink to `/app` so `KZDev.PrimeTime.Tools.UnitTests` can locate a directory that contains both `Source` and `README.md`. Solution-level unconstrained `dotnet test` also executes `KZDev.PrimeTime.Testing.Examples` and `KZDev.SystemClock.PrimeTime.Testing.Examples`. Extra example result files count toward the total and are not a failure.

The unfiltered coverage-off start line is:

```text
linuxtest: running unit tests in the container (Release, <tfm>) ...
```

A filtered start line is:

```text
linuxtest: running unit tests in the container (Release, <tfm>, filter: <expr>) ...
```

Coverage-on unfiltered:

```text
linuxtest: running unit tests in the container (Release, <tfm>, coverage: Cobertura) ...
```

Coverage-on filtered:

```text
linuxtest: running unit tests in the container (Release, <tfm>, filter: <expr>, coverage: Cobertura) ...
```

Unconstrained success is `linuxtest: PASS (unit) - results: <abs path> (<n> result file(s))`. Failure is `linuxtest: FAIL (unit) - <reason>`, with ` - results: <abs path>` appended once the results directory was reached. The same shapes apply to unconstrained `all`, with `(all)` in place of `(unit)`, unless aggregation produced mixed TFM failures; then the FAIL reason names the failing TFMs and still uses `FAIL (all)`. Per-TFM lines are `linuxtest: <tfm> - PASS (<n> result file(s))`, `FAIL (<reason>)`, or `ERROR (<reason>)`.

**`all`** without the constrained option uses the same unconstrained runner as `unit` and does not create or require `wall-clock/` results. It reports every failure and continues after a TFM failure. Aggregate exit is `2` if any attempted TFM is `ERROR`, else `1` if any is `FAIL`, else `0`.

**`clean`** lists containers whose ancestor is `primetime-linux-tests`. If any exist, running or stopped, it prints their IDs and `docker rm -f` commands, removes nothing, and exits `2` with reason `leftover container(s) use the image (<n>)`. It never stops or removes containers itself, and it never deletes host results. An absent image is success. Otherwise it runs `docker rmi primetime-linux-tests`.

Without the volume flag, success is one of:

```text
linuxtest: PASS (clean) - image 'primetime-linux-tests' removed
linuxtest: PASS (clean) - image 'primetime-linux-tests' not found; nothing to remove
```

### Constrained wall-clock option

The constrained option is `-ConstrainedWallClock` on PowerShell and `--constrained-wall-clock` on bash. Constrained runs use one CPU (`--cpus=1`), `DOTNET_PROCESSOR_COUNT=1`, and serialized xUnit. CLR thread-pool worker threads are not capped. Constrained runs stay coverage-off. The container constrained option does not copy the host script’s default project, TFM, or Debug configuration.

`unit` with the constrained option runs **only** the constrained wall-clock tests. It does not run the unconstrained five-project suite.

`all` with the constrained option runs the unconstrained suite, then the constrained wall-clock tests, and reports every failure.

Default constrained surface: entire `KZDev.PrimeTime.UnitTests`, then entire `KZDev.SystemClock.PrimeTime.UnitTests`, Release, **`net10.0` only**, unless `-Tfm` / `--tfm` is set. If `-Tfm` is set, that derived test TFM is used instead, including `net8.0`. Constrained execution is one `docker run --rm` with `--cpus=1`, the named-volume mount, the results bind mount, and `bash /app/linuxtest-wallclock.sh`. Constrained containers do not apply the repository-root `README.md` mount or `/Source` symlink, and do not collect coverage.

Constrained `unit` prints the `net481` skip line once before the constrained start line. `all` with the option prints the skip line for the unconstrained surface, then prints it again before the constrained start line.

Unfiltered constrained start line:

```text
linuxtest: running constrained wall-clock tests in the container (Release, <tfm>, one CPU, serialized xUnit) ...
```

A filtered constrained start line adds `, filter: <expr>` before `) ...`.

Constrained `unit` success:

```text
linuxtest: PASS (unit) - constrained wall-clock - results: <abs path> (<n> result file(s))
```

Constrained `unit` failure:

```text
linuxtest: FAIL (unit) - constrained wall-clock - <reason>
```

plus the results path when it was reached. Constrained `unit` prepare failures prefix the reason with `constrained wall-clock - `. Per-segment lines are `linuxtest: wall-clock - PASS (<n> result file(s))`, `FAIL (<reason>)`, or `ERROR (<reason>)`.

Constrained `all` success:

```text
linuxtest: PASS (all) - results: <abs path> (unit: <n> result file(s); wall-clock: <m> result file(s) in <abs path>/wall-clock)
```

Failure of `all` plus the option names unconstrained and/or wall-clock failures. Aggregate exit is `2` if any attempted unconstrained TFM is ERROR or the constrained segment is ERROR, else `1` if any is FAIL, else `0`.

PowerShell, from `Source/`:

```powershell
.\linuxtest.ps1 unit -ConstrainedWallClock
```

```powershell
.\linuxtest.ps1 all -ConstrainedWallClock
```

bash:

```bash
./linuxtest.sh unit --constrained-wall-clock
```

```bash
./linuxtest.sh all --constrained-wall-clock
```

`-ConstrainedWallClock` / `--constrained-wall-clock` on `clean` is a usage error and exits `2`. `check` accepts and ignores the option.

### Options

PowerShell and bash expose the same options, with platform spellings. Every option below is implemented. Usage errors print `linuxtest: error: ...` plus usage on stderr and exit `2`.

| Meaning | PowerShell | bash |
|---|---|---|
| Results folder | `-ResultsDir <path>` | `--results-dir <path>` |
| TFM filter | `-Tfm <tfm>` | `--tfm <tfm>` |
| Test filter | `-TestFilter <expr>` | `--test-filter <expr>` |
| Coverage | `-Coverage` | `--coverage` |
| Constrained wall-clock | `-ConstrainedWallClock` | `--constrained-wall-clock` |
| Remove NuGet volume | `-RemoveNugetVolume` | `--remove-nuget-volume` |
| Help | `-Help`, `-h`, `--help` | `-h`, `--help` |

| Option | `unit` | `all` | `clean` | `check` |
|---|---|---|---|---|
| Results dir | Active. Default `<repo-root>/TestResults/linux/`. | Active. Same default. | Accepted and ignored. | Used for the results-directory preflight. Does not create the directory. |
| `-Tfm` / `--tfm` | Limits the unconstrained run to one derived test TFM. On constrained runs, selects the constrained TFM, including `net8.0`. | Same, including the unconstrained part of constrained `all`. | Usage error, exit `2`. | Accepted and ignored. |
| `-TestFilter` / `--test-filter` | Passed through to `--filter` on unconstrained runs. On constrained runs, a class name maps to `-class`; a VSTest-style expression uses serialized `dotnet test`. | Same mapping on the surfaces this mode runs. | Usage error, exit `2`. | Accepted and ignored. |
| `-Coverage` / `--coverage` | Collects Cobertura for unconstrained `unit`. Combined with `-ConstrainedWallClock`, usage error. | Collects Cobertura for the unconstrained surface only. Allowed with `-ConstrainedWallClock`; constrained segment stays coverage-off. | Usage error, exit `2`. | Accepted and ignored. |
| `-ConstrainedWallClock` / `--constrained-wall-clock` | Runs only the constrained wall-clock tests. | Runs unconstrained tests first, then the constrained tests. | Usage error, exit `2`. | Accepted and ignored. |
| `-RemoveNugetVolume` / `--remove-nuget-volume` | Usage error, exit `2`. | Usage error, exit `2`. | Also removes volume `primetime-linux-nuget`. A missing volume is success. | Accepted and ignored. |

Wrong-mode use prints `linuxtest: error: option '<spelling>' cannot be used with '<mode>'.` plus usage, exits `2`, and does no guard or Docker work.

`unit -ConstrainedWallClock -Coverage` prints `linuxtest: error: option '<spelling>' cannot be used with constrained wall-clock unit runs.` plus usage and exits `2`. The default no-mode invocation with both options is the same usage error. On `all -ConstrainedWallClock -Coverage`, coverage applies only to the unconstrained surface.

If `clean` is given `-ConstrainedWallClock`, that wrong-mode error is still reported even when `-Coverage` is also present. If `unit` or `all` is given `-RemoveNugetVolume` together with `-Coverage`, the existing `-RemoveNugetVolume` wrong-mode error is kept.

`-Tfm` / `--tfm` accepts one derived test TFM of shape `net<major>.<minor>`, case-insensitive, with no platform suffix. The value is normalized by numeric major and minor (`NET8.0` and `net08.0` become `net8.0`). Membership uses the derived test TFM list. `net481` is rejected as `unknown test target framework 'net481'`. Malformed values, including `net8` and `net8.0-windows`, are rejected as `invalid target framework filter '<value>'`. A well-formed TFM that is not derived, including `net11.0`, is rejected as `unknown test target framework '<value>'`. Validation runs after guards and before results-directory creation and image build. Empty or whitespace-only values are parser errors (`requires a non-empty value`), exit `2`. A flag given a value, including `-Coverage:true` / `--coverage=true`, is a parser error (`does not take a value`), exit `2`. `-Tfm` and `-TestFilter` may be combined. Coverage may be combined with `-Tfm`, `-TestFilter`, and `-ResultsDir` on unconstrained runs.

`-Tfm` is a test-time restriction. Derivation, SDK line, runtime channels, restore, build, and the in-image assertion stay independent of it, so a TFM filter does not skip lower-runtime install or the assertion. When `-Tfm` is set, the unconstrained command keeps `-f <normalized>` and does not also pass `--framework`.

### Results, ownership, and coverage

`unit` and `all` create the resolved results directory, including missing parents. The default location is `<repo-root>/TestResults/linux/`, which `.gitignore` already ignores through `[Tt]est[Rr]esult*/`. The user does not create `TestResults/linux/` by hand. The default location is created by the script.

Unconstrained XML is `*.results.xml` directly in the results directory. Observed names are `{assembly}.NETCoreApp80.results.xml` for `-f net8.0` and `{assembly}.NETCoreApp100.results.xml` for `-f net10.0`. Result-file production depends on `XunitXml.TestLogger`, referenced by the five unit projects and the two Dev example projects. You do not need to add packages.

Constrained XML is written under `<results>/wall-clock/<Project>.<tfm>.results.xml`. Observed default names are `KZDev.PrimeTime.UnitTests.net10.0.results.xml` and `KZDev.SystemClock.PrimeTime.UnitTests.net10.0.results.xml`. Constrained `-Tfm net8.0` keeps `<Project>.net8.0.results.xml` names.

The results directory is never fully cleared. Stale `*.results.xml` files can remain and can satisfy the "at least one result file" check. Coverage-on runs remove prior Cobertura artifacts only.

The results path must not contain `,` or `"`, because the path is used in a Docker `--mount` value. A results directory inside `Source/` whose path segments below `Source/` do not match a `.dockerignore` excluded name produces a warning only, on `check`, `unit`, and `all`. The warning text starts with `WARNING: results directory`. Use the default location or a path outside `Source/` for a custom directory.

Windows Docker Desktop leaves result files, Dev example files, `wall-clock/` files, and Cobertura files usable by the current user without an extra step. Linux/WSL applies `linuxtest-chown.sh` after each unconstrained and constrained test container that mounted results, including after a failed container, so the invoking user can read and delete the tree without `sudo`. Test containers stay root so `/nuget` stays writable. `/nuget` stays mounted, writable, and root-owned. Do not `chown` or `sudo` after a successful Linux/WSL run.

If ownership fails after an otherwise passing segment, the reason is `could not set results ownership` (exit `2` on an otherwise passing `unit`; `all` aggregation otherwise). If the segment already failed or errored, the original status is kept and `linuxtest: warning: could not set results ownership` is printed.

Coverage is off by default. When `-Coverage` / `--coverage` is on, the script collects Cobertura XML only, using the existing `coverlet.collector`. It does not produce HTML. Output is GUID folders under the results tree, each containing `coverage.cobertura.xml`. Unconstrained `*.results.xml` stay directly in the results directory. Constrained XML stays under `wall-clock/`. Coverage evidence ignores `wall-clock/`. Coverage applies to unconstrained `unit` and the unconstrained surface of `all`. Constrained wall-clock runs stay coverage-off.

Coverage may combine with `-Tfm`, `-TestFilter`, and `-ResultsDir` on unconstrained runs, keeping `-f <normalized>` and not also passing `--framework` when `-Tfm` is set. A coverage-on unconstrained TFM that succeeded, executed tests, and produced no Cobertura file is ERROR with `no coverage files were produced`. A filtered no-match with `-Coverage` follows the observed PASS and does not require Cobertura files when zero tests executed. PASS/FAIL summary strings stay unchanged when coverage is on. The start line names `coverage: Cobertura`. A coverage-on test failure stays exit `1`. A manual `docker run` stays coverage-off because coverage attaches to the script-owned unconstrained command, not to the image `CMD`. `-Coverage` on `clean` is a usage error. `check` accepts and ignores it.

Coverage examples:

PowerShell:

```powershell
.\linuxtest.ps1 unit -Coverage
```

```powershell
.\linuxtest.ps1 unit -Tfm net8.0 -Coverage
```

bash:

```bash
./linuxtest.sh unit --coverage
```

```bash
./linuxtest.sh unit --tfm net8.0 --coverage
```

### Exit codes and summary lines

| Code | Meaning |
|---|---|
| `0` | Pass. Help also exits `0`. |
| `1` | Test verdict only. A failing unit or constrained test prints a FAIL line, exits `1`, and leaves the failing test name visible when the runner prints it. A coverage-on test failure stays exit `1`. |
| `2` | Nothing was tested, or a run-mode outcome that is not a test verdict. This code is not "drift only". A failed build is `2`, not `1`. Usage errors exit `2`, never `1`. PowerShell binding errors do not exit `1`. |

Exit `2` includes: a guard, usage, or environment problem; a wired option used with the wrong mode; `unit -ConstrainedWallClock -Coverage`; an invalid or unknown `-Tfm`; a results directory that cannot be created; image build failure; in-image assertion failure; a container that could not start or run (Docker codes 125-127); no result files produced; `no coverage files were produced` after a successful executing coverage-on unconstrained TFM; `could not set results ownership` after an otherwise passing segment; a `clean` failure, including leftover-container refusal; and an `all` part that could not be tested.

Reason strings are identical in both scripts. Troubleshooting-oriented reasons include `layout check failed`, `no target frameworks found`, `no test target frameworks found`, `global.json check failed`, `Docker preflight failed`, `results directory check failed`, `could not create the results directory`, `invalid target framework filter '<value>'`, `unknown test target framework '<value>'`, `image build failed (docker build exit code <n>)`, `image assertion failed`, `container could not run the test command (docker run exit code <n>)`, `tests failed (container exit code <n>)` (exit `1`), `no test result files were produced`, `result files did not show executed tests`, `no coverage files were produced`, `could not set results ownership`, `constrained wall-clock runner failed`, `constrained target framework '<tfm>' is not a derived test target framework`, `leftover container(s) use the image (<n>)`, `could not remove the image (docker rmi exit code <n>)`, `could not query the image (docker image ls exit code <n>)`, `could not list containers (docker ps exit code <n>)`, and `could not remove the NuGet volume (docker volume rm exit code <n>)`.

Drift failure names the highest TFM, where it is declared, the required SDK line, the actual `global.json` version, and what to update: `Update sdk.version in Source/global.json to a <line>.x SDK, or correct the TargetFrameworks declaration.` `global.json` must stay on the same major.minor line as the highest TFM. A higher or a lower line both fail. Patch may float within the line.

### Filters

Limit an unconstrained run to one framework:

PowerShell:

```powershell
.\linuxtest.ps1 unit -Tfm net8.0
```

bash:

```bash
./linuxtest.sh unit --tfm net8.0
```

`-Tfm net8.0` unconstrained writes only the `NETCoreApp80` result set. `-Tfm net481` exits `2` with `unknown test target framework 'net481'`. Invalid `-Tfm` values exit `2`. `-Tfm` does not skip lower-runtime install or the in-image assertion. When `-Tfm` is set, the unconstrained command keeps `-f <normalized>` and does not also pass `--framework`.

Restrict unconstrained tests with a `--filter` expression. Quote the expression in bash examples.

PowerShell:

```powershell
.\linuxtest.ps1 unit -TestFilter "FullyQualifiedName~GetFirstCallbackWaitTimeout_DelegatesToGetCallbackWaitTimeout"
```

bash:

```bash
./linuxtest.sh unit --test-filter "FullyQualifiedName~GetFirstCallbackWaitTimeout_DelegatesToGetCallbackWaitTimeout"
```

A filtered unconstrained run that matches nothing follows the observed `dotnet test` outcome. Observed unconstrained no-match writes result files, prints `No test matches the given testcase filter`, exits `0`, and reports PASS. It must not be treated as an unfiltered full-suite pass.

On constrained runs, a class-name filter stays on the in-process runner as `-class`. A method-name-only value without operators is treated as a class name on the constrained path. A constrained VSTest-style expression runs project-level `dotnet test` with `--filter`, `-c Release --no-build -f <tfm>`, and serialized xUnit settings, still under `--cpus=1`. A filtered constrained run keeps `<Project>.<tfm>.results.xml` names and accepts a legitimate no-match in one constrained project.

Run the constrained projects on `net8.0`:

PowerShell:

```powershell
.\linuxtest.ps1 unit -ConstrainedWallClock -Tfm net8.0
```

bash:

```bash
./linuxtest.sh unit --constrained-wall-clock --tfm net8.0
```

Filters may be combined with each other. Coverage may combine with `-Tfm`, `-TestFilter`, and `-ResultsDir` on unconstrained runs.

PowerShell:

```powershell
.\linuxtest.ps1 unit -Tfm net8.0 -TestFilter "FullyQualifiedName~GetFirstCallbackWaitTimeout_DelegatesToGetCallbackWaitTimeout" -Coverage
```

bash:

```bash
./linuxtest.sh unit --tfm net8.0 --test-filter "FullyQualifiedName~GetFirstCallbackWaitTimeout_DelegatesToGetCallbackWaitTimeout" --coverage
```

### Cache and rebuilds

Restore inputs are copied with `COPY --parents` before `dotnet restore`. Remaining source is copied afterward, so a source-only edit reuses the restore layer. Unconstrained and constrained test containers mount the named volume `primetime-linux-nuget` at `/nuget` with `NUGET_PACKAGES=/nuget`. Docker creates that volume implicitly on first mount. Package downloads persist across `--rm` containers. `unit` and `all` print `NuGet volume      : primetime-linux-nuget`. Assertion containers do not mount the volume.

Full-suite wall time is dominated by test execution, so cache reuse shows up as a cached restore rather than as a large drop in elapsed time.

Host script edits do not invalidate image layers while `linuxtest.ps1` and `linuxtest.sh` stay excluded from the image by exact name. The next `unit` or `all` still runs `docker build`, which can reuse cache. Helper scripts `linuxtest-assert.sh`, `linuxtest-wallclock.sh`, and `linuxtest-chown.sh` remain in the image. Helper script edits still rebuild the source-copy layer; restore stays cached if restore inputs are unchanged. `Docs/` stays in the Docker context. Host `artifacts/` already sits outside the `Source/` build context.

The in-image assertion reports `Image SDK` and `Image runtimes`. It receives the expected SDK line and runtime channels from the script at run time.

### Teardown

Remove the tagged image:

PowerShell:

```powershell
.\linuxtest.ps1 clean
```

bash:

```bash
./linuxtest.sh clean
```

Also remove the NuGet volume:

PowerShell:

```powershell
.\linuxtest.ps1 clean -RemoveNugetVolume
```

bash:

```bash
./linuxtest.sh clean --remove-nuget-volume
```

`clean` removes the tagged image. `clean -RemoveNugetVolume` / `clean --remove-nuget-volume` also removes `primetime-linux-nuget`. `clean` without the flag leaves the volume.

With the volume flag, leftover containers still refuse and remove nothing, including the volume. The image is removed first; image-removal or image-query failure does not remove the volume. Missing volume is success. Volume-removal failure exits `2` with `could not remove the NuGet volume (docker volume rm exit code <n>)`. If the image is absent and the volume exists, the flag still removes the volume. PASS text names both outcomes, for example `linuxtest: PASS (clean) - <image outcome>; NuGet volume 'primetime-linux-nuget' removed` or `... NuGet volume 'primetime-linux-nuget' not found; nothing to remove`.

`clean` removes only the tagged image. Without the volume flag it leaves `primetime-linux-nuget` in place. It also leaves dangling images from earlier rebuilds, the BuildKit cache, base images, and host results. Containers started by the scripts use `--rm`, so a completed run should not leave containers behind. An interrupted run may leave containers; `clean` then refuses until those containers are removed with the printed `docker rm -f` commands. `clean` can be used after a drift failure, because it does not run the drift check.

### Troubleshooting

| Symptom | What it means | What to do |
|---|---|---|
| `.\linuxtest.ps1` cannot run because of ExecutionPolicy | PowerShell blocked the script file | Use `powershell -ExecutionPolicy Bypass -File .\linuxtest.ps1 ...` or `pwsh -File .\linuxtest.ps1 ...` for that invocation. |
| `\r: command not found`, or a bad interpreter error, when running `linuxtest.sh` | The `.sh` file has CRLF endings | Restore LF endings. The repository stores `*.sh` as LF through `.gitattributes`, and `linuxtest.sh` is committed as `100755`. Do not edit `Source/.editorconfig` for this. |
| `docker: command not found` / `Docker CLI not found on PATH.` | Docker CLI is missing from `PATH` | Install Docker and open a new shell so `docker` resolves. |
| `Cannot reach the Docker daemon` | Daemon is not running or not reachable | Start Docker Desktop or the Docker service. The scripts do not start it. The unreachable-daemon text starts with `Cannot reach the Docker daemon` and ends with `Start Docker Desktop or the Docker service.` |
| `Docker is not in Linux containers mode` | Docker is in Windows containers mode, or otherwise not Linux | Switch Docker to Linux containers. The preflight text is `Docker is not in Linux containers mode (OSType=<value>). Switch Docker to Linux containers.` |
| Drift failure / `global.json check failed` | Highest TFM SDK line and `global.json` disagree, or `global.json` cannot be read | Read the drift message. Update `Source/global.json` `sdk.version` to the required `<line>.x` SDK, or correct the TFM declaration. Then run `check`. |
| `no target frameworks found` / `no test target frameworks found` | Derivation found no usable modern TFMs | Check TFM declarations under `Source/` and under `Source/Tst`. |
| Missing runtime, including `Microsoft.NETCore.App 8.0.0` not found, or assertion text `missing runtime(s)` | The image lacks a runtime required by a test TFM | Read the `Image SDK` and `Image runtimes` lines from the assertion. Rebuild through `unit` or `all` so the scripts pass derived `RUNTIME_CHANNELS`. A manual build that omits `RUNTIME_CHANNELS` installs no extra runtimes. |
| Manual `docker build` fails because `SDK_VERSION` was not supplied | The Dockerfile requires `SDK_VERSION` and has no default | Use the scripts. If building manually, pass `--build-arg SDK_VERSION=<line>` and `--build-arg RUNTIME_CHANNELS=<channels>`. |
| `image build failed` | `docker build` returned non-zero | Exit code is `2`. Read the build output. This is not a test verdict. |
| `image assertion failed` | Built image SDK or runtimes did not match the derived expectation | Exit code is `2`. Use the `Image SDK` / `Image runtimes` lines. |
| Results path rejected for `,` or `"` | The path cannot be used in a Docker `--mount` value | Choose a path without those characters. |
| Warning that the results directory is inside `Source/` and not excluded by `.dockerignore` | A custom results path will enter the build context | Use the default location or a path outside `Source/`. The warning does not fail the run. |
| `no test result files were produced` | The test command returned success but no expected XML was found | Exit code is `2`. Inspect the results directory. Remember that stale files from an earlier run can also satisfy the check, so a reused directory can hide a missing write. |
| `no coverage files were produced` | A coverage-on unconstrained run succeeded, executed tests, and wrote no Cobertura file | Exit code is `2`. Inspect GUID folders under the results tree. |
| `leftover container(s) use the image` | `clean` found containers created from `primetime-linux-tests` | Remove the listed containers with the printed `docker rm -f` commands, then rerun `clean`. |
| `could not remove the NuGet volume` | `clean -RemoveNugetVolume` could not remove `primetime-linux-nuget` | Exit code is `2`. Read the Docker error and retry after leftover containers are gone. |
| `-Tfm net481` / `unknown test target framework 'net481'` | `net481` is not a derived test TFM | Use `net8.0` or `net10.0`, or omit `-Tfm`. Validate `net481` on Windows. |
| `unit -ConstrainedWallClock -Coverage` usage error | Coverage cannot be combined with constrained wall-clock unit runs | Run constrained tests without `-Coverage`, or collect coverage on unconstrained `unit`. |
| Tools tests fail looking for a directory that contains `Source` and `README.md` after a manual `docker run` | The default `CMD` does not apply the scripted repository-root shim | Use the scripts. A manual default-`CMD` run is not the supported Tools-test layout. |
| Permission errors reading or deleting results on Linux/WSL after a successful run | Ownership should already have been applied | Confirm the run completed the ownership step. If ownership failed, look for `could not set results ownership` or the ownership warning. |
| `linuxtest.sh` misbehaves under Git Bash | Unsupported host for the run path | Run from Linux or WSL. |
| WSL cannot reach Docker | Docker integration is inactive for that distro | Enable Docker Desktop WSL integration for that distro, or run from a Linux host with Docker. Git Bash is not the workaround. |
| Container start fails on the results bind mount | Docker Desktop must be able to bind-mount the results path | Use a path that Docker can share. A path outside shared locations can fail at container start. |
| Constrained wall-clock test fails intermittently | Timing-sensitive suites under one CPU | Read the failing test name. Do not change suite behavior to force a pass. The constrained option is the supported local reproduction path. |
| Layout failure | `linuxtest.dockerfile` or `global.json` is missing next to the script | Restore those files beside the scripts in `Source/`. |

`clean` can be used after a drift failure, because it does not run the drift check.

### Add a target framework

This checklist applies to **any project under `Source/`**, because the highest-TFM scan covers the whole tree, including `Dev` and `Tools`. Adding a TFM only to `Src`, `Tools`, or `Dev` can still change the highest TFM and therefore the SDK line.

1. Update the `TargetFramework` / `TargetFrameworks` declaration in the relevant `Directory.Build.props`, `Directory.Build.targets`, or `.csproj` under `Source/`.
2. If tests must run on the new TFM, update the test TFM declarations under `Source/Tst` as well. Runtime channels are derived from `Source/Tst` only.
3. Add or update package conditions when the new TFM needs them. Current conditions include `netstandard2.0` polyfill versions in `Source/Directory.Packages.props`, `Microsoft.Extensions.TimeProvider.Testing` when `TargetFramework` is not `net481` in `Source/Tst/Directory.Packages.props`, product-project `netstandard2.0` package item groups, and `net481` test package references such as `Microsoft.Bcl.TimeProvider`. `Source/Directory.Packages.props` currently versions `Microsoft.Extensions.Configuration`, `Microsoft.Extensions.DependencyInjection`, and `Microsoft.Extensions.Hosting` without per-TFM blocks.
4. If the new TFM is the new highest, update `Source/global.json` so `sdk.version` stays on that TFM's SDK major.minor line. Patch may float within the line.
5. Run `check` and confirm Highest TFM, SDK line, Test TFMs, Runtime channels, and `global.json` consistency.
6. Run `unit` (or `all`) so the image rebuilds with the derived `SDK_VERSION` and `RUNTIME_CHANNELS`. The scripts always pass both build args.
7. If the new TFM is lower than the SDK line and is a test TFM, confirm the next assertion lists its runtime.

`net481` remains Windows-only and is ignored by the drift guard. It is not a derived test TFM. `netstandard*` TFMs are ignored by the drift guard. Do not hard-code a new SDK tag in the Dockerfile. CI `setup-dotnet` currently uses `dotnet-version: 10.x`. That value is separate from this local tooling. This documentation does not edit CI. A CI SDK change is a CI-owner decision and is not a required step of the local container path.

### Manual image build (secondary)

The scripts are the supported path. A maintainer who builds the image by hand, from `Source/`, must supply the derived arguments:

```text
docker build --build-arg SDK_VERSION=<line> --build-arg RUNTIME_CHANNELS=<channels> -t primetime-linux-tests -f linuxtest.dockerfile .
```

Today those derived values are `10.0` and `8.0`. They come from derivation rather than from a permanent pin. `SDK_VERSION` is required. Omitting `RUNTIME_CHANNELS` installs no extra runtimes. A manual `docker run` uses the image default `CMD` (unfiltered unconstrained suite on `net8.0` then `net10.0`, coverage off, no constrained path). The default `CMD` does not mount repo-root `README.md` and does not create the Tools-test layout. The scripts own the results mount (`--mount type=bind`). The SDK image already provides `pwsh`, so a manual image build does not need an extra PowerShell install.

### Known verification limits

Linux and WSL remain the supported `.sh` hosts. The notes below record verification status on this development machine and do not change that supported-host statement.

- Docker-backed bash `check` has not been verified on this development machine, because Ubuntu WSL Docker integration is inactive, and Git Bash/MSYS is not a supported host for that path.
- Docker-backed bash `unit` / `all` / `clean` remains unverified for the same reason.
- Docker-backed bash constrained runs remain unverified for the same reason.
- Docker-backed bash filter, cache, and volume-removal runs remain unverified for the same reason.
- Docker-backed bash coverage runs remain unverified for the same reason.
- Linux/WSL ownership of files produced by a real `.sh` run remains unverified for the same reason. The ownership behavior is implemented.
- PowerShell Docker-backed acceptance and Windows Docker Desktop result usability have been verified on this development machine.
