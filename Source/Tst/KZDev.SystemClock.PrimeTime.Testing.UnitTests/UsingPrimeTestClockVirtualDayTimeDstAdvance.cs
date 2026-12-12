// Copyright (c) Kevin Zehrer
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

#if NET

using System.Diagnostics.CodeAnalysis;

using AwesomeAssertions;

using KZDev.PrimeTime.Tests;

namespace KZDev.SystemClock.PrimeTime.Testing.UnitTests;

/// <summary>
///   Hang-safe Advance coverage for SystemClock <see cref="PrimeTestClock"/> virtual local day-time timers across
///   spring-forward gaps and fall-back overlaps when <see cref="TimeZoneInfo.Local"/> is Chicago-style.
/// </summary>
/// <remarks>
///   Companion coverage for the RunBefore spring-forward hang / VZ-148 (parity with Noda Absolute pins). SystemClock
///   RunBefore is already tick-aligned via the BCL helper and must stay green when Local has a Chicago spring gap.
///   Gap/overlap-dependent Facts <strong>fail loudly</strong> when Local lacks the required transition (never skip);
///   set <c>TZ=America/Chicago</c> on Linux/CI or use a Windows Central Time local zone.
/// </remarks>
[ExcludeFromCodeCoverage]
public class UsingPrimeTestClockVirtualDayTimeDstAdvance : UnitTestBase
{
    /// <summary>
    ///   Callback hit cap proving runaway re-fire without allowing millions of callbacks (VZ-148 hang guard).
    /// </summary>
    private const int FireHitCap = 50;

    /// <summary>
    ///   Research / Absolute clock start for the Chicago spring-gap Advance repro.
    /// </summary>
    private static readonly DateTimeOffset ChicagoAdvanceStartUtc =
        new(2025, 3, 8, 18, 0, 0, TimeSpan.Zero);

    /// <summary>
    ///   Research / Absolute clock start before the Chicago fall-back overlap day.
    /// </summary>
    private static readonly DateTimeOffset ChicagoFallBackAdvanceStartUtc =
        new(2025, 11, 1, 18, 0, 0, TimeSpan.Zero);

    /// <summary>
    ///   Local wall target used by the spring research matrix (02:30).
    /// </summary>
    private static readonly TimeOnly SpringTargetTimeOfDay = new(2, 30, 0);

    /// <summary>
    ///   Local wall target used by the fall-back overlap pins (01:30).
    /// </summary>
    private static readonly TimeOnly FallBackTargetTimeOfDay = new(1, 30, 0);

    /// <summary>
    ///   Initializes a new instance of the <see cref="UsingPrimeTestClockVirtualDayTimeDstAdvance"/> class.
    /// </summary>
    /// <param name="xUnitTestOutputHelper">The xUnit test output helper.</param>
    public UsingPrimeTestClockVirtualDayTimeDstAdvance (ITestOutputHelper xUnitTestOutputHelper)
        : base(xUnitTestOutputHelper)
    {
    }

    /// <summary>
    ///   Gap start UTC for Chicago spring 2025-03-09 (<c>2025-03-09T08:00:00Z</c>).
    /// </summary>
    /// <returns>The UTC instant at which local 02:00 jumps to 03:00.</returns>
    private static DateTimeOffset ChicagoSpringGapStartUtc () => new(2025, 3, 9, 8, 0, 0, TimeSpan.Zero);

    /// <summary>
    ///   Intended RunBefore first fire: gap start minus one BCL tick (<c>2025-03-09T07:59:59.9999999Z</c>).
    /// </summary>
    /// <returns>The Absolute Chicago RunBefore pin UTC.</returns>
    private static DateTimeOffset ExpectedChicagoSpringGapRunBeforeUtc () => ChicagoSpringGapStartUtc().AddTicks(-1);

    /// <summary>
    ///   Next-day 02:30 CDT UTC after the gap (<c>2025-03-10T07:30:00Z</c>).
    /// </summary>
    /// <returns>The second matrix fire UTC for RunBefore / RunAfter (and the only Skip fire).</returns>
    private static DateTimeOffset ExpectedChicagoNextDayTargetUtc () => new(2025, 3, 10, 7, 30, 0, TimeSpan.Zero);

    /// <summary>
    ///   RunAfter gap-day fire UTC (gap end / late interval start, <c>2025-03-09T08:00:00Z</c>).
    /// </summary>
    /// <returns>The Absolute Chicago RunAfter gap-day pin.</returns>
    private static DateTimeOffset ExpectedChicagoSpringGapRunAfterUtc () => ChicagoSpringGapStartUtc();

    /// <summary>
    ///   Fall-back RunFirst Absolute pin (<c>2025-11-02T06:30:00Z</c> / 01:30-05:00).
    /// </summary>
    /// <returns>The earlier-UTC overlap fire Instant as UTC offset.</returns>
    private static DateTimeOffset ExpectedChicagoFallBackRunFirstUtc () => new(2025, 11, 2, 6, 30, 0, TimeSpan.Zero);

    /// <summary>
    ///   Fall-back RunLast Absolute pin (<c>2025-11-02T07:30:00Z</c> / 01:30-06:00).
    /// </summary>
    /// <returns>The later-UTC overlap fire Instant as UTC offset.</returns>
    private static DateTimeOffset ExpectedChicagoFallBackRunLastUtc () => new(2025, 11, 2, 7, 30, 0, TimeSpan.Zero);

    /// <summary>
    ///   Asserts <see cref="TimeZoneInfo.Local"/> has a spring-forward gap containing 2025-03-09 02:30 (C7 fail-loud).
    /// </summary>
    /// <remarks>
    ///   Unit DST Advance Facts require Chicago Local / <c>TZ=America/Chicago</c> (Linux/CI) or a Windows Central Time
    ///   local zone; absence must fail — never skip.
    /// </remarks>
    private static void AssertLocalHasSpringForwardGapForScenario ()
    {
        DateTime sample = new(2025, 3, 9, 2, 30, 0, DateTimeKind.Unspecified);
        TimeZoneInfo.Local.IsInvalidTime(sample).Should().BeTrue(
            "SystemClock spring-gap Advance Facts require Local to treat 2025-03-09 02:30 as invalid (spring-forward gap). " +
            "Set process env TZ=America/Chicago on Linux/CI, or use a Windows Central Time local zone " +
            "(e.g. Central Standard Time / America/Chicago). Current Local Id: {0}.",
            TimeZoneInfo.Local.Id);
    }

    /// <summary>
    ///   Asserts <see cref="TimeZoneInfo.Local"/> has a fall-back overlap containing 2025-11-02 01:30 (C7 fail-loud).
    /// </summary>
    /// <remarks>
    ///   Unit DST Advance Facts require Chicago Local / <c>TZ=America/Chicago</c> (Linux/CI) or a Windows Central Time
    ///   local zone; absence must fail — never skip.
    /// </remarks>
    private static void AssertLocalHasFallBackOverlapForScenario ()
    {
        DateTime sample = new(2025, 11, 2, 1, 30, 0, DateTimeKind.Unspecified);
        TimeZoneInfo.Local.IsAmbiguousTime(sample).Should().BeTrue(
            "SystemClock fall-back Advance Facts require Local to treat 2025-11-02 01:30 as ambiguous (fall-back overlap). " +
            "Set process env TZ=America/Chicago on Linux/CI, or use a Windows Central Time local zone " +
            "(e.g. Central Standard Time / America/Chicago). Current Local Id: {0}.",
            TimeZoneInfo.Local.Id);
    }

    /// <summary>
    ///   Builds day-time options for the spring-gap matrix with <see cref="DuplicateTimeBehavior.RunLast"/>.
    /// </summary>
    /// <param name="skippedTimeBehavior">Skipped-time policy under test.</param>
    /// <returns>The configured <see cref="DayTimeTimerOptions"/>.</returns>
    private static DayTimeTimerOptions CreateSpringGapOptions (SkippedTimeBehavior skippedTimeBehavior) =>
        new()
        {
            SkippedTimeBehavior = skippedTimeBehavior,
            DuplicateTimeBehavior = DuplicateTimeBehavior.RunLast
        };

    /// <summary>
    ///   Builds day-time options for fall-back overlap pins (DuplicateTimeBehavior under test).
    /// </summary>
    /// <param name="duplicateTimeBehavior">Overlap resolution under test.</param>
    /// <returns>The configured <see cref="DayTimeTimerOptions"/>.</returns>
    private static DayTimeTimerOptions CreateFallBackOptions (DuplicateTimeBehavior duplicateTimeBehavior) =>
        new()
        {
            SkippedTimeBehavior = SkippedTimeBehavior.RunAfter,
            DuplicateTimeBehavior = duplicateTimeBehavior
        };

    /// <summary>
    ///   Runs <see cref="IPrimeTestClock.Advance(TimeSpan)"/> on a background task and fails as a timeout if it does
    ///   not complete within <see cref="UnitTestBase.RunForTestWaitTimeout"/> (RunBefore spring-forward hang / VZ-148).
    /// </summary>
    /// <param name="clock">The clock under test.</param>
    /// <param name="advance">Virtual duration to advance.</param>
    /// <param name="cancellationToken">Test cancellation token.</param>
    /// <returns>A task that completes when Advance returns or the hang guard fails.</returns>
    private static async Task AdvanceWithHangGuardAsync (IPrimeTestClock clock, TimeSpan advance,
        CancellationToken cancellationToken)
    {
        Task advanceTask = Task.Run(() => clock.Advance(advance), cancellationToken);
        Task completed = await Task.WhenAny(advanceTask, Task.Delay(RunForTestWaitTimeout, cancellationToken));
        if (completed != advanceTask)
        {
            throw new TimeoutException(
                "Advance did not complete within RunForTestWaitTimeout; likely the RunBefore spring-forward hang / VZ-148.");
        }

        await advanceTask;
    }

    /// <summary>
    ///   Advances in approximately one-hour steps across <paramref name="totalAdvance"/> with a hang guard on each step.
    /// </summary>
    /// <param name="clock">The clock under test.</param>
    /// <param name="totalAdvance">Total virtual duration to cover.</param>
    /// <param name="cancellationToken">Test cancellation token.</param>
    /// <returns>A task that completes when all steps finish or a hang guard fails.</returns>
    private static async Task AdvanceHourlyWithHangGuardAsync (IPrimeTestClock clock, TimeSpan totalAdvance,
        CancellationToken cancellationToken)
    {
        DateTimeOffset endUtc = clock.UtcNowDateTimeOffset + totalAdvance;
        TimeSpan hourStep = TimeSpan.FromHours(1);
        while (clock.UtcNowDateTimeOffset < endUtc)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan remaining = endUtc - clock.UtcNowDateTimeOffset;
            TimeSpan step = remaining < hourStep ? remaining : hourStep;
            await AdvanceWithHangGuardAsync(clock, step, cancellationToken);
        }
    }

    /// <summary>
    ///   Records fire UTC instants with a hit cap that disposes the timer to stop runaway re-fire (VZ-148).
    /// </summary>
    private sealed class CappedFireRecorder
    {
        private readonly IPrimeTestClock _clock;
        private readonly object _sync = new();
        private readonly List<DateTimeOffset> _fires = [];
        private IClockDayTimeTimer? _timer;
        private int _hitCount;
        private int _hitsAfterDispose;

        /// <summary>
        ///   Initializes a new instance of the <see cref="CappedFireRecorder"/> class.
        /// </summary>
        /// <param name="clock">Clock whose <see cref="IPrimeClock.UtcNowDateTimeOffset"/> is recorded on each fire.</param>
        public CappedFireRecorder (IPrimeTestClock clock)
        {
            _clock = clock;
        }

        /// <summary>
        ///   Gets the ordered fire UTC instants recorded before the hit cap was reached.
        /// </summary>
        public IReadOnlyList<DateTimeOffset> Fires
        {
            get
            {
                lock (_sync)
                {
                    return _fires.ToArray();
                }
            }
        }

        /// <summary>
        ///   Gets the total callback invocations observed (including post-dispose attempts).
        /// </summary>
        public int HitCount => Volatile.Read(ref _hitCount);

        /// <summary>
        ///   Gets callback invocations observed after dispose-at-cap.
        /// </summary>
        public int HitsAfterDispose => Volatile.Read(ref _hitsAfterDispose);

        /// <summary>
        ///   Attaches the timer so dispose-at-cap can stop further fires.
        /// </summary>
        /// <param name="timer">The registered day-time timer.</param>
        public void Attach (IClockDayTimeTimer timer)
        {
            _timer = timer;
        }

        /// <summary>
        ///   Records a fire UTC instant; at the hit cap disposes the attached timer.
        /// </summary>
        public void OnFire ()
        {
            int hits = Interlocked.Increment(ref _hitCount);
            if (hits <= FireHitCap)
            {
                DateTimeOffset fireUtc = _clock.UtcNowDateTimeOffset;
                lock (_sync)
                {
                    _fires.Add(fireUtc);
                }
            }

            if (hits == FireHitCap)
            {
                _timer?.Dispose();
            }
            else if (hits > FireHitCap)
            {
                Interlocked.Increment(ref _hitsAfterDispose);
            }
        }
    }

    /// <summary>
    ///   Registers a local 02:30 timer on a SystemClock starting at the research Instant and returns a capped recorder.
    /// </summary>
    /// <param name="skippedTimeBehavior">Skipped-time policy under test.</param>
    /// <param name="clock">Receives the created clock.</param>
    /// <param name="timer">Receives the registered timer.</param>
    /// <param name="recorder">Receives the capped fire recorder.</param>
    /// <param name="cancellationToken">Registration cancellation token.</param>
    private static void CreateLocalSpringGapClock (SkippedTimeBehavior skippedTimeBehavior,
        out IPrimeTestClock clock, out IClockDayTimeTimer timer, out CappedFireRecorder recorder,
        CancellationToken cancellationToken)
    {
        AssertLocalHasSpringForwardGapForScenario();
        clock = new PrimeTestClock(ChicagoAdvanceStartUtc);
        recorder = new CappedFireRecorder(clock);
        CappedFireRecorder captureRecorder = recorder;
        DayTimeTimerOptions options = CreateSpringGapOptions(skippedTimeBehavior);
        LocalTimeOfDay target = new(SpringTargetTimeOfDay);
        timer = clock.RegisterTimeOfDay(target, () => captureRecorder.OnFire(), cancellationToken,
            timerOptions: options);
        recorder.Attach(timer);
    }

    /// <summary>
    ///   Registers a local 01:30 timer for Chicago fall-back overlap pins and returns a capped recorder.
    /// </summary>
    /// <param name="duplicateTimeBehavior">Overlap resolution under test.</param>
    /// <param name="clock">Receives the created clock.</param>
    /// <param name="timer">Receives the registered timer.</param>
    /// <param name="recorder">Receives the capped fire recorder.</param>
    /// <param name="cancellationToken">Registration cancellation token.</param>
    private static void CreateLocalFallBackClock (DuplicateTimeBehavior duplicateTimeBehavior,
        out IPrimeTestClock clock, out IClockDayTimeTimer timer, out CappedFireRecorder recorder,
        CancellationToken cancellationToken)
    {
        AssertLocalHasFallBackOverlapForScenario();
        clock = new PrimeTestClock(ChicagoFallBackAdvanceStartUtc);
        recorder = new CappedFireRecorder(clock);
        CappedFireRecorder captureRecorder = recorder;
        DayTimeTimerOptions options = CreateFallBackOptions(duplicateTimeBehavior);
        LocalTimeOfDay target = new(FallBackTargetTimeOfDay);
        timer = clock.RegisterTimeOfDay(target, () => captureRecorder.OnFire(), cancellationToken,
            timerOptions: options);
        recorder.Attach(timer);
    }

    /// <summary>
    ///   Asserts recorded fires match the research SystemClock Absolute UTC matrix for the given behavior.
    /// </summary>
    /// <param name="skippedTimeBehavior">Skipped-time policy under test.</param>
    /// <param name="recorder">Recorder populated by Advance.</param>
    private static void AssertSpringGapMatrixFires (SkippedTimeBehavior skippedTimeBehavior, CappedFireRecorder recorder)
    {
        DateTimeOffset[] expected = skippedTimeBehavior switch
        {
            SkippedTimeBehavior.Skip => [ExpectedChicagoNextDayTargetUtc()],
            SkippedTimeBehavior.RunAfter =>
            [
                ExpectedChicagoSpringGapRunAfterUtc(), ExpectedChicagoNextDayTargetUtc()
            ],
            SkippedTimeBehavior.RunBefore =>
            [
                ExpectedChicagoSpringGapRunBeforeUtc(), ExpectedChicagoNextDayTargetUtc()
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(skippedTimeBehavior), skippedTimeBehavior, null)
        };

        recorder.HitCount.Should().Be(expected.Length,
            "RunBefore spring-forward hang / VZ-148: healthy Advance must fire exactly the matrix count (not runaway).");
        recorder.Fires.Should().Equal(expected);
        recorder.HitsAfterDispose.Should().Be(0);
    }

    /// <summary>
    ///   Verifies Skip Advance across the Local spring gap fires once at next-day 02:30 Absolute UTC.
    /// </summary>
    /// <remarks>
    ///   Companion cell for RunBefore spring-forward hang / VZ-148; Skip must stay green on Chicago Local.
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalSpringGapSkip_Advance48Hours_FiresNextDayTargetOnly ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateLocalSpringGapClock(SkippedTimeBehavior.Skip, out IPrimeTestClock clock, out IClockDayTimeTimer timer,
            out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceWithHangGuardAsync(clock, TimeSpan.FromHours(48), cancellationToken);
            AssertSpringGapMatrixFires(SkippedTimeBehavior.Skip, recorder);
        }
    }

    /// <summary>
    ///   Verifies RunAfter Advance across the Local spring gap fires at gap end then next-day 02:30.
    /// </summary>
    /// <remarks>
    ///   Companion cell for RunBefore spring-forward hang / VZ-148; RunAfter must stay green on Chicago Local.
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalSpringGapRunAfter_Advance48Hours_FiresGapEndThenNextDay ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateLocalSpringGapClock(SkippedTimeBehavior.RunAfter, out IPrimeTestClock clock,
            out IClockDayTimeTimer timer, out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceWithHangGuardAsync(clock, TimeSpan.FromHours(48), cancellationToken);
            AssertSpringGapMatrixFires(SkippedTimeBehavior.RunAfter, recorder);
        }
    }

    /// <summary>
    ///   Verifies RunBefore Advance 48 h across the Local spring gap fires gap-start-minus-one-tick then next-day 02:30.
    /// </summary>
    /// <remarks>
    ///   Companion coverage for RunBefore spring-forward hang / VZ-148. SystemClock BCL path is already tick-aligned;
    ///   this cell must be green when Local has a Chicago spring gap (C7 fails loudly otherwise).
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalSpringGapRunBefore_Advance48Hours_FiresTickBeforeGapThenNextDay ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateLocalSpringGapClock(SkippedTimeBehavior.RunBefore, out IPrimeTestClock clock,
            out IClockDayTimeTimer timer, out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceWithHangGuardAsync(clock, TimeSpan.FromHours(48), cancellationToken);
            AssertSpringGapMatrixFires(SkippedTimeBehavior.RunBefore, recorder);
        }
    }

    /// <summary>
    ///   Verifies RunBefore hourly-step Advance across the Local spring gap yields the same Absolute fire UTC instants.
    /// </summary>
    /// <remarks>
    ///   Companion coverage for RunBefore spring-forward hang / VZ-148; proves behavior is not unique to one large Advance.
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalSpringGapRunBefore_AdvanceHourlySteps_FiresTickBeforeGapThenNextDay ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateLocalSpringGapClock(SkippedTimeBehavior.RunBefore, out IPrimeTestClock clock,
            out IClockDayTimeTimer timer, out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceHourlyWithHangGuardAsync(clock, TimeSpan.FromHours(48), cancellationToken);
            AssertSpringGapMatrixFires(SkippedTimeBehavior.RunBefore, recorder);
        }
    }

    /// <summary>
    ///   Verifies Skip hourly-step Advance still yields the single next-day Absolute fire UTC instant.
    /// </summary>
    /// <remarks>
    ///   Companion cell for RunBefore spring-forward hang / VZ-148 matrix (Skip stays green on Chicago Local).
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalSpringGapSkip_AdvanceHourlySteps_FiresNextDayTargetOnly ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateLocalSpringGapClock(SkippedTimeBehavior.Skip, out IPrimeTestClock clock, out IClockDayTimeTimer timer,
            out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceHourlyWithHangGuardAsync(clock, TimeSpan.FromHours(48), cancellationToken);
            AssertSpringGapMatrixFires(SkippedTimeBehavior.Skip, recorder);
        }
    }

    /// <summary>
    ///   Verifies Advance that lands exactly on the intended RunBefore fire tick still reaches healthy matrix fires.
    /// </summary>
    /// <remarks>
    ///   Companion edge for RunBefore spring-forward hang / VZ-148 (SystemClock expected green on Chicago Local).
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalSpringGapRunBefore_AdvanceLandsOnFireTick_FiresTickBeforeGapThenNextDay ()
    {
        AssertLocalHasSpringForwardGapForScenario();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        DateTimeOffset start = new(2025, 3, 9, 7, 0, 0, TimeSpan.Zero);
        DateTimeOffset fireTick = ExpectedChicagoSpringGapRunBeforeUtc();
        IPrimeTestClock clock = new PrimeTestClock(start);
        CappedFireRecorder recorder = new(clock);
        DayTimeTimerOptions options = CreateSpringGapOptions(SkippedTimeBehavior.RunBefore);
        LocalTimeOfDay target = new(SpringTargetTimeOfDay);
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(target, () => recorder.OnFire(),
            cancellationToken, timerOptions: options);
        recorder.Attach(timer);

        TimeSpan toFireTick = fireTick - start;
        await AdvanceWithHangGuardAsync(clock, toFireTick, cancellationToken);
        DateTimeOffset afterGapWindow = ExpectedChicagoNextDayTargetUtc() + TimeSpan.FromHours(1);
        TimeSpan remainder = afterGapWindow - clock.UtcNowDateTimeOffset;
        if (remainder > TimeSpan.Zero)
        {
            await AdvanceWithHangGuardAsync(clock, remainder, cancellationToken);
        }

        AssertSpringGapMatrixFires(SkippedTimeBehavior.RunBefore, recorder);
    }

    /// <summary>
    ///   Verifies starting after the gap-day RunBefore fire schedules the next-day 02:30 Absolute UTC only.
    /// </summary>
    /// <remarks>
    ///   Edge for RunBefore spring-forward hang / VZ-148 companion coverage on SystemClock (Chicago Local).
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalSpringGapRunBefore_StartAfterGapDayFire_Advance_FiresNextDayOnly ()
    {
        AssertLocalHasSpringForwardGapForScenario();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        DateTimeOffset start = new(2025, 3, 9, 9, 0, 0, TimeSpan.Zero);
        IPrimeTestClock clock = new PrimeTestClock(start);
        CappedFireRecorder recorder = new(clock);
        DayTimeTimerOptions options = CreateSpringGapOptions(SkippedTimeBehavior.RunBefore);
        LocalTimeOfDay target = new(SpringTargetTimeOfDay);
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(target, () => recorder.OnFire(),
            cancellationToken, timerOptions: options);
        recorder.Attach(timer);

        DateTimeOffset end = ExpectedChicagoNextDayTargetUtc() + TimeSpan.FromHours(1);
        await AdvanceWithHangGuardAsync(clock, end - start, cancellationToken);

        recorder.HitCount.Should().Be(1);
        recorder.Fires.Should().Equal(ExpectedChicagoNextDayTargetUtc());
        recorder.HitsAfterDispose.Should().Be(0);
    }

    /// <summary>
    ///   Verifies dispose-at-hit-cap stops further fires during a spring-gap Advance (hang guard C5).
    /// </summary>
    /// <remarks>
    ///   Added for RunBefore spring-forward hang / VZ-148 hang-guard parity; SystemClock RunBefore should complete
    ///   healthy (under FireHitCap) on Chicago Local without needing the timeout path.
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalSpringGapRunBefore_Advance_DisposeAtHitCap_StopsFurtherFires ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateLocalSpringGapClock(SkippedTimeBehavior.RunBefore, out IPrimeTestClock clock,
            out IClockDayTimeTimer timer, out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceWithHangGuardAsync(clock, TimeSpan.FromHours(48), cancellationToken);

            recorder.HitCount.Should().Be(2,
                "SystemClock RunBefore on Chicago Local must complete with the healthy two-fire matrix (VZ-148 companion).");
            recorder.HitsAfterDispose.Should().Be(0);

            int hitsAfterHealthyAdvance = recorder.HitCount;
            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
            recorder.HitCount.Should().Be(hitsAfterHealthyAdvance,
                "no further fires after healthy Advance completes (RunBefore spring-forward hang / VZ-148 hang guard).");
        }
    }

    /// <summary>
    ///   Verifies RunFirst Advance across the Local fall-back overlap fires once at the earlier Absolute UTC pin.
    /// </summary>
    /// <remarks>
    ///   Documents unchanged fall-back / DuplicateTimeBehavior.RunFirst scheduling (C4); companion pin for VZ-148.
    ///   Uses 24 h so the Advance crosses the overlap day without the following day's 01:30.
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalFallBackRunFirst_AdvanceAcrossOverlap_FiresEarlierOverlapInstant ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateLocalFallBackClock(DuplicateTimeBehavior.RunFirst, out IPrimeTestClock clock,
            out IClockDayTimeTimer timer, out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceWithHangGuardAsync(clock, TimeSpan.FromHours(24), cancellationToken);

            recorder.HitCount.Should().Be(1);
            recorder.Fires.Should().Equal(ExpectedChicagoFallBackRunFirstUtc());
            recorder.HitsAfterDispose.Should().Be(0);
        }
    }

    /// <summary>
    ///   Verifies RunLast Advance across the Local fall-back overlap fires once at the later Absolute UTC pin.
    /// </summary>
    /// <remarks>
    ///   Documents unchanged fall-back / DuplicateTimeBehavior.RunLast scheduling (C4); companion pin for VZ-148.
    ///   Uses 24 h so the Advance crosses the overlap day without the following day's 01:30.
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalFallBackRunLast_AdvanceAcrossOverlap_FiresLaterOverlapInstant ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateLocalFallBackClock(DuplicateTimeBehavior.RunLast, out IPrimeTestClock clock,
            out IClockDayTimeTimer timer, out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceWithHangGuardAsync(clock, TimeSpan.FromHours(24), cancellationToken);

            recorder.HitCount.Should().Be(1);
            recorder.Fires.Should().Equal(ExpectedChicagoFallBackRunLastUtc());
            recorder.HitsAfterDispose.Should().Be(0);
        }
    }
}

#endif
