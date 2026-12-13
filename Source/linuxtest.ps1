<#
.SYNOPSIS
  Runs PrimeTime tests in a Linux container (Windows PowerShell 5.1 and PowerShell 7+).

.DESCRIPTION
  Entry point for the Linux container test workflow. This file lives next to linuxtest.dockerfile in the
  Source directory and has the same modes and options as linuxtest.sh.

  Modes:
    unit    Run the unconstrained Linux unit surface in the container (default): verify the setup, build the
            image, verify the SDK and runtimes inside it, run the five unit projects on every derived test
            target framework (net8.0 then net10.0 today), skip net481 visibly, and print a PASS or FAIL summary.
            With -ConstrainedWallClock, run only the constrained wall-clock tests. -Tfm limits the run to one
            derived test target framework, including constrained runs. -TestFilter restricts unconstrained
            tests with --filter and applies the constrained class/VSTest mapping when -ConstrainedWallClock is set.
    all     Run the same unconstrained Linux unit surface as 'unit'. Does not run the constrained wall-clock
            tests unless -ConstrainedWallClock is set; then it runs the unconstrained suite first, then the
            constrained wall-clock tests. Reports every selected TFM failure and every constrained failure.
            -Tfm and -TestFilter apply to the surfaces this mode runs.
    check   Verify the setup without building or running tests: derive the SDK line and runtime channels from
            the target frameworks, verify Source/global.json is on that SDK line, verify Docker is reachable in
            Linux containers mode, and verify the results directory can be used.
    clean   Remove the Linux test image (primetime-linux-tests). A missing image is not an error. Refuses
            (exit 2) when containers created from the image exist; it never removes containers or host results.
            Without -RemoveNugetVolume the NuGet cache volume is left in place. With -RemoveNugetVolume the
            volume primetime-linux-nuget is also removed after the image. A missing volume is not an error.

  Options (parsed by this script, not by the PowerShell parameter binder, so that usage errors exit 2):
    -ResultsDir <path>            Results directory (default: <repo>/TestResults/linux). Active for unit and all.
    -Tfm <tfm>                    Limit unit and all runs to one derived test target framework (for example net8.0),
                                  including constrained runs.
    -TestFilter <expr>            Restrict unconstrained tests with a --filter expression. When
                                  -ConstrainedWallClock is set, a class name maps to -class and a VSTest-style
                                  expression uses serialized dotnet test.
    -Coverage                     Collect Cobertura XML for unconstrained unit and for the unconstrained surface
                                  of all (default off). May combine with -Tfm, -TestFilter, and -ResultsDir on
                                  unconstrained runs. Cannot be used with constrained wall-clock unit runs.
                                  On all -ConstrainedWallClock -Coverage, coverage applies only to the
                                  unconstrained surface. Constrained runs stay coverage-off. Cannot be used
                                  with clean.
    -ConstrainedWallClock         Run the constrained wall-clock tests with one CPU and serialized xUnit.
                                  unit runs only those tests. all runs unconstrained tests first, then the
                                  constrained tests. Default surface: entire KZDev.PrimeTime.UnitTests and
                                  entire KZDev.SystemClock.PrimeTime.UnitTests, Release, net10.0.
                                  all without this option does not run the constrained tests. clean does not
                                  accept this option.
    -RemoveNugetVolume            Valid only with 'clean'. Also remove the NuGet cache volume
                                  primetime-linux-nuget.
    -Help                         Show usage and exit 0.

  Exit codes: 0 = pass, 1 = the test run executed and failed, 2 = no test verdict exists (guard, usage, or
  environment problem, image build or assertion failure, the container could not run, no result files were
  produced).

.EXAMPLE
  .\linuxtest.ps1 check
#>

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$script:LtExcludedDirectoryNames = @(
    'bin', 'obj', '.vs', '.idea', '.vscode', 'TestResults', 'linux-tests-results', 'BenchmarkDotNet.Artifacts',
    'node_modules', '.git')
$script:LtModes = @('unit', 'all', 'check', 'clean')
$script:LtLabelWidth = 19
$script:LtImageName = 'primetime-linux-tests'
$script:LtNugetVolumeName = 'primetime-linux-nuget'
$script:LtNugetPackagesPath = '/nuget'
$script:LtContainerResultsPath = '/app/Tst/linux-tests-results'
$script:LtResultFilePattern = '.results.xml'
$script:LtSolutionFileName = 'KZDev.PrimeTime.slnx'
$script:LtUnitProjects = @(
    'KZDev.PrimeTime.UnitTests',
    'KZDev.PrimeTime.Testing.UnitTests',
    'KZDev.SystemClock.PrimeTime.UnitTests',
    'KZDev.SystemClock.PrimeTime.Testing.UnitTests',
    'KZDev.PrimeTime.Tools.UnitTests')
$script:LtConstrainedProjects = @(
    'KZDev.PrimeTime.UnitTests',
    'KZDev.SystemClock.PrimeTime.UnitTests')
$script:LtConstrainedDefaultTfm = 'net10.0'
$script:LtWallClockDirectoryName = 'wall-clock'
$script:LtContainerChownHelperPath = '/app/linuxtest-chown.sh'
$script:LtCoverageCollectArgument = 'XPlat Code Coverage;Format=cobertura'
$script:LtCoverageFileSuffix = '.cobertura.xml'
# Directory names excluded by Source/.dockerignore (exact, case-sensitive segment match).
$script:LtDockerIgnoredNames = @('bin', 'obj', 'TestResults', 'linux-tests-results', 'BenchmarkDotNet.Artifacts', '.vs', '.idea', '.vscode')

#region Output helpers

function Write-LtOut {
    param([string]$Text)
    [Console]::Out.WriteLine($Text)
}

function Write-LtErr {
    param([string]$Text)
    [Console]::Error.WriteLine($Text)
}

function Get-LtUsageLines {
    return @(
        'Usage: linuxtest.ps1 [unit|all|check|clean] [options]',
        '',
        'Modes (default: unit):',
        '  unit     Run the unconstrained Linux unit surface in the container.',
        '           With -ConstrainedWallClock, run only the constrained wall-clock tests.',
        '  all      Run the unconstrained Linux unit surface in the container.',
        '           With -ConstrainedWallClock, run unconstrained tests first, then the constrained wall-clock tests.',
        '  check    Verify SDK/runtime derivation, global.json, Docker, and the results directory.',
        '  clean    Remove the Linux test image (primetime-linux-tests).',
        '',
        'Options:',
        '  -ResultsDir <path>            Results directory (default: <repo>/TestResults/linux).',
        '  -Tfm <tfm>                    Limit unit and all runs to one derived test target framework',
        '                                (for example net8.0), including constrained runs.',
        '  -TestFilter <expr>            Restrict unconstrained tests with a --filter expression. When',
        '                                -ConstrainedWallClock is set, a class name maps to -class and a',
        '                                VSTest-style expression uses serialized dotnet test.',
        '  -Coverage                     Collect Cobertura XML for unconstrained unit and for the unconstrained',
        '                                surface of all (default off). May combine with -Tfm, -TestFilter, and',
        '                                -ResultsDir on unconstrained runs. Cannot be used with constrained',
        '                                wall-clock unit runs. On all -ConstrainedWallClock -Coverage, coverage',
        '                                applies only to the unconstrained surface. Constrained runs stay',
        '                                coverage-off. Cannot be used with clean.',
        '  -ConstrainedWallClock         Run the constrained wall-clock tests with one CPU and serialized xUnit.',
        '                                unit runs only those tests. all runs unconstrained tests first, then the',
        '                                constrained tests. Default surface: entire KZDev.PrimeTime.UnitTests and',
        '                                entire KZDev.SystemClock.PrimeTime.UnitTests, Release, net10.0.',
        '                                all without this option does not run the constrained tests. clean does not',
        '                                accept this option.',
        '  -RemoveNugetVolume            Valid only with clean. Also remove the NuGet cache volume',
        '                                primetime-linux-nuget.',
        '  -Help                         Show this help and exit 0.',
        '',
        'Exit codes: 0 = pass, 1 = test failure, 2 = guard, usage, or environment problem (nothing was tested).')
}

function Write-LtReportLine {
    param([string]$Label, [string]$Text)
    Write-LtOut ('  ' + $Label.PadRight($script:LtLabelWidth) + ': ' + $Text)
}

#endregion

#region Result helpers

function New-LtResult {
    param([string]$Name, [string]$Status, [string]$Message, [string]$Value)
    return [pscustomobject]@{
        Name    = $Name
        Status  = $Status
        Message = $Message
        Value   = $Value
    }
}

function Get-LtResultText {
    param([object]$Result)
    if ($Result.Status -eq 'PASS') {
        return $Result.Value
    }
    if ($Result.Status -eq 'SKIPPED') {
        return 'SKIPPED (' + $Result.Message + ')'
    }
    if ([string]::IsNullOrEmpty($Result.Value)) {
        return 'FAIL: ' + $Result.Message
    }
    return $Result.Value + ' - FAIL: ' + $Result.Message
}

#endregion

#region Argument parsing

function Set-LtFirstError {
    param([hashtable]$Parsed, [string]$Message)
    if ($null -eq $Parsed.Error) {
        $Parsed.Error = $Message
    }
}

function ConvertFrom-LtArguments {
    param([object[]]$Arguments)

    $parsed = @{
        Mode                      = $null
        ResultsDir                = $null
        Tfm                       = $null
        TestFilter                = $null
        Coverage                  = $false
        ConstrainedWallClock      = $false
        RemoveNugetVolume         = $false
        Help                      = $false
        Error                     = $null
        FirstReserved             = $null
        TfmSpecified              = $false
        TestFilterSpecified       = $false
        TfmSpelling               = $null
        TestFilterSpelling        = $null
        RemoveNugetVolumeSpelling = $null
        CoverageSpelling          = $null
        ConstrainedWallClockSpelling = $null
        FirstCleanFilterSpelling  = $null
    }
    $reservedKeys = @()
    $valueOptions = @{
        'resultsdir' = 'ResultsDir'
        'tfm'        = 'Tfm'
        'testfilter' = 'TestFilter'
    }
    $flagOptions = @{
        'coverage'              = 'Coverage'
        'constrainedwallclock'  = 'ConstrainedWallClock'
        'removenugetvolume'     = 'RemoveNugetVolume'
        'help'                  = 'Help'
        'h'                     = 'Help'
    }

    if ($null -eq $Arguments) {
        $Arguments = @()
    }

    $index = 0
    while ($index -lt $Arguments.Count) {
        $arg = [string]$Arguments[$index]
        $index++

        if ($arg -ceq '--help') {
            $parsed.Help = $true
            continue
        }

        if (-not $arg.StartsWith('-')) {
            if ($null -ne $parsed.Mode) {
                Set-LtFirstError $parsed ("more than one mode specified ('" + $parsed.Mode + "' and '" + $arg + "')")
            }
            else {
                $parsed.Mode = $arg
            }
            continue
        }

        $body = $arg.Substring(1)
        $inline = $null
        $colon = $body.IndexOf(':')
        if ($colon -ge 0) {
            $inline = $body.Substring($colon + 1)
            $body = $body.Substring(0, $colon)
        }
        $bodyKey = $body.ToLowerInvariant()

        if ($valueOptions.ContainsKey($bodyKey)) {
            $key = [string]$valueOptions[$bodyKey]
            if (($reservedKeys -contains $key) -and ($null -eq $parsed.FirstReserved)) {
                $parsed.FirstReserved = $arg
            }
            if ($key -eq 'Tfm') {
                $parsed.TfmSpecified = $true
                if ($null -eq $parsed.TfmSpelling) {
                    $parsed.TfmSpelling = $arg
                }
                if ($null -eq $parsed.FirstCleanFilterSpelling) {
                    $parsed.FirstCleanFilterSpelling = $arg
                }
            }
            if ($key -eq 'TestFilter') {
                $parsed.TestFilterSpecified = $true
                if ($null -eq $parsed.TestFilterSpelling) {
                    $parsed.TestFilterSpelling = $arg
                }
                if ($null -eq $parsed.FirstCleanFilterSpelling) {
                    $parsed.FirstCleanFilterSpelling = $arg
                }
            }
            $value = $null
            if ($null -ne $inline) {
                $value = $inline
            }
            elseif (($index -lt $Arguments.Count) -and (-not ([string]$Arguments[$index]).StartsWith('-'))) {
                $value = [string]$Arguments[$index]
                $index++
            }
            else {
                Set-LtFirstError $parsed ("option '-" + $key + "' requires a value")
                continue
            }
            if ([string]::IsNullOrWhiteSpace($value)) {
                Set-LtFirstError $parsed ("option '-" + $key + "' requires a non-empty value")
                continue
            }
            $parsed[$key] = $value
            continue
        }

        if ($flagOptions.ContainsKey($bodyKey)) {
            $key = [string]$flagOptions[$bodyKey]
            if (($reservedKeys -contains $key) -and ($null -eq $parsed.FirstReserved)) {
                $parsed.FirstReserved = $arg
            }
            if ($key -eq 'RemoveNugetVolume') {
                if ($null -eq $parsed.RemoveNugetVolumeSpelling) {
                    $parsed.RemoveNugetVolumeSpelling = $arg
                }
            }
            if ($key -eq 'Coverage') {
                if ($null -eq $parsed.CoverageSpelling) {
                    $parsed.CoverageSpelling = $arg
                }
            }
            if ($key -eq 'ConstrainedWallClock') {
                if ($null -eq $parsed.ConstrainedWallClockSpelling) {
                    $parsed.ConstrainedWallClockSpelling = $arg
                }
            }
            if ($null -ne $inline) {
                Set-LtFirstError $parsed ("option '" + $arg + "' does not take a value")
                continue
            }
            $parsed[$key] = $true
            continue
        }

        Set-LtFirstError $parsed ("unknown option '" + $arg + "'")
    }

    if ($null -eq $parsed.Mode) {
        $parsed.Mode = 'unit'
    }
    else {
        $parsed.Mode = ([string]$parsed.Mode).ToLowerInvariant()
        if (($script:LtModes -notcontains $parsed.Mode) -and ($null -eq $parsed.Error)) {
            $parsed.Error = "unknown mode '" + $parsed.Mode + "'"
        }
    }

    return $parsed
}

#endregion

#region Paths

function Get-LtSourceRoot {
    $root = $PSScriptRoot
    if ([string]::IsNullOrEmpty($root)) {
        $root = Split-Path -Parent $MyInvocation.MyCommand.Path
    }
    $root = [System.IO.Path]::GetFullPath($root)
    $trimmed = $root.TrimEnd([char]'\', [char]'/')
    if ($trimmed.Length -eq 0) {
        return $root
    }
    return $trimmed
}

function Resolve-LtResultsDirectory {
    param([string]$ResultsDir, [string]$SourceRoot)

    $path = $ResultsDir
    if ([string]::IsNullOrEmpty($path)) {
        $repoRoot = [System.IO.Path]::GetDirectoryName($SourceRoot)
        $path = Join-Path (Join-Path $repoRoot 'TestResults') 'linux'
    }
    elseif (-not [System.IO.Path]::IsPathRooted($path)) {
        $path = Join-Path (Get-Location).ProviderPath $path
    }
    $full = [System.IO.Path]::GetFullPath($path)
    $trimmed = $full.TrimEnd([char]'\', [char]'/')
    if ($trimmed.Length -eq 0 -or $trimmed.EndsWith(':')) {
        return $full
    }
    return $trimmed
}

#endregion

#region Derivation

function Get-LtScanFiles {
    param([string]$Root)

    $fullPaths = New-Object System.Collections.Generic.List[string]
    $relativePaths = New-Object System.Collections.Generic.List[string]
    $pending = New-Object System.Collections.Generic.Stack[string]
    $pending.Push($Root)
    while ($pending.Count -gt 0) {
        $directory = $pending.Pop()
        foreach ($file in [System.IO.Directory]::GetFiles($directory)) {
            $name = [System.IO.Path]::GetFileName($file)
            if (($name -ceq 'Directory.Build.props') -or ($name -ceq 'Directory.Build.targets') -or
                $name.EndsWith('.csproj', [System.StringComparison]::Ordinal)) {
                $fullPaths.Add($file)
                $relative = $file.Substring($Root.Length).TrimStart([char]'\', [char]'/').Replace('\', '/')
                $relativePaths.Add($relative)
            }
        }
        foreach ($subDirectory in [System.IO.Directory]::GetDirectories($directory)) {
            $subName = [System.IO.Path]::GetFileName($subDirectory)
            if ($script:LtExcludedDirectoryNames -cnotcontains $subName) {
                $pending.Push($subDirectory)
            }
        }
    }

    $keys = $relativePaths.ToArray()
    $items = $fullPaths.ToArray()
    [System.Array]::Sort($keys, $items, [System.StringComparer]::Ordinal)
    $result = New-Object System.Collections.Generic.List[object]
    for ($i = 0; $i -lt $keys.Length; $i++) {
        $result.Add([pscustomobject]@{ Full = $items[$i]; Relative = $keys[$i] })
    }
    return $result.ToArray()
}

function Get-LtDerivation {
    param([string]$SourceRoot)

    $declarations = New-Object System.Collections.Generic.List[object]
    $ignored = New-Object System.Collections.Generic.List[string]
    $warnings = New-Object System.Collections.Generic.List[string]
    $commentPattern = '<!--.*?(?:-->|\z)'
    $elementPattern = '<TargetFrameworks?(?:\s[^>]*)?>([^<]*)</TargetFrameworks?\s*>'
    $tokenPattern = '^net([0-9]+)\.([0-9]+)(-.+)?$'

    foreach ($file in @(Get-LtScanFiles -Root $SourceRoot)) {
        $text = [System.IO.File]::ReadAllText($file.Full)
        $text = [regex]::Replace($text, $commentPattern, '', [System.Text.RegularExpressions.RegexOptions]::Singleline)
        $elements = [regex]::Matches($text, $elementPattern, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
        foreach ($element in $elements) {
            foreach ($rawToken in $element.Groups[1].Value.Split(';')) {
                $token = $rawToken.Trim()
                if ($token.Length -eq 0) {
                    continue
                }
                if ($token.Contains('$(')) {
                    $ignored.Add($token)
                    $warnings.Add("WARNING: unresolved MSBuild property in target framework value '" + $token + "' in " +
                        $file.Relative + '; it was ignored.')
                    continue
                }
                $match = [regex]::Match($token, $tokenPattern, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
                if ($match.Success -and ([int]$match.Groups[1].Value -ge 5)) {
                    $version = [string][int]$match.Groups[1].Value + '.' + [string][int]$match.Groups[2].Value
                    if ($match.Groups[3].Success -and $match.Groups[3].Value.Length -gt 0) {
                        $warnings.Add("WARNING: platform-specific target framework '" + $token + "' in " + $file.Relative +
                            ' was normalized to net' + $version + '; it generally cannot build in a Linux container.')
                    }
                    $declarations.Add([pscustomobject]@{ Relative = $file.Relative; Version = $version })
                }
                else {
                    $ignored.Add($token)
                }
            }
        }
    }

    $allVersions = @($declarations | ForEach-Object { $_.Version } | Select-Object -Unique |
            Sort-Object -Property @{ Expression = { [version]$_ } } -Descending)
    $testVersions = @($declarations | Where-Object { $_.Relative.StartsWith('Tst/', [System.StringComparison]::Ordinal) } |
            ForEach-Object { $_.Version } | Select-Object -Unique |
            Sort-Object -Property @{ Expression = { [version]$_ } } -Descending)

    $failure = ''
    $highest = ''
    $sdkLine = ''
    $sources = @()
    $channels = ''
    if ($allVersions.Count -eq 0) {
        $failure = 'NoTfms'
    }
    else {
        $sdkLine = [string]$allVersions[0]
        $highest = 'net' + $sdkLine
        $sources = @($declarations | Where-Object { $_.Version -eq $sdkLine } | ForEach-Object { $_.Relative } |
                Select-Object -Unique)
        if ($testVersions.Count -eq 0) {
            $failure = 'NoTestTfms'
        }
        else {
            $channelVersions = @($testVersions | Where-Object { $_ -ne $sdkLine } |
                    Sort-Object -Property @{ Expression = { [version]$_ } })
            $channels = $channelVersions -join ','
        }
    }

    $ignoredUnique = @($ignored | Select-Object -Unique)
    if ($ignoredUnique.Count -gt 0) {
        $ignoredKeys = [string[]]$ignoredUnique
        [System.Array]::Sort($ignoredKeys, [System.StringComparer]::Ordinal)
        $ignoredUnique = $ignoredKeys
    }

    return [pscustomobject]@{
        Failure          = $failure
        AllTfms          = @($allVersions | ForEach-Object { 'net' + $_ })
        HighestTfm       = $highest
        SdkLine          = $sdkLine
        TestTfms         = @($testVersions | ForEach-Object { 'net' + $_ })
        RuntimeChannels  = $channels
        HighestSources   = @($sources)
        IgnoredTfms      = @($ignoredUnique)
        Warnings         = @($warnings | Select-Object -Unique)
    }
}

function Get-LtDockerBuildArgs {
    param([object]$Derivation)
    return @(
        '--build-arg', ('SDK_VERSION=' + $Derivation.SdkLine),
        '--build-arg', ('RUNTIME_CHANNELS=' + $Derivation.RuntimeChannels))
}

# The only place the run-time expectations for linuxtest-assert.sh are constructed. They come from the same derivation
# as the build arguments; LINUXTEST_RUNTIME_CHANNELS is always supplied (possibly empty).
function Get-LtDockerAssertArgs {
    param([object]$Derivation)
    return @(
        '-e', ('LINUXTEST_SDK_LINE=' + $Derivation.SdkLine),
        '-e', ('LINUXTEST_RUNTIME_CHANNELS=' + $Derivation.RuntimeChannels))
}

function Get-LtNoTfmsMessage {
    return 'no .NET 5+ target framework is declared in Directory.Build.props, Directory.Build.targets, or ' +
        '*.csproj files under the Source directory.'
}

function Get-LtNoTestTfmsMessage {
    return 'no .NET 5+ target framework is declared under Tst; runtime channels cannot be derived.'
}

#endregion

#region Guard checks

function Test-LtLayout {
    param([string]$SourceRoot)

    $missing = New-Object System.Collections.Generic.List[string]
    foreach ($name in @('linuxtest.dockerfile', 'global.json')) {
        if (-not [System.IO.File]::Exists((Join-Path $SourceRoot $name))) {
            $missing.Add($name)
        }
    }
    if ($missing.Count -gt 0) {
        return New-LtResult 'Layout' 'FAIL' ('missing required file(s) in ' + $SourceRoot + ': ' + ($missing -join ', ') +
            '. linuxtest must run from the Source directory next to linuxtest.dockerfile and global.json.') ''
    }
    return New-LtResult 'Layout' 'PASS' '' 'OK'
}

function Test-LtGlobalJson {
    param([string]$SourceRoot, [object]$Derivation)

    $path = Join-Path $SourceRoot 'global.json'
    if (-not [System.IO.File]::Exists($path)) {
        return New-LtResult 'global.json' 'SKIPPED' 'global.json is missing' ''
    }
    $text = [System.IO.File]::ReadAllText($path)
    $match = [regex]::Match($text, '"sdk"\s*:\s*\{[^}]*"version"\s*:\s*"([^"]*)"')
    if (-not $match.Success) {
        return New-LtResult 'global.json' 'FAIL' ('Source/global.json has no sdk.version value. Set sdk.version to a ' +
            $Derivation.SdkLine + '.x SDK.') ''
    }
    $actual = $match.Groups[1].Value
    $versionMatch = [regex]::Match($actual, '^([0-9]+)\.([0-9]+)([.-].*)?$')
    if (-not $versionMatch.Success) {
        return New-LtResult 'global.json' 'FAIL' ("Source/global.json sdk.version '" + $actual +
            "' is not a parsable version (expected <major>.<minor>.<patch>). Set it to a " + $Derivation.SdkLine +
            '.x SDK.') ''
    }
    $actualLine = [string][int]$versionMatch.Groups[1].Value + '.' + [string][int]$versionMatch.Groups[2].Value
    $value = $actual + ' (line ' + $actualLine + ')'
    if ($actualLine -ne $Derivation.SdkLine) {
        $firstSource = [string](@($Derivation.HighestSources)[0])
        $message = 'DRIFT: highest target framework is ' + $Derivation.HighestTfm + ' (SDK line ' + $Derivation.SdkLine +
            ', declared in ' + $firstSource + '), but Source/global.json sdk.version is ' + $actual +
            ' (line ' + $actualLine + '). Update sdk.version in Source/global.json to a ' + $Derivation.SdkLine +
            '.x SDK, or correct the TargetFrameworks declaration.'
        return New-LtResult 'global.json' 'FAIL' $message $value
    }
    return New-LtResult 'global.json' 'PASS' '' ($value + ' - OK')
}

#endregion

#region Docker process helpers

# Returns the resolved path of the docker executable, or $null when the CLI is not on PATH.
function Get-LtDockerPath {
    $command = Get-Command -Name 'docker' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -eq $command) {
        return $null
    }
    return [string]$command.Path
}

# Quotes one argument using the Windows CommandLineToArgvW rules (Windows PowerShell 5.1 has no ProcessStartInfo.ArgumentList).
function ConvertTo-LtQuotedArgument {
    param([string]$Argument)

    if (($Argument.Length -gt 0) -and ($Argument.IndexOfAny([char[]]@(' ', "`t", "`n", "`v", '"')) -lt 0)) {
        return $Argument
    }
    $builder = New-Object System.Text.StringBuilder
    [void]$builder.Append([char]'"')
    $backslashes = 0
    foreach ($character in $Argument.ToCharArray()) {
        if ($character -eq [char]'\') {
            $backslashes++
            continue
        }
        if ($character -eq [char]'"') {
            [void]$builder.Append([char]'\', ($backslashes * 2) + 1)
            [void]$builder.Append([char]'"')
            $backslashes = 0
            continue
        }
        if ($backslashes -gt 0) {
            [void]$builder.Append([char]'\', $backslashes)
            $backslashes = 0
        }
        [void]$builder.Append($character)
    }
    if ($backslashes -gt 0) {
        [void]$builder.Append([char]'\', $backslashes * 2)
    }
    [void]$builder.Append([char]'"')
    return $builder.ToString()
}

function New-LtDockerStartInfo {
    param([string]$DockerPath, [string[]]$Arguments, [bool]$Capture)

    $quoted = @($Arguments | ForEach-Object { ConvertTo-LtQuotedArgument -Argument $_ })
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $DockerPath
    $startInfo.Arguments = $quoted -join ' '
    $startInfo.UseShellExecute = $false
    if ($Capture) {
        $startInfo.RedirectStandardOutput = $true
        $startInfo.RedirectStandardError = $true
        $startInfo.CreateNoWindow = $true
    }
    return $startInfo
}

# Runs docker with stdout and stderr captured. Returns Started, Error (when it could not start), StdOut, StdErr, ExitCode.
function Invoke-LtDockerCapture {
    param([string[]]$Arguments)

    $result = [pscustomobject]@{ Started = $false; Error = ''; StdOut = ''; StdErr = ''; ExitCode = 0 }
    $dockerPath = Get-LtDockerPath
    if ($null -eq $dockerPath) {
        $result.Error = 'Docker CLI not found on PATH.'
        return $result
    }
    $startInfo = New-LtDockerStartInfo -DockerPath $dockerPath -Arguments $Arguments -Capture $true
    try {
        $process = [System.Diagnostics.Process]::Start($startInfo)
        try {
            $outTask = $process.StandardOutput.ReadToEndAsync()
            $errTask = $process.StandardError.ReadToEndAsync()
            $process.WaitForExit()
            $result.StdOut = $outTask.Result
            $result.StdErr = $errTask.Result
            $result.ExitCode = $process.ExitCode
            $result.Started = $true
        }
        finally {
            $process.Dispose()
        }
    }
    catch {
        $result.Error = "Cannot run the Docker CLI '" + $dockerPath + "': " + $_.Exception.Message
    }
    return $result
}

# Runs docker with the console inherited (output appears live and is not captured). Returns only the exit code;
# 127 when docker cannot be started (the reason is written to stderr).
function Invoke-LtDocker {
    param([string[]]$Arguments)

    $dockerPath = Get-LtDockerPath
    if ($null -eq $dockerPath) {
        Write-LtErr 'linuxtest: error: Docker CLI not found on PATH.'
        return 127
    }
    $startInfo = New-LtDockerStartInfo -DockerPath $dockerPath -Arguments $Arguments -Capture $false
    try {
        $process = [System.Diagnostics.Process]::Start($startInfo)
        try {
            $process.WaitForExit()
            return [int]$process.ExitCode
        }
        finally {
            $process.Dispose()
        }
    }
    catch {
        Write-LtErr ("linuxtest: error: Cannot run the Docker CLI '" + $dockerPath + "': " + $_.Exception.Message)
        return 127
    }
}

#endregion

#region Guard checks (Docker and results directory)

function Test-LtDockerPreflight {
    $capture = Invoke-LtDockerCapture -Arguments @('info', '--format', '{{.OSType}}|{{.ServerVersion}}')
    if (-not $capture.Started) {
        return New-LtResult 'Docker' 'FAIL' $capture.Error ''
    }
    $stdout = $capture.StdOut
    $stderr = $capture.StdErr
    $exitCode = $capture.ExitCode

    $errorLine = ''
    foreach ($line in ($stderr -split "\r?\n")) {
        if ($line.Trim().Length -gt 0) {
            $errorLine = $line.Trim()
            break
        }
    }
    $outputLine = ''
    foreach ($line in ($stdout -split "\r?\n")) {
        if ($line.Trim().Length -gt 0) {
            $outputLine = $line.Trim()
            break
        }
    }

    $separator = $outputLine.IndexOf('|')
    if (($exitCode -ne 0) -or ($outputLine.Length -eq 0) -or ($separator -lt 0)) {
        $message = 'Cannot reach the Docker daemon'
        if ($errorLine.Length -gt 0) {
            $message += ': ' + $errorLine.TrimEnd('.')
        }
        $message += '. Start Docker Desktop or the Docker service.'
        return New-LtResult 'Docker' 'FAIL' $message ''
    }

    $osType = $outputLine.Substring(0, $separator).Trim()
    $serverVersion = $outputLine.Substring($separator + 1).Trim()
    if ($osType.ToLowerInvariant() -ne 'linux') {
        return New-LtResult 'Docker' 'FAIL' ('Docker is not in Linux containers mode (OSType=' + $osType +
            '). Switch Docker to Linux containers.') ''
    }
    return New-LtResult 'Docker' 'PASS' '' ('OK - Linux containers, server ' + $serverVersion)
}

function Test-LtResultsDirectory {
    param([string]$Path)

    $probeDirectory = $null
    $willCreate = $false
    if ($Path.IndexOfAny([char[]]@(',', '"')) -ge 0) {
        return New-LtResult 'Results directory' 'FAIL' ("the path contains ',' or '""', " +
            'which cannot be used in a Docker --mount value.') $Path
    }
    if ([System.IO.File]::Exists($Path)) {
        return New-LtResult 'Results directory' 'FAIL' 'the path exists and is a file, not a directory.' $Path
    }
    if ([System.IO.Directory]::Exists($Path)) {
        $probeDirectory = $Path
    }
    else {
        $willCreate = $true
        $ancestor = [System.IO.Path]::GetDirectoryName($Path)
        while (($null -ne $ancestor) -and (-not [System.IO.Directory]::Exists($ancestor)) -and
            (-not [System.IO.File]::Exists($ancestor))) {
            $ancestor = [System.IO.Path]::GetDirectoryName($ancestor)
        }
        if ($null -eq $ancestor) {
            return New-LtResult 'Results directory' 'FAIL' 'no existing parent directory was found for the path.' $Path
        }
        if (-not [System.IO.Directory]::Exists($ancestor)) {
            return New-LtResult 'Results directory' 'FAIL' ("cannot create the results directory because '" + $ancestor +
                "' is not a directory.") $Path
        }
        $probeDirectory = $ancestor
    }

    $probeFile = Join-Path $probeDirectory ('.linuxtest-probe-' + [guid]::NewGuid().ToString('N'))
    $writable = $true
    try {
        [System.IO.File]::Create($probeFile).Dispose()
    }
    catch {
        $writable = $false
    }
    finally {
        if ([System.IO.File]::Exists($probeFile)) {
            [System.IO.File]::Delete($probeFile)
        }
    }
    if (-not $writable) {
        return New-LtResult 'Results directory' 'FAIL' ("'" + $probeDirectory + "' is not writable.") $Path
    }
    if ($willCreate) {
        return New-LtResult 'Results directory' 'PASS' '' ($Path + ' - OK (will be created)')
    }
    return New-LtResult 'Results directory' 'PASS' '' ($Path + ' - OK')
}

#endregion

#region Modes

function Format-LtTfmList {
    param([string[]]$Tfms)
    return ($Tfms -join ', ')
}

function Invoke-LtCheck {
    param([string]$SourceRoot, [string]$ResultsDir)

    $problems = 0
    Write-LtOut 'linuxtest check'
    Write-LtReportLine 'Source root' $SourceRoot

    $layout = Test-LtLayout -SourceRoot $SourceRoot
    if ($layout.Status -eq 'FAIL') {
        Write-LtReportLine 'Layout' (Get-LtResultText $layout)
        $problems++
    }

    $derivation = Get-LtDerivation -SourceRoot $SourceRoot

    if ($derivation.Failure -eq 'NoTfms') {
        Write-LtReportLine 'Highest TFM' ('FAIL: ' + (Get-LtNoTfmsMessage))
        Write-LtReportLine 'SDK line' 'SKIPPED (no TFMs)'
        Write-LtReportLine 'Test TFMs' 'SKIPPED (no TFMs)'
        Write-LtReportLine 'Runtime channels' 'SKIPPED (no TFMs)'
        $problems++
    }
    else {
        Write-LtReportLine 'Highest TFM' ($derivation.HighestTfm + ' (declared in: ' + ((@($derivation.HighestSources) -join ', ')) + ')')
        Write-LtReportLine 'SDK line' $derivation.SdkLine
        if ($derivation.Failure -eq 'NoTestTfms') {
            Write-LtReportLine 'Test TFMs' ('FAIL: ' + (Get-LtNoTestTfmsMessage))
            Write-LtReportLine 'Runtime channels' 'SKIPPED (no test TFMs)'
            $problems++
        }
        else {
            Write-LtReportLine 'Test TFMs' (Format-LtTfmList @($derivation.TestTfms))
            $channelText = $derivation.RuntimeChannels
            if ($channelText.Length -eq 0) {
                $channelText = '(none)'
            }
            Write-LtReportLine 'Runtime channels' $channelText
        }
    }

    if (@($derivation.IgnoredTfms).Count -gt 0) {
        Write-LtReportLine 'Ignored TFMs' (Format-LtTfmList @($derivation.IgnoredTfms))
    }
    else {
        Write-LtReportLine 'Ignored TFMs' '(none)'
    }

    if ($derivation.Failure -eq 'NoTfms') {
        Write-LtReportLine 'global.json SDK' 'SKIPPED (no TFMs)'
        Write-LtReportLine 'Docker build args' 'SKIPPED (no TFMs)'
    }
    elseif ($derivation.Failure -eq 'NoTestTfms') {
        Write-LtReportLine 'global.json SDK' 'SKIPPED (no test TFMs)'
        Write-LtReportLine 'Docker build args' 'SKIPPED (no test TFMs)'
    }
    else {
        $drift = Test-LtGlobalJson -SourceRoot $SourceRoot -Derivation $derivation
        Write-LtReportLine 'global.json SDK' (Get-LtResultText $drift)
        if ($drift.Status -eq 'FAIL') {
            $problems++
        }
        Write-LtReportLine 'Docker build args' ((Get-LtDockerBuildArgs -Derivation $derivation) -join ' ')
    }

    $docker = Test-LtDockerPreflight
    Write-LtReportLine 'Docker' (Get-LtResultText $docker)
    if ($docker.Status -eq 'FAIL') {
        $problems++
    }

    $resultsPath = Resolve-LtResultsDirectory -ResultsDir $ResultsDir -SourceRoot $SourceRoot
    $results = Test-LtResultsDirectory -Path $resultsPath
    Write-LtReportLine 'Results directory' (Get-LtResultText $results)
    if ($results.Status -eq 'FAIL') {
        $problems++
    }

    foreach ($warning in @($derivation.Warnings)) {
        if (-not [string]::IsNullOrEmpty($warning)) {
            Write-LtOut $warning
        }
    }
    $directoryWarning = Get-LtResultsDirectoryWarning -ResultsPath $resultsPath -SourceRoot $SourceRoot
    if ($directoryWarning.Length -gt 0) {
        Write-LtOut $directoryWarning
    }

    if ($problems -eq 0) {
        Write-LtOut 'linuxtest: PASS (check)'
        return 0
    }
    Write-LtOut ('linuxtest: FAIL (check) - ' + $problems + ' problem(s)')
    return 2
}

# Returns the warning text when the results directory is inside the Source build context and no path segment below
# Source is excluded by Source/.dockerignore; otherwise an empty string. Used by check, unit, and all.
function Get-LtResultsDirectoryWarning {
    param([string]$ResultsPath, [string]$SourceRoot)

    $separators = [char[]]@([char]'\', [char]'/')
    $prefix = $SourceRoot.TrimEnd($separators)
    $inside = $false
    $relative = ''
    if ($ResultsPath.Equals($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        $inside = $true
    }
    elseif (($ResultsPath.Length -gt ($prefix.Length + 1)) -and
        $ResultsPath.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase) -and
        ($separators -contains $ResultsPath[$prefix.Length])) {
        $inside = $true
        $relative = $ResultsPath.Substring($prefix.Length + 1)
    }
    if (-not $inside) {
        return ''
    }
    foreach ($segment in $relative.Split($separators)) {
        if ($script:LtDockerIgnoredNames -ccontains $segment) {
            return ''
        }
    }
    return ("WARNING: results directory '" + $ResultsPath + "' is inside the Source build context and is not excluded by " +
        'Source/.dockerignore; it will be sent to Docker on every build and will invalidate the image cache layers ' +
        'after the source copy. Use the default location or a path outside Source.')
}

function Write-LtFailSummary {
    param([string]$Mode, [string]$Reason, [string]$ResultsPath)

    $text = 'linuxtest: FAIL (' + $Mode + ') - ' + $Reason
    if (-not [string]::IsNullOrEmpty($ResultsPath)) {
        $text += ' - results: ' + $ResultsPath
    }
    Write-LtOut $text
}

# Shared guard sequence for the run modes: layout, derivation, global.json drift, Docker preflight, and results
# directory preflight, fail-fast. Prints the run header (and the failing labeled line on failure). Returns Ok, Reason,
# Derivation, and ResultsPath.
function Invoke-LtGuardSequence {
    param([string]$Mode, [string]$SourceRoot, [string]$ResultsDir)

    $outcome = [pscustomobject]@{ Ok = $false; Reason = ''; Derivation = $null; ResultsPath = '' }
    Write-LtOut ('linuxtest ' + $Mode)
    Write-LtReportLine 'Source root' $SourceRoot

    $layout = Test-LtLayout -SourceRoot $SourceRoot
    if ($layout.Status -eq 'FAIL') {
        Write-LtReportLine 'Layout' (Get-LtResultText $layout)
        $outcome.Reason = 'layout check failed'
        return $outcome
    }

    $derivation = Get-LtDerivation -SourceRoot $SourceRoot
    if ($derivation.Failure -eq 'NoTfms') {
        Write-LtReportLine 'Highest TFM' ('FAIL: ' + (Get-LtNoTfmsMessage))
        $outcome.Reason = 'no target frameworks found'
        return $outcome
    }
    Write-LtReportLine 'Highest TFM' ($derivation.HighestTfm + ' (declared in: ' + ((@($derivation.HighestSources) -join ', ')) + ')')
    Write-LtReportLine 'SDK line' $derivation.SdkLine
    if ($derivation.Failure -eq 'NoTestTfms') {
        Write-LtReportLine 'Test TFMs' ('FAIL: ' + (Get-LtNoTestTfmsMessage))
        $outcome.Reason = 'no test target frameworks found'
        return $outcome
    }
    Write-LtReportLine 'Test TFMs' (Format-LtTfmList @($derivation.TestTfms))
    $channelText = $derivation.RuntimeChannels
    if ($channelText.Length -eq 0) {
        $channelText = '(none)'
    }
    Write-LtReportLine 'Runtime channels' $channelText

    $drift = Test-LtGlobalJson -SourceRoot $SourceRoot -Derivation $derivation
    if ($drift.Status -eq 'FAIL') {
        Write-LtReportLine 'global.json SDK' (Get-LtResultText $drift)
        $outcome.Reason = 'global.json check failed'
        return $outcome
    }

    $docker = Test-LtDockerPreflight
    if ($docker.Status -eq 'FAIL') {
        Write-LtReportLine 'Docker' (Get-LtResultText $docker)
        $outcome.Reason = 'Docker preflight failed'
        return $outcome
    }

    $resultsPath = Resolve-LtResultsDirectory -ResultsDir $ResultsDir -SourceRoot $SourceRoot
    $results = Test-LtResultsDirectory -Path $resultsPath
    if ($results.Status -eq 'FAIL') {
        Write-LtReportLine 'Results directory' (Get-LtResultText $results)
        $outcome.Reason = 'results directory check failed'
        return $outcome
    }

    Write-LtReportLine 'Image' $script:LtImageName
    Write-LtReportLine 'NuGet volume' $script:LtNugetVolumeName
    Write-LtReportLine 'Results directory' $resultsPath
    foreach ($warning in @($derivation.Warnings)) {
        if (-not [string]::IsNullOrEmpty($warning)) {
            Write-LtOut $warning
        }
    }
    $directoryWarning = Get-LtResultsDirectoryWarning -ResultsPath $resultsPath -SourceRoot $SourceRoot
    if ($directoryWarning.Length -gt 0) {
        Write-LtOut $directoryWarning
    }

    $outcome.Ok = $true
    $outcome.Derivation = $derivation
    $outcome.ResultsPath = $resultsPath
    return $outcome
}

# Returns derived test TFMs in numeric ascending order for unconstrained execution.
function Get-LtExecutionTestTfms {
    param([object]$Derivation)

    return @(@($Derivation.TestTfms) | Sort-Object -Property @{ Expression = {
                $token = [string]$_
                if ($token.StartsWith('net', [System.StringComparison]::OrdinalIgnoreCase)) {
                    $token = $token.Substring(3)
                }
                [version]$token
            } })
}

# Validates a -Tfm value against the derived test target frameworks. Returns Ok, Normalized, and Reason.
function Test-LtTfmFilter {
    param([string]$Value, [string[]]$TestTfms)

    $result = [pscustomobject]@{ Ok = $false; Normalized = ''; Reason = '' }
    if ($Value -ieq 'net481') {
        $result.Reason = "unknown test target framework '" + $Value + "'"
        return $result
    }
    $match = [regex]::Match($Value, '^net([0-9]+)\.([0-9]+)$', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    if (-not $match.Success) {
        $result.Reason = "invalid target framework filter '" + $Value + "'"
        return $result
    }
    $normalized = 'net' + [string][int]$match.Groups[1].Value + '.' + [string][int]$match.Groups[2].Value
    $found = $false
    foreach ($candidate in @($TestTfms)) {
        if ([string]$candidate -ceq $normalized) {
            $found = $true
            break
        }
    }
    if (-not $found) {
        $result.Reason = "unknown test target framework '" + $Value + "'"
        return $result
    }
    $result.Ok = $true
    $result.Normalized = $normalized
    return $result
}

# Shared prepare sequence of the run modes: guard sequence, TFM filter validation, results directory creation,
# one image build, and one in-image assertion. Prints the FAIL summary itself when a step fails.
# Returns Ok, ResultsPath, Derivation, and NormalizedTfm.
function Invoke-LtPrepare {
    param(
        [string]$Mode,
        [string]$SourceRoot,
        [string]$ResultsDir,
        [string]$FailPrefix,
        [string]$Tfm,
        [bool]$TfmSpecified)

    if ($null -eq $FailPrefix) {
        $FailPrefix = ''
    }
    if ($null -eq $Tfm) {
        $Tfm = ''
    }
    $outcome = [pscustomobject]@{ Ok = $false; ResultsPath = ''; Derivation = $null; NormalizedTfm = '' }
    $guard = Invoke-LtGuardSequence -Mode $Mode -SourceRoot $SourceRoot -ResultsDir $ResultsDir
    if (-not $guard.Ok) {
        Write-LtFailSummary -Mode $Mode -Reason ($FailPrefix + $guard.Reason) -ResultsPath ''
        return $outcome
    }
    $resultsPath = $guard.ResultsPath

    if ($TfmSpecified) {
        $tfmCheck = Test-LtTfmFilter -Value $Tfm -TestTfms @($guard.Derivation.TestTfms)
        if (-not $tfmCheck.Ok) {
            Write-LtFailSummary -Mode $Mode -Reason ($FailPrefix + $tfmCheck.Reason) -ResultsPath ''
            return $outcome
        }
        $outcome.NormalizedTfm = $tfmCheck.Normalized
    }

    try {
        [void][System.IO.Directory]::CreateDirectory($resultsPath)
    }
    catch {
        Write-LtErr ('linuxtest: error: ' + $_.Exception.Message)
        Write-LtFailSummary -Mode $Mode -Reason ($FailPrefix + 'could not create the results directory') -ResultsPath ''
        return $outcome
    }

    Write-LtOut ("linuxtest: building image '" + $script:LtImageName + "' ...")
    $buildArguments = @('build') + (Get-LtDockerBuildArgs -Derivation $guard.Derivation) +
        @('-t', $script:LtImageName, '-f', (Join-Path $SourceRoot 'linuxtest.dockerfile'), $SourceRoot)
    $exitCode = Invoke-LtDocker -Arguments $buildArguments
    if ($exitCode -ne 0) {
        Write-LtFailSummary -Mode $Mode -Reason ($FailPrefix + 'image build failed (docker build exit code ' +
            $exitCode + ')') -ResultsPath $resultsPath
        return $outcome
    }

    Write-LtOut 'linuxtest: verifying image SDK and runtimes ...'
    $assertArguments = @('run', '--rm') + (Get-LtDockerAssertArgs -Derivation $guard.Derivation) +
        @($script:LtImageName, 'bash', '/app/linuxtest-assert.sh')
    $exitCode = Invoke-LtDocker -Arguments $assertArguments
    if ($exitCode -ne 0) {
        Write-LtFailSummary -Mode $Mode -Reason ($FailPrefix + 'image assertion failed') -ResultsPath $resultsPath
        return $outcome
    }

    $outcome.Ok = $true
    $outcome.ResultsPath = $resultsPath
    $outcome.Derivation = $guard.Derivation
    return $outcome
}

function Get-LtResultFiles {
    param([string]$ResultsPath)

    if (-not [System.IO.Directory]::Exists($ResultsPath)) {
        return @()
    }
    return @([System.IO.Directory]::GetFiles($ResultsPath) | Where-Object {
            ([System.IO.Path]::GetFileName($_)).EndsWith($script:LtResultFilePattern,
                [System.StringComparison]::OrdinalIgnoreCase)
        })
}

function Test-LtFileIdentifiesProject {
    param([string]$FileName, [string]$ProjectName)

    return $FileName.IndexOf($ProjectName, [System.StringComparison]::OrdinalIgnoreCase) -ge 0
}

function Test-LtFileIdentifiesTfm {
    param([string]$FileName, [string]$Tfm)

    if ($FileName.IndexOf($Tfm, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
        return $true
    }
    $match = [regex]::Match($Tfm, '^net([0-9]+)\.([0-9]+)$', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    if (-not $match.Success) {
        return $false
    }
    $token = 'NETCoreApp' + [string][int]$match.Groups[1].Value + [string][int]$match.Groups[2].Value
    return $FileName.IndexOf($token, [System.StringComparison]::OrdinalIgnoreCase) -ge 0
}

function Test-LtResultFileShowsExecutedTests {
    param([string]$Path)

    try {
        $text = [System.IO.File]::ReadAllText($Path)
    }
    catch {
        return $false
    }
    return [regex]::IsMatch($text, 'result\s*=\s*["''](Pass|Fail)["'']',
        [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
}

# After a TFM command exits 0, require result files that identify each of the five unit projects for that TFM and
# show executed tests. Returns Ok, Reason, and ResultFiles (count of matching files for the TFM PASS line).
function Test-LtTfmResultEvidence {
    param([string]$ResultsPath, [string]$Tfm)

    $outcome = [pscustomobject]@{ Ok = $false; Reason = ''; ResultFiles = 0 }
    $resultFiles = @(Get-LtResultFiles -ResultsPath $ResultsPath)
    if ($resultFiles.Count -eq 0) {
        $outcome.Reason = 'no test result files were produced'
        return $outcome
    }

    $tfmFiles = @($resultFiles | Where-Object {
            Test-LtFileIdentifiesTfm -FileName ([System.IO.Path]::GetFileName($_)) -Tfm $Tfm
        })
    if ($tfmFiles.Count -eq 0) {
        $outcome.Reason = 'result files did not show executed tests'
        return $outcome
    }

    foreach ($project in $script:LtUnitProjects) {
        $matches = @($tfmFiles | Where-Object {
                $name = [System.IO.Path]::GetFileName($_)
                (Test-LtFileIdentifiesProject -FileName $name -ProjectName $project) -and
                    (Test-LtFileIdentifiesTfm -FileName $name -Tfm $Tfm)
            })
        if ($matches.Count -eq 0) {
            $outcome.Reason = 'result files did not show executed tests'
            return $outcome
        }
        $executed = $false
        foreach ($match in $matches) {
            if (Test-LtResultFileShowsExecutedTests -Path $match) {
                $executed = $true
                break
            }
        }
        if (-not $executed) {
            $outcome.Reason = 'result files did not show executed tests'
            return $outcome
        }
    }

    $outcome.Ok = $true
    $outcome.ResultFiles = $tfmFiles.Count
    return $outcome
}

# Filtered unconstrained evidence after exit 0. Does not require the five-project unfiltered set.
function Test-LtFilteredUnconstrainedEvidence {
    param([string]$ResultsPath, [string]$Tfm)

    $outcome = [pscustomobject]@{ Ok = $false; Reason = ''; ResultFiles = 0 }
    $resultFiles = @(Get-LtResultFiles -ResultsPath $ResultsPath)
    if ($resultFiles.Count -eq 0) {
        $outcome.Reason = 'no test result files were produced'
        return $outcome
    }

    $tfmFiles = @($resultFiles | Where-Object {
            Test-LtFileIdentifiesTfm -FileName ([System.IO.Path]::GetFileName($_)) -Tfm $Tfm
        })
    $filesToInspect = $tfmFiles
    if ($filesToInspect.Count -eq 0) {
        $filesToInspect = $resultFiles
    }

    $outcome.Ok = $true
    $outcome.ResultFiles = $filesToInspect.Count
    return $outcome
}

# Returns $true when this PowerShell process is running on Windows, where Docker Desktop presents bind-mounted
# results to the Windows user and Unix ownership is not applied.
function Test-LtWindowsHost {
    return ($env:OS -eq 'Windows_NT')
}

# Returns $true when the file name ends with the Cobertura coverage suffix.
function Test-LtCoverageFileName {
    param([string]$Name)
    return $Name.EndsWith($script:LtCoverageFileSuffix, [System.StringComparison]::OrdinalIgnoreCase)
}

# Returns $true when the path is the wall-clock results folder or a file under it.
function Test-LtPathUnderWallClockResults {
    param([string]$ResultsPath, [string]$CandidatePath)

    $wallClockRoot = [System.IO.Path]::GetFullPath((Join-Path $ResultsPath $script:LtWallClockDirectoryName))
    $full = [System.IO.Path]::GetFullPath($CandidatePath)
    if ($full.Equals($wallClockRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }
    $prefix = $wallClockRoot.TrimEnd([char]'\', [char]'/') + [System.IO.Path]::DirectorySeparatorChar
    $altPrefix = $wallClockRoot.TrimEnd([char]'\', [char]'/') + [char]'/'
    if ($full.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }
    return $full.StartsWith($altPrefix, [System.StringComparison]::OrdinalIgnoreCase)
}

# Removes prior Cobertura artifacts so the coverage evidence check refers to this run. Leaves unit XML,
# wall-clock/, and the results directory itself.
function Remove-LtPriorCoverageArtifacts {
    param([string]$ResultsPath)

    if (-not [System.IO.Directory]::Exists($ResultsPath)) {
        return
    }
    foreach ($file in [System.IO.Directory]::GetFiles($ResultsPath)) {
        if (Test-LtCoverageFileName -Name ([System.IO.Path]::GetFileName($file))) {
            [System.IO.File]::Delete($file)
        }
    }
    foreach ($directory in [System.IO.Directory]::GetDirectories($ResultsPath)) {
        $directoryName = [System.IO.Path]::GetFileName($directory)
        if ($directoryName.Equals($script:LtWallClockDirectoryName, [System.StringComparison]::OrdinalIgnoreCase)) {
            continue
        }
        $containsCoverage = $false
        foreach ($nested in [System.IO.Directory]::GetFiles($directory, '*' + $script:LtCoverageFileSuffix,
            [System.IO.SearchOption]::AllDirectories)) {
            if (Test-LtCoverageFileName -Name ([System.IO.Path]::GetFileName($nested))) {
                $containsCoverage = $true
                break
            }
        }
        if ($containsCoverage) {
            [System.IO.Directory]::Delete($directory, $true)
        }
    }
}

# Returns Cobertura files under the results tree, excluding anything under wall-clock/.
function Get-LtCoverageFiles {
    param([string]$ResultsPath)

    $found = New-Object System.Collections.Generic.List[string]
    if (-not [System.IO.Directory]::Exists($ResultsPath)) {
        return @()
    }
    foreach ($file in [System.IO.Directory]::GetFiles($ResultsPath, '*' + $script:LtCoverageFileSuffix,
        [System.IO.SearchOption]::AllDirectories)) {
        if (-not (Test-LtCoverageFileName -Name ([System.IO.Path]::GetFileName($file)))) {
            continue
        }
        if (Test-LtPathUnderWallClockResults -ResultsPath $ResultsPath -CandidatePath $file) {
            continue
        }
        $found.Add($file)
    }
    return $found.ToArray()
}

# Returns $true when a filtered unconstrained run executed at least one test.
function Test-LtFilteredUnconstrainedExecutedTests {
    param([string]$ResultsPath, [string]$Tfm)

    $resultFiles = @(Get-LtResultFiles -ResultsPath $ResultsPath)
    $tfmFiles = @($resultFiles | Where-Object {
            Test-LtFileIdentifiesTfm -FileName ([System.IO.Path]::GetFileName($_)) -Tfm $Tfm
        })
    $filesToInspect = $tfmFiles
    if ($filesToInspect.Count -eq 0) {
        $filesToInspect = $resultFiles
    }
    foreach ($file in $filesToInspect) {
        if (Test-LtResultFileShowsExecutedTests -Path $file) {
            return $true
        }
    }
    return $false
}

# Applies host-friendly ownership of the bind-mounted results tree. Windows hosts skip the chown helper.
# Returns $true when ownership is usable (or skipped on Windows); otherwise $false.
function Invoke-LtResultsOwnership {
    param([string]$ResultsPath)

    if (Test-LtWindowsHost) {
        return $true
    }
    $uidText = ''
    $gidText = ''
    try {
        $uidText = [string](& id -u)
        $gidText = [string](& id -g)
    }
    catch {
        return $false
    }
    $uidText = $uidText.Trim()
    $gidText = $gidText.Trim()
    if (($uidText -notmatch '^[0-9]+$') -or ($gidText -notmatch '^[0-9]+$')) {
        return $false
    }
    $chownArguments = @(
        'run', '--rm',
        '--mount', ('type=bind,source=' + $ResultsPath + ',target=' + $script:LtContainerResultsPath),
        '-e', ('LINUXTEST_HOST_UID=' + $uidText),
        '-e', ('LINUXTEST_HOST_GID=' + $gidText),
        $script:LtImageName, 'bash', $script:LtContainerChownHelperPath)
    $exitCode = Invoke-LtDocker -Arguments $chownArguments
    return ($exitCode -eq 0)
}

# Applies results ownership after a segment outcome is known. A passing segment becomes ERROR when ownership fails;
# a failed or errored segment keeps its status and prints a warning.
function Update-LtSegmentOwnership {
    param([object]$Segment, [string]$ResultsPath)

    if (Invoke-LtResultsOwnership -ResultsPath $ResultsPath) {
        return
    }
    if ($Segment.Status -eq 'PASS') {
        $Segment.Status = 'ERROR'
        $Segment.Reason = 'could not set results ownership'
        return
    }
    Write-LtOut 'linuxtest: warning: could not set results ownership'
}

# Runs unconstrained unit tests for one TFM. Returns Status (PASS, FAIL, or ERROR), Reason, ResultFiles, and ExitCode.
function Invoke-LtUnconstrainedTfm {
    param(
        [string]$ResultsPath,
        [string]$Tfm,
        [string]$SourceRoot,
        [string]$TestFilter,
        [bool]$FilterSpecified,
        [bool]$AppendFramework,
        [bool]$Coverage)

    if ($null -eq $TestFilter) {
        $TestFilter = ''
    }
    $segment = [pscustomobject]@{ Status = 'PASS'; Reason = ''; ResultFiles = 0; ExitCode = 0 }
    if ($FilterSpecified) {
        if ($Coverage) {
            Write-LtOut ('linuxtest: running unit tests in the container (Release, ' + $Tfm + ', filter: ' +
                $TestFilter + ', coverage: Cobertura) ...')
        }
        else {
            Write-LtOut ('linuxtest: running unit tests in the container (Release, ' + $Tfm + ', filter: ' +
                $TestFilter + ') ...')
        }
    }
    elseif ($Coverage) {
        Write-LtOut ('linuxtest: running unit tests in the container (Release, ' + $Tfm + ', coverage: Cobertura) ...')
    }
    else {
        Write-LtOut ('linuxtest: running unit tests in the container (Release, ' + $Tfm + ') ...')
    }
    $readmePath = Join-Path ([System.IO.Path]::GetDirectoryName($SourceRoot)) 'README.md'
    # TZ=America/Chicago so SystemClock Local DST Advance Facts see US Central spring/fall transitions (C7 / VZ-148).
    $runArguments = @(
        'run', '--rm',
        '--mount', ('type=volume,source=' + $script:LtNugetVolumeName + ',target=' + $script:LtNugetPackagesPath),
        '-e', ('NUGET_PACKAGES=' + $script:LtNugetPackagesPath),
        '-e', 'TZ=America/Chicago',
        '--mount', ('type=bind,source=' + $ResultsPath + ',target=' + $script:LtContainerResultsPath),
        '--mount', ('type=bind,source=' + $readmePath + ',target=/README.md,readonly'),
        $script:LtImageName,
        'bash', '-c', 'ln -sfn /app /Source && exec "$@"', '--',
        'dotnet', 'test', $script:LtSolutionFileName, '-c', 'Release', '--no-build', '-f', $Tfm,
        '--logger', 'xunit;LogFileName={assembly}.{framework}.results.xml',
        '--results-directory', $script:LtContainerResultsPath)
    # -f and --framework are aliases. Supplying both is rejected by this SDK
    # ("Option '-f' expects a single argument but 2 were provided."). Keep -f so
    # framework selection cannot be omitted; the selected TFM is already passed via -f.
    if ($FilterSpecified) {
        $runArguments += @('--filter', $TestFilter)
    }
    if ($Coverage) {
        $runArguments += @('--collect', $script:LtCoverageCollectArgument)
    }
    $exitCode = Invoke-LtDocker -Arguments $runArguments
    $segment.ExitCode = $exitCode
    if (($exitCode -ge 125) -and ($exitCode -le 127)) {
        $segment.Status = 'ERROR'
        $segment.Reason = 'container could not run the test command (docker run exit code ' + $exitCode + ')'
        Update-LtSegmentOwnership -Segment $segment -ResultsPath $ResultsPath
        return $segment
    }
    if ($exitCode -ne 0) {
        if ($FilterSpecified) {
            $segment.Status = 'FAIL'
            $segment.Reason = 'tests failed (container exit code ' + $exitCode + ')'
            Update-LtSegmentOwnership -Segment $segment -ResultsPath $ResultsPath
            return $segment
        }
        $segment.Status = 'FAIL'
        $segment.Reason = 'tests failed (container exit code ' + $exitCode + ')'
        Update-LtSegmentOwnership -Segment $segment -ResultsPath $ResultsPath
        return $segment
    }

    if ($FilterSpecified) {
        $evidence = Test-LtFilteredUnconstrainedEvidence -ResultsPath $ResultsPath -Tfm $Tfm
    }
    else {
        $evidence = Test-LtTfmResultEvidence -ResultsPath $ResultsPath -Tfm $Tfm
    }
    if (-not $evidence.Ok) {
        $segment.Status = 'ERROR'
        $segment.Reason = $evidence.Reason
        Update-LtSegmentOwnership -Segment $segment -ResultsPath $ResultsPath
        return $segment
    }
    $segment.ResultFiles = $evidence.ResultFiles
    if ($Coverage) {
        $requireCoverage = $true
        if ($FilterSpecified -and -not (Test-LtFilteredUnconstrainedExecutedTests -ResultsPath $ResultsPath -Tfm $Tfm)) {
            $requireCoverage = $false
        }
        if ($requireCoverage) {
            $coverageFiles = @(Get-LtCoverageFiles -ResultsPath $ResultsPath)
            if ($coverageFiles.Count -eq 0) {
                $segment.Status = 'ERROR'
                $segment.Reason = 'no coverage files were produced'
                Update-LtSegmentOwnership -Segment $segment -ResultsPath $ResultsPath
                return $segment
            }
        }
    }
    Update-LtSegmentOwnership -Segment $segment -ResultsPath $ResultsPath
    return $segment
}

function Get-LtJoinedNames {
    param([object[]]$Names)
    return ((@($Names) | ForEach-Object { [string]$_ }) -join ', ')
}

# Runs every selected unconstrained Linux TFM and continues after a TFM failure. Does not print the final summary.
function Invoke-LtUnconstrainedSegments {
    param(
        [string]$ResultsPath,
        [object]$Derivation,
        [string]$SourceRoot,
        [string]$NormalizedTfm,
        [string]$TestFilter,
        [bool]$FilterSpecified,
        [bool]$AppendFramework,
        [bool]$Coverage)

    if ($null -eq $NormalizedTfm) {
        $NormalizedTfm = ''
    }
    if ([string]::IsNullOrEmpty($NormalizedTfm)) {
        $tfms = @(Get-LtExecutionTestTfms -Derivation $Derivation)
    }
    else {
        $tfms = @($NormalizedTfm)
    }
    if ($Coverage) {
        Remove-LtPriorCoverageArtifacts -ResultsPath $ResultsPath
    }
    $outcomes = New-Object System.Collections.Generic.List[object]
    foreach ($tfm in $tfms) {
        $segment = Invoke-LtUnconstrainedTfm -ResultsPath $ResultsPath -Tfm $tfm -SourceRoot $SourceRoot `
            -TestFilter $TestFilter -FilterSpecified $FilterSpecified -AppendFramework $AppendFramework `
            -Coverage $Coverage
        if ($segment.Status -eq 'PASS') {
            Write-LtOut ('linuxtest: ' + $tfm + ' - PASS (' + $segment.ResultFiles + ' result file(s))')
        }
        else {
            Write-LtOut ('linuxtest: ' + $tfm + ' - ' + $segment.Status + ' (' + $segment.Reason + ')')
        }
        $outcomes.Add([pscustomobject]@{
                Tfm      = [string]$tfm
                Status   = [string]$segment.Status
                Reason   = [string]$segment.Reason
                ExitCode = [int]$segment.ExitCode
            })
    }
    return [pscustomobject]@{
        Outcomes    = $outcomes.ToArray()
        Tfms        = $tfms
        ResultCount = @(Get-LtResultFiles -ResultsPath $ResultsPath).Count
    }
}

# Unconstrained runner shared by unit and all. Attempts every selected Linux TFM and continues after a TFM failure.
function Invoke-LtUnconstrainedRun {
    param(
        [string]$Mode,
        [string]$SourceRoot,
        [string]$ResultsDir,
        [string]$Tfm,
        [bool]$TfmSpecified,
        [string]$TestFilter,
        [bool]$FilterSpecified,
        [bool]$Coverage)

    $prepared = Invoke-LtPrepare -Mode $Mode -SourceRoot $SourceRoot -ResultsDir $ResultsDir -Tfm $Tfm `
        -TfmSpecified $TfmSpecified
    if (-not $prepared.Ok) {
        return 2
    }
    $resultsPath = $prepared.ResultsPath

    Write-LtOut 'linuxtest: net481 skipped (Windows-only).'

    $run = Invoke-LtUnconstrainedSegments -ResultsPath $resultsPath -Derivation $prepared.Derivation `
        -SourceRoot $SourceRoot -NormalizedTfm $prepared.NormalizedTfm -TestFilter $TestFilter `
        -FilterSpecified $FilterSpecified -AppendFramework $TfmSpecified -Coverage $Coverage
    $outcomes = $run.Outcomes
    $tfms = @($run.Tfms)
    $failed = @($outcomes | Where-Object { $_.Status -eq 'FAIL' })
    $errored = @($outcomes | Where-Object { $_.Status -eq 'ERROR' })
    $passed = @($outcomes | Where-Object { $_.Status -eq 'PASS' })
    $resultCount = [int]$run.ResultCount

    if (($failed.Count -eq 0) -and ($errored.Count -eq 0)) {
        Write-LtOut ('linuxtest: PASS (' + $Mode + ') - results: ' + $resultsPath + ' (' + $resultCount +
            ' result file(s))')
        return 0
    }

    if ($errored.Count -gt 0) {
        $reason = Get-LtJoinedNames -Names @($errored | ForEach-Object { $_.Tfm })
        if ($failed.Count -gt 0) {
            $reason += '; tests failed: ' + (Get-LtJoinedNames -Names @($failed | ForEach-Object { $_.Tfm }))
        }
        Write-LtFailSummary -Mode $Mode -Reason $reason -ResultsPath $resultsPath
        return 2
    }

    $mixed = ($failed.Count -gt 0) -and (($passed.Count -gt 0) -or ($failed.Count -gt 1) -or ($Mode -eq 'all'))
    if (($Mode -eq 'unit') -and ($failed.Count -eq 1) -and ($passed.Count -eq 0 -or $tfms.Count -eq 1)) {
        Write-LtFailSummary -Mode $Mode -Reason $failed[0].Reason -ResultsPath $resultsPath
        return 1
    }
    if (($Mode -eq 'unit') -and ($failed.Count -eq 1) -and -not $mixed) {
        Write-LtFailSummary -Mode $Mode -Reason $failed[0].Reason -ResultsPath $resultsPath
        return 1
    }
    if (($Mode -eq 'unit') -and ($failed.Count -eq 1)) {
        Write-LtFailSummary -Mode $Mode -Reason $failed[0].Reason -ResultsPath $resultsPath
        return 1
    }
    if ($Mode -eq 'all') {
        if (($failed.Count -eq 1) -and ($passed.Count -eq 0) -and ($failed.Count -eq $outcomes.Count)) {
            Write-LtFailSummary -Mode $Mode -Reason $failed[0].Reason -ResultsPath $resultsPath
            return 1
        }
        Write-LtFailSummary -Mode $Mode -Reason ('tests failed: ' +
            (Get-LtJoinedNames -Names @($failed | ForEach-Object { $_.Tfm }))) -ResultsPath $resultsPath
        return 1
    }
    Write-LtFailSummary -Mode $Mode -Reason ('tests failed: ' +
        (Get-LtJoinedNames -Names @($failed | ForEach-Object { $_.Tfm }))) -ResultsPath $resultsPath
    return 1
}

function Get-LtWallClockResultFiles {
    param([string]$ResultsPath)

    $wallClockPath = Join-Path $ResultsPath $script:LtWallClockDirectoryName
    if (-not [System.IO.Directory]::Exists($wallClockPath)) {
        return @()
    }
    return @([System.IO.Directory]::GetFiles($wallClockPath) | Where-Object {
            ([System.IO.Path]::GetFileName($_)).EndsWith($script:LtResultFilePattern,
                [System.StringComparison]::OrdinalIgnoreCase)
        })
}

function Test-LtConstrainedProjectEvidence {
    param([string]$ResultsPath, [string]$ProjectName, [string]$Tfm)

    $expectedName = $ProjectName + '.' + $Tfm + $script:LtResultFilePattern
    $expectedPath = Join-Path (Join-Path $ResultsPath $script:LtWallClockDirectoryName) $expectedName
    if (-not [System.IO.File]::Exists($expectedPath)) {
        return 'no test result files were produced'
    }
    $fileName = [System.IO.Path]::GetFileName($expectedPath)
    if (-not ((Test-LtFileIdentifiesProject -FileName $fileName -ProjectName $ProjectName) -and
            (Test-LtFileIdentifiesTfm -FileName $fileName -Tfm $Tfm))) {
        return 'result files did not show executed tests'
    }
    if (-not (Test-LtResultFileShowsExecutedTests -Path $expectedPath)) {
        return 'result files did not show executed tests'
    }
    return ''
}

function Test-LtConstrainedResultEvidence {
    param([string]$ResultsPath, [string]$Tfm)

    $outcome = [pscustomobject]@{ Ok = $false; Reason = ''; ResultFiles = 0 }
    foreach ($project in $script:LtConstrainedProjects) {
        $reason = Test-LtConstrainedProjectEvidence -ResultsPath $ResultsPath -ProjectName $project -Tfm $Tfm
        if ($reason.Length -gt 0) {
            $outcome.Reason = $reason
            return $outcome
        }
    }
    $outcome.Ok = $true
    $outcome.ResultFiles = @(Get-LtWallClockResultFiles -ResultsPath $ResultsPath).Count
    return $outcome
}

function Test-LtFilteredConstrainedResultEvidence {
    param([string]$ResultsPath, [string]$Tfm)

    $outcome = [pscustomobject]@{ Ok = $false; Reason = ''; ResultFiles = 0 }
    foreach ($project in $script:LtConstrainedProjects) {
        $expectedName = $project + '.' + $Tfm + $script:LtResultFilePattern
        $expectedPath = Join-Path (Join-Path $ResultsPath $script:LtWallClockDirectoryName) $expectedName
        if (-not [System.IO.File]::Exists($expectedPath)) {
            $outcome.Reason = 'no test result files were produced'
            return $outcome
        }
    }
    $outcome.Ok = $true
    $outcome.ResultFiles = @(Get-LtWallClockResultFiles -ResultsPath $ResultsPath).Count
    return $outcome
}

function Test-LtDerivedTestTfm {
    param([object]$Derivation, [string]$Tfm)

    foreach ($candidate in @($Derivation.TestTfms)) {
        if ([string]$candidate -ieq $Tfm) {
            return $true
        }
    }
    return $false
}

# Runs the constrained wall-clock container after prepare. Returns Status, Reason, ResultFiles, and ExitCode.
function Invoke-LtConstrainedSegment {
    param(
        [string]$ResultsPath,
        [object]$Derivation,
        [string]$Tfm,
        [string]$TestFilter,
        [bool]$FilterSpecified)

    if ($null -eq $TestFilter) {
        $TestFilter = ''
    }
    $segment = [pscustomobject]@{ Status = 'PASS'; Reason = ''; ResultFiles = 0; ExitCode = 0 }
    if (-not (Test-LtDerivedTestTfm -Derivation $Derivation -Tfm $Tfm)) {
        $segment.Status = 'ERROR'
        $segment.Reason = "constrained target framework '" + $Tfm + "' is not a derived test target framework"
        return $segment
    }

    $wallClockPath = Join-Path $ResultsPath $script:LtWallClockDirectoryName
    try {
        [void][System.IO.Directory]::CreateDirectory($wallClockPath)
    }
    catch {
        Write-LtErr ('linuxtest: error: ' + $_.Exception.Message)
        $segment.Status = 'ERROR'
        $segment.Reason = 'constrained wall-clock runner failed'
        return $segment
    }

    if ($FilterSpecified) {
        Write-LtOut ('linuxtest: running constrained wall-clock tests in the container (Release, ' + $Tfm +
            ', one CPU, serialized xUnit, filter: ' + $TestFilter + ') ...')
    }
    else {
        Write-LtOut ('linuxtest: running constrained wall-clock tests in the container (Release, ' + $Tfm +
            ', one CPU, serialized xUnit) ...')
    }
    # TZ=America/Chicago so SystemClock Local DST Advance Facts see US Central spring/fall transitions (C7 / VZ-148).
    $runArguments = @(
        'run', '--rm',
        '--cpus=1',
        '-e', 'DOTNET_PROCESSOR_COUNT=1',
        '--mount', ('type=volume,source=' + $script:LtNugetVolumeName + ',target=' + $script:LtNugetPackagesPath),
        '-e', ('NUGET_PACKAGES=' + $script:LtNugetPackagesPath),
        '-e', 'TZ=America/Chicago',
        '--mount', ('type=bind,source=' + $ResultsPath + ',target=' + $script:LtContainerResultsPath),
        '-e', ('LINUXTEST_WALLCLOCK_TFM=' + $Tfm))
    if ($FilterSpecified) {
        $runArguments += @('-e', ('LINUXTEST_TEST_FILTER=' + $TestFilter))
    }
    $runArguments += @($script:LtImageName, 'bash', '/app/linuxtest-wallclock.sh')
    $exitCode = Invoke-LtDocker -Arguments $runArguments
    $segment.ExitCode = $exitCode
    if (($exitCode -ge 125) -and ($exitCode -le 127)) {
        $segment.Status = 'ERROR'
        $segment.Reason = 'container could not run the test command (docker run exit code ' + $exitCode + ')'
        Update-LtSegmentOwnership -Segment $segment -ResultsPath $ResultsPath
        return $segment
    }
    if ($exitCode -eq 2) {
        $segment.Status = 'ERROR'
        $segment.Reason = 'constrained wall-clock runner failed'
        Update-LtSegmentOwnership -Segment $segment -ResultsPath $ResultsPath
        return $segment
    }
    if ($exitCode -ne 0) {
        $segment.Status = 'FAIL'
        $segment.Reason = 'tests failed (container exit code ' + $exitCode + ')'
        Update-LtSegmentOwnership -Segment $segment -ResultsPath $ResultsPath
        return $segment
    }

    if ($FilterSpecified) {
        $evidence = Test-LtFilteredConstrainedResultEvidence -ResultsPath $ResultsPath -Tfm $Tfm
    }
    else {
        $evidence = Test-LtConstrainedResultEvidence -ResultsPath $ResultsPath -Tfm $Tfm
    }
    if (-not $evidence.Ok) {
        $segment.Status = 'ERROR'
        $segment.Reason = $evidence.Reason
        Update-LtSegmentOwnership -Segment $segment -ResultsPath $ResultsPath
        return $segment
    }
    $segment.ResultFiles = $evidence.ResultFiles
    Update-LtSegmentOwnership -Segment $segment -ResultsPath $ResultsPath
    return $segment
}

function Write-LtConstrainedOutcome {
    param([object]$Segment)

    if ($Segment.Status -eq 'PASS') {
        Write-LtOut ('linuxtest: wall-clock - PASS (' + $Segment.ResultFiles + ' result file(s))')
        return
    }
    Write-LtOut ('linuxtest: wall-clock - ' + $Segment.Status + ' (' + $Segment.Reason + ')')
}

function Get-LtAllConstrainedFailureReason {
    param([object[]]$Outcomes, [object]$Constrained)

    $failed = @($Outcomes | Where-Object { $_.Status -eq 'FAIL' })
    $errored = @($Outcomes | Where-Object { $_.Status -eq 'ERROR' })
    $parts = New-Object System.Collections.Generic.List[string]

    if (($errored.Count -gt 0) -or ($Constrained.Status -eq 'ERROR')) {
        if ($errored.Count -gt 0) {
            $parts.Add((Get-LtJoinedNames -Names @($errored | ForEach-Object { $_.Tfm })))
        }
        if ($Constrained.Status -eq 'ERROR') {
            $parts.Add('wall-clock ERROR (' + $Constrained.Reason + ')')
        }
        if ($failed.Count -gt 0) {
            $parts.Add('tests failed: ' + (Get-LtJoinedNames -Names @($failed | ForEach-Object { $_.Tfm })))
        }
        if ($Constrained.Status -eq 'FAIL') {
            $parts.Add('wall-clock ' + $Constrained.Reason)
        }
        return ($parts -join '; ')
    }

    if (($failed.Count -gt 0) -and ($Constrained.Status -eq 'PASS')) {
        return ('tests failed: ' + (Get-LtJoinedNames -Names @($failed | ForEach-Object { $_.Tfm })))
    }
    if (($failed.Count -eq 0) -and ($Constrained.Status -eq 'FAIL')) {
        return ('wall-clock tests failed (container exit code ' + $Constrained.ExitCode + ')')
    }
    if (($failed.Count -gt 0) -and ($Constrained.Status -eq 'FAIL')) {
        return ('tests failed: ' + (Get-LtJoinedNames -Names @($failed | ForEach-Object { $_.Tfm })) +
            '; wall-clock ' + $Constrained.Reason)
    }
    return 'tests failed'
}

function Invoke-LtConstrainedUnitRun {
    param(
        [string]$SourceRoot,
        [string]$ResultsDir,
        [string]$Tfm,
        [bool]$TfmSpecified,
        [string]$TestFilter,
        [bool]$FilterSpecified)

    $prepared = Invoke-LtPrepare -Mode 'unit' -SourceRoot $SourceRoot -ResultsDir $ResultsDir `
        -FailPrefix 'constrained wall-clock - ' -Tfm $Tfm -TfmSpecified $TfmSpecified
    if (-not $prepared.Ok) {
        return 2
    }
    $resultsPath = $prepared.ResultsPath
    Write-LtOut 'linuxtest: net481 skipped (Windows-only).'

    $constrainedTfm = $script:LtConstrainedDefaultTfm
    if ($TfmSpecified) {
        $constrainedTfm = $prepared.NormalizedTfm
    }
    $segment = Invoke-LtConstrainedSegment -ResultsPath $resultsPath -Derivation $prepared.Derivation `
        -Tfm $constrainedTfm -TestFilter $TestFilter -FilterSpecified $FilterSpecified
    Write-LtConstrainedOutcome -Segment $segment
    $resultCount = @(Get-LtWallClockResultFiles -ResultsPath $resultsPath).Count

    if ($segment.Status -eq 'PASS') {
        Write-LtOut ('linuxtest: PASS (unit) - constrained wall-clock - results: ' + $resultsPath + ' (' +
            $resultCount + ' result file(s))')
        return 0
    }

    Write-LtFailSummary -Mode 'unit' -Reason ('constrained wall-clock - ' + $segment.Reason) -ResultsPath $resultsPath
    if ($segment.Status -eq 'ERROR') {
        return 2
    }
    return 1
}

function Invoke-LtAllConstrainedRun {
    param(
        [string]$SourceRoot,
        [string]$ResultsDir,
        [string]$Tfm,
        [bool]$TfmSpecified,
        [string]$TestFilter,
        [bool]$FilterSpecified,
        [bool]$Coverage)

    $prepared = Invoke-LtPrepare -Mode 'all' -SourceRoot $SourceRoot -ResultsDir $ResultsDir -Tfm $Tfm `
        -TfmSpecified $TfmSpecified
    if (-not $prepared.Ok) {
        return 2
    }
    $resultsPath = $prepared.ResultsPath

    Write-LtOut 'linuxtest: net481 skipped (Windows-only).'
    $run = Invoke-LtUnconstrainedSegments -ResultsPath $resultsPath -Derivation $prepared.Derivation `
        -SourceRoot $SourceRoot -NormalizedTfm $prepared.NormalizedTfm -TestFilter $TestFilter `
        -FilterSpecified $FilterSpecified -AppendFramework $TfmSpecified -Coverage $Coverage
    $outcomes = @($run.Outcomes)
    $unitCount = [int]$run.ResultCount

    Write-LtOut 'linuxtest: net481 skipped (Windows-only).'
    $constrainedTfm = $script:LtConstrainedDefaultTfm
    if ($TfmSpecified) {
        $constrainedTfm = $prepared.NormalizedTfm
    }
    $constrained = Invoke-LtConstrainedSegment -ResultsPath $resultsPath -Derivation $prepared.Derivation `
        -Tfm $constrainedTfm -TestFilter $TestFilter -FilterSpecified $FilterSpecified
    Write-LtConstrainedOutcome -Segment $constrained
    $wallClockCount = @(Get-LtWallClockResultFiles -ResultsPath $resultsPath).Count

    $failed = @($outcomes | Where-Object { $_.Status -eq 'FAIL' })
    $errored = @($outcomes | Where-Object { $_.Status -eq 'ERROR' })
    $anyError = ($errored.Count -gt 0) -or ($constrained.Status -eq 'ERROR')
    $anyFail = ($failed.Count -gt 0) -or ($constrained.Status -eq 'FAIL')

    if ((-not $anyError) -and (-not $anyFail)) {
        Write-LtOut ('linuxtest: PASS (all) - results: ' + $resultsPath + ' (unit: ' + $unitCount +
            ' result file(s); wall-clock: ' + $wallClockCount + ' result file(s) in ' + $resultsPath +
            '/wall-clock)')
        return 0
    }

    $reason = Get-LtAllConstrainedFailureReason -Outcomes $outcomes -Constrained $constrained
    Write-LtFailSummary -Mode 'all' -Reason $reason -ResultsPath $resultsPath
    if ($anyError) {
        return 2
    }
    return 1
}

function Invoke-LtClean {
    param([bool]$RemoveNugetVolume)

    Write-LtOut 'linuxtest clean'

    $docker = Test-LtDockerPreflight
    if ($docker.Status -eq 'FAIL') {
        Write-LtReportLine 'Docker' (Get-LtResultText $docker)
        Write-LtFailSummary -Mode 'clean' -Reason 'Docker preflight failed' -ResultsPath ''
        return 2
    }

    $containers = Invoke-LtDockerCapture -Arguments @('ps', '-a', '-q', '--filter', ('ancestor=' + $script:LtImageName))
    if ((-not $containers.Started) -or ($containers.ExitCode -ne 0)) {
        $listCode = $containers.ExitCode
        if (-not $containers.Started) {
            $listCode = 127
        }
        Write-LtFailSummary -Mode 'clean' -ResultsPath '' `
            -Reason ('could not list containers (docker ps exit code ' + $listCode + ')')
        return 2
    }
    $containerIds = @($containers.StdOut -split "\r?\n" | ForEach-Object { $_.Trim() } | Where-Object { $_.Length -gt 0 })
    if ($containerIds.Count -gt 0) {
        Write-LtOut ("linuxtest: containers created from image '" + $script:LtImageName +
            "' exist and were not stopped or removed:")
        foreach ($containerId in $containerIds) {
            Write-LtOut ('  ' + $containerId + '   (remove with: docker rm -f ' + $containerId + ')')
        }
        Write-LtFailSummary -Mode 'clean' -ResultsPath '' `
            -Reason ('leftover container(s) use the image (' + $containerIds.Count + ')')
        return 2
    }

    $image = Invoke-LtDockerCapture -Arguments @('image', 'ls', '-q', $script:LtImageName)
    if ((-not $image.Started) -or ($image.ExitCode -ne 0)) {
        $queryCode = $image.ExitCode
        if (-not $image.Started) {
            $queryCode = 127
        }
        Write-LtFailSummary -Mode 'clean' -ResultsPath '' `
            -Reason ('could not query the image (docker image ls exit code ' + $queryCode + ')')
        return 2
    }
    $imageAbsent = $image.StdOut.Trim().Length -eq 0
    if (-not $imageAbsent) {
        $exitCode = Invoke-LtDocker -Arguments @('rmi', $script:LtImageName)
        if ($exitCode -ne 0) {
            Write-LtFailSummary -Mode 'clean' -ResultsPath '' `
                -Reason ('could not remove the image (docker rmi exit code ' + $exitCode + ')')
            return 2
        }
    }

    if (-not $RemoveNugetVolume) {
        if ($imageAbsent) {
            Write-LtOut ("linuxtest: PASS (clean) - image '" + $script:LtImageName + "' not found; nothing to remove")
        }
        else {
            Write-LtOut ("linuxtest: PASS (clean) - image '" + $script:LtImageName + "' removed")
        }
        return 0
    }

    $volumeInspect = Invoke-LtDockerCapture -Arguments @('volume', 'inspect', $script:LtNugetVolumeName)
    $volumeAbsent = (-not $volumeInspect.Started) -or ($volumeInspect.ExitCode -ne 0)
    if (-not $volumeAbsent) {
        $volumeExit = Invoke-LtDocker -Arguments @('volume', 'rm', $script:LtNugetVolumeName)
        if ($volumeExit -ne 0) {
            Write-LtFailSummary -Mode 'clean' -ResultsPath '' `
                -Reason ('could not remove the NuGet volume (docker volume rm exit code ' + $volumeExit + ')')
            return 2
        }
    }

    $imageText = "image '" + $script:LtImageName + "' removed"
    if ($imageAbsent) {
        $imageText = "image '" + $script:LtImageName + "' not found; nothing to remove"
    }
    $volumeText = "NuGet volume '" + $script:LtNugetVolumeName + "' removed"
    if ($volumeAbsent) {
        $volumeText = "NuGet volume '" + $script:LtNugetVolumeName + "' not found; nothing to remove"
    }
    Write-LtOut ('linuxtest: PASS (clean) - ' + $imageText + '; ' + $volumeText)
    return 0
}

function Invoke-LtMain {
    param([object[]]$Arguments)

    $parsed = ConvertFrom-LtArguments -Arguments $Arguments
    if ($parsed.Help) {
        foreach ($line in (Get-LtUsageLines)) {
            Write-LtOut $line
        }
        return 0
    }
    if ($null -ne $parsed.Error) {
        Write-LtErr ('linuxtest: error: ' + $parsed.Error)
        foreach ($line in (Get-LtUsageLines)) {
            Write-LtErr $line
        }
        return 2
    }

    if (($parsed.Mode -eq 'clean') -and $parsed.ConstrainedWallClock) {
        $spelling = $parsed.ConstrainedWallClockSpelling
        if ([string]::IsNullOrEmpty($spelling)) {
            $spelling = '-ConstrainedWallClock'
        }
        Write-LtErr ("linuxtest: error: option '" + $spelling + "' cannot be used with 'clean'.")
        foreach ($line in (Get-LtUsageLines)) {
            Write-LtErr $line
        }
        return 2
    }

    if ((($parsed.Mode -eq 'unit') -or ($parsed.Mode -eq 'all') -or ($parsed.Mode -eq 'clean')) -and
        ($null -ne $parsed.FirstReserved)) {
        Write-LtErr ("linuxtest: error: option '" + $parsed.FirstReserved +
            "' is not implemented yet and cannot be used with '" + $parsed.Mode + "'.")
        foreach ($line in (Get-LtUsageLines)) {
            Write-LtErr $line
        }
        return 2
    }

    if (($parsed.Mode -eq 'clean') -and ($null -ne $parsed.FirstCleanFilterSpelling)) {
        Write-LtErr ("linuxtest: error: option '" + $parsed.FirstCleanFilterSpelling + "' cannot be used with 'clean'.")
        foreach ($line in (Get-LtUsageLines)) {
            Write-LtErr $line
        }
        return 2
    }
    if ((($parsed.Mode -eq 'unit') -or ($parsed.Mode -eq 'all')) -and $parsed.RemoveNugetVolume) {
        $spelling = $parsed.RemoveNugetVolumeSpelling
        if ([string]::IsNullOrEmpty($spelling)) {
            $spelling = '-RemoveNugetVolume'
        }
        Write-LtErr ("linuxtest: error: option '" + $spelling + "' cannot be used with '" + $parsed.Mode + "'.")
        foreach ($line in (Get-LtUsageLines)) {
            Write-LtErr $line
        }
        return 2
    }

    if (($parsed.Mode -eq 'clean') -and $parsed.Coverage) {
        $spelling = $parsed.CoverageSpelling
        if ([string]::IsNullOrEmpty($spelling)) {
            $spelling = '-Coverage'
        }
        Write-LtErr ("linuxtest: error: option '" + $spelling + "' cannot be used with 'clean'.")
        foreach ($line in (Get-LtUsageLines)) {
            Write-LtErr $line
        }
        return 2
    }
    if (($parsed.Mode -eq 'unit') -and $parsed.ConstrainedWallClock -and $parsed.Coverage) {
        $spelling = $parsed.CoverageSpelling
        if ([string]::IsNullOrEmpty($spelling)) {
            $spelling = '-Coverage'
        }
        Write-LtErr ("linuxtest: error: option '" + $spelling +
            "' cannot be used with constrained wall-clock unit runs.")
        foreach ($line in (Get-LtUsageLines)) {
            Write-LtErr $line
        }
        return 2
    }

    $sourceRoot = Get-LtSourceRoot
    if ($parsed.Mode -eq 'check') {
        return (Invoke-LtCheck -SourceRoot $sourceRoot -ResultsDir $parsed.ResultsDir)
    }
    if (($parsed.Mode -eq 'unit') -or ($parsed.Mode -eq 'all')) {
        if ($parsed.ConstrainedWallClock) {
            if ($parsed.Mode -eq 'unit') {
                return (Invoke-LtConstrainedUnitRun -SourceRoot $sourceRoot -ResultsDir $parsed.ResultsDir `
                    -Tfm $parsed.Tfm -TfmSpecified $parsed.TfmSpecified -TestFilter $parsed.TestFilter `
                    -FilterSpecified $parsed.TestFilterSpecified)
            }
            return (Invoke-LtAllConstrainedRun -SourceRoot $sourceRoot -ResultsDir $parsed.ResultsDir `
                -Tfm $parsed.Tfm -TfmSpecified $parsed.TfmSpecified -TestFilter $parsed.TestFilter `
                -FilterSpecified $parsed.TestFilterSpecified -Coverage $parsed.Coverage)
        }
        return (Invoke-LtUnconstrainedRun -Mode $parsed.Mode -SourceRoot $sourceRoot -ResultsDir $parsed.ResultsDir `
            -Tfm $parsed.Tfm -TfmSpecified $parsed.TfmSpecified -TestFilter $parsed.TestFilter `
            -FilterSpecified $parsed.TestFilterSpecified -Coverage $parsed.Coverage)
    }
    return (Invoke-LtClean -RemoveNugetVolume $parsed.RemoveNugetVolume)
}

#endregion

$script:LtExitCode = 2
try {
    $script:LtExitCode = [int](Invoke-LtMain -Arguments @($args))
}
catch {
    Write-LtErr ('linuxtest: error: unexpected failure: ' + $_.Exception.Message)
    $script:LtExitCode = 2
}
exit $script:LtExitCode
