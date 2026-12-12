// Copyright (c) Kevin Zehrer
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Diagnostics.CodeAnalysis;

using AwesomeAssertions;

using KZDev.PrimeTime.Tests;

using NodaTime;

namespace KZDev.PrimeTime.Testing.UnitTests;

/// <summary>
///   Hang-safe Advance coverage for Noda <see cref="PrimeTestClock"/> virtual local day-time timers across the
///   America/Chicago spring-forward gap (Skip / RunAfter / RunBefore matrix and edge cases) and fall-back overlap pins.
/// </summary>
/// <remarks>
///   Added for the RunBefore spring-forward hang / VZ-148. On unfixed product code
///   (<c>Duration.Epsilon</c> RunBefore), RunBefore Advance cases must fail as timeout and/or wrong fire
///   semantics; Skip and RunAfter Advance cells must stay green. Fall-back RunFirst / RunLast Advance pins document
///   unchanged overlap scheduling (C4) and must stay green. Hang guards and hit caps prevent unbounded CI spin.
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
    private static readonly Instant ChicagoAdvanceStartInstant = Instant.FromUtc(2025, 3, 8, 18, 0, 0);

    /// <summary>
    ///   Local wall target used by the research matrix (02:30).
    /// </summary>
    private static readonly LocalTime TargetLocalTime = new(2, 30, 0);

    /// <summary>
    ///   Research / Absolute clock start before the Chicago fall-back overlap day.
    /// </summary>
    private static readonly Instant ChicagoFallBackAdvanceStartInstant = Instant.FromUtc(2025, 11, 1, 18, 0, 0);

    /// <summary>
    ///   Local wall target used by the Chicago fall-back overlap pins (01:30).
    /// </summary>
    private static readonly LocalTime FallBackTargetLocalTime = new(1, 30, 0);

    /// <summary>
    ///   Initializes a new instance of the <see cref="UsingPrimeTestClockVirtualDayTimeDstAdvance"/> class.
    /// </summary>
    /// <param name="xUnitTestOutputHelper">The xUnit test output helper.</param>
    public UsingPrimeTestClockVirtualDayTimeDstAdvance (ITestOutputHelper xUnitTestOutputHelper)
        : base(xUnitTestOutputHelper)
    {
    }

    /// <summary>
    ///   Returns the Tzdb America/Chicago zone used for Absolute fire Instant pins (not process Local).
    /// </summary>
    /// <returns>The Chicago <see cref="DateTimeZone"/>.</returns>
    private static DateTimeZone ChicagoZone () => DateTimeZoneProviders.Tzdb["America/Chicago"];

    /// <summary>
    ///   Gap start Instant for Chicago spring 2025-03-09 (<c>2025-03-09T08:00:00Z</c>).
    /// </summary>
    /// <returns>The Instant at which local 02:00 jumps to 03:00.</returns>
    private static Instant ChicagoSpringGapStartInstant () => Instant.FromUtc(2025, 3, 9, 8, 0, 0);

    /// <summary>
    ///   Intended RunBefore first fire: gap start minus one BCL tick (<c>2025-03-09T07:59:59.9999999Z</c>).
    /// </summary>
    /// <returns>The Absolute Chicago RunBefore pin Instant.</returns>
    private static Instant ExpectedChicagoSpringGapRunBeforeInstant () =>
        ChicagoSpringGapStartInstant() - Duration.FromTicks(1);

    /// <summary>
    ///   Next-day 02:30 CDT Instant after the gap (<c>2025-03-10T07:30:00Z</c>).
    /// </summary>
    /// <returns>The second matrix fire Instant for RunBefore / RunAfter (and the only Skip fire).</returns>
    private static Instant ExpectedChicagoNextDayTargetInstant () => Instant.FromUtc(2025, 3, 10, 7, 30, 0);

    /// <summary>
    ///   RunAfter gap-day fire Instant (gap end / late interval start, <c>2025-03-09T08:00:00Z</c>).
    /// </summary>
    /// <returns>The Absolute Chicago RunAfter gap-day pin.</returns>
    private static Instant ExpectedChicagoSpringGapRunAfterInstant () => ChicagoSpringGapStartInstant();

    /// <summary>
    ///   Fall-back RunFirst Absolute pin (<c>2025-11-02T06:30:00Z</c> / 01:30-05:00).
    /// </summary>
    /// <returns>The earlier-UTC overlap fire Instant.</returns>
    private static Instant ExpectedChicagoFallBackRunFirstInstant () => Instant.FromUtc(2025, 11, 2, 6, 30, 0);

    /// <summary>
    ///   Fall-back RunLast Absolute pin (<c>2025-11-02T07:30:00Z</c> / 01:30-06:00).
    /// </summary>
    /// <returns>The later-UTC overlap fire Instant.</returns>
    private static Instant ExpectedChicagoFallBackRunLastInstant () => Instant.FromUtc(2025, 11, 2, 7, 30, 0);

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
    ///   Runs <see cref="IPrimeTestClock.Advance(Duration)"/> on a background task and fails as a timeout if it does
    ///   not complete within <see cref="UnitTestBase.RunForTestWaitTimeout"/> (RunBefore spring-forward hang / VZ-148).
    /// </summary>
    /// <param name="clock">The clock under test.</param>
    /// <param name="advance">Virtual duration to advance.</param>
    /// <param name="cancellationToken">Test cancellation token.</param>
    /// <returns>A task that completes when Advance returns or the hang guard fails.</returns>
    private static async Task AdvanceWithHangGuardAsync (IPrimeTestClock clock, Duration advance,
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
    private static async Task AdvanceHourlyWithHangGuardAsync (IPrimeTestClock clock, Duration totalAdvance,
        CancellationToken cancellationToken)
    {
        Instant endInstant = clock.NowInstant + totalAdvance;
        Duration hourStep = Duration.FromHours(1);
        while (clock.NowInstant < endInstant)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Duration remaining = endInstant - clock.NowInstant;
            Duration step = remaining < hourStep ? remaining : hourStep;
            await AdvanceWithHangGuardAsync(clock, step, cancellationToken);
        }
    }

    /// <summary>
    ///   Records fire Instants with a hit cap that disposes the timer to stop runaway re-fire (VZ-148).
    /// </summary>
    private sealed class CappedFireRecorder
    {
        private readonly IPrimeTestClock _clock;
        private readonly object _sync = new();
        private readonly List<Instant> _fires = [];
        private IClockDayTimeTimer? _timer;
        private int _hitCount;
        private int _hitsAfterDispose;

        /// <summary>
        ///   Initializes a new instance of the <see cref="CappedFireRecorder"/> class.
        /// </summary>
        /// <param name="clock">Clock whose <see cref="IPrimeClock.NowInstant"/> is recorded on each fire.</param>
        public CappedFireRecorder (IPrimeTestClock clock)
        {
            _clock = clock;
        }

        /// <summary>
        ///   Gets the ordered fire Instants recorded before the hit cap was reached.
        /// </summary>
        public IReadOnlyList<Instant> Fires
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
        ///   Records a fire Instant; at the hit cap disposes the attached timer.
        /// </summary>
        public void OnFire ()
        {
            int hits = Interlocked.Increment(ref _hitCount);
            if (hits <= FireHitCap)
            {
                Instant fireInstant = _clock.NowInstant;
                lock (_sync)
                {
                    _fires.Add(fireInstant);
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
    ///   Registers a local 02:30 timer on a Chicago clock starting at the research Instant and returns a capped recorder.
    /// </summary>
    /// <param name="skippedTimeBehavior">Skipped-time policy under test.</param>
    /// <param name="clock">Receives the created clock.</param>
    /// <param name="timer">Receives the registered timer.</param>
    /// <param name="recorder">Receives the capped fire recorder.</param>
    /// <param name="cancellationToken">Registration cancellation token.</param>
    private static void CreateChicagoSpringGapClock (SkippedTimeBehavior skippedTimeBehavior,
        out IPrimeTestClock clock, out IClockDayTimeTimer timer, out CappedFireRecorder recorder,
        CancellationToken cancellationToken)
    {
        clock = new PrimeTestClock(ChicagoAdvanceStartInstant, ChicagoZone());
        recorder = new CappedFireRecorder(clock);
        CappedFireRecorder captureRecorder = recorder;
        DayTimeTimerOptions options = CreateSpringGapOptions(skippedTimeBehavior);
        timer = clock.RegisterTimeOfDay(TargetLocalTime, () => captureRecorder.OnFire(), cancellationToken,
            timerOptions: options);
        recorder.Attach(timer);
    }

    /// <summary>
    ///   Registers a local 01:30 timer on a Chicago clock for fall-back overlap pins and returns a capped recorder.
    /// </summary>
    /// <param name="duplicateTimeBehavior">Overlap resolution under test.</param>
    /// <param name="clock">Receives the created clock.</param>
    /// <param name="timer">Receives the registered timer.</param>
    /// <param name="recorder">Receives the capped fire recorder.</param>
    /// <param name="cancellationToken">Registration cancellation token.</param>
    private static void CreateChicagoFallBackClock (DuplicateTimeBehavior duplicateTimeBehavior,
        out IPrimeTestClock clock, out IClockDayTimeTimer timer, out CappedFireRecorder recorder,
        CancellationToken cancellationToken)
    {
        clock = new PrimeTestClock(ChicagoFallBackAdvanceStartInstant, ChicagoZone());
        recorder = new CappedFireRecorder(clock);
        CappedFireRecorder captureRecorder = recorder;
        DayTimeTimerOptions options = CreateFallBackOptions(duplicateTimeBehavior);
        timer = clock.RegisterTimeOfDay(FallBackTargetLocalTime, () => captureRecorder.OnFire(), cancellationToken,
            timerOptions: options);
        recorder.Attach(timer);
    }

    /// <summary>
    ///   Asserts recorded fires match the research Noda Absolute Instant matrix for the given behavior.
    /// </summary>
    /// <param name="skippedTimeBehavior">Skipped-time policy under test.</param>
    /// <param name="recorder">Recorder populated by Advance.</param>
    private static void AssertSpringGapMatrixFires (SkippedTimeBehavior skippedTimeBehavior, CappedFireRecorder recorder)
    {
        Instant[] expected = skippedTimeBehavior switch
        {
            SkippedTimeBehavior.Skip => [ExpectedChicagoNextDayTargetInstant()],
            SkippedTimeBehavior.RunAfter =>
            [
                ExpectedChicagoSpringGapRunAfterInstant(), ExpectedChicagoNextDayTargetInstant()
            ],
            SkippedTimeBehavior.RunBefore =>
            [
                ExpectedChicagoSpringGapRunBeforeInstant(), ExpectedChicagoNextDayTargetInstant()
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(skippedTimeBehavior), skippedTimeBehavior, null)
        };

        recorder.HitCount.Should().Be(expected.Length,
            "RunBefore spring-forward hang / VZ-148: healthy Advance must fire exactly the matrix count (not runaway).");
        recorder.Fires.Should().Equal(expected);
        recorder.HitsAfterDispose.Should().Be(0);
    }

    /// <summary>
    ///   Verifies Skip Advance across the Chicago spring gap fires once at next-day 02:30 Absolute Instant.
    /// </summary>
    /// <remarks>
    ///   Companion cell for RunBefore spring-forward hang / VZ-148; Skip must stay green on unfixed code.
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalChicagoSpringGapSkip_Advance48Hours_FiresNextDayTargetOnly ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateChicagoSpringGapClock(SkippedTimeBehavior.Skip, out IPrimeTestClock clock, out IClockDayTimeTimer timer,
            out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceWithHangGuardAsync(clock, Duration.FromHours(48), cancellationToken);
            AssertSpringGapMatrixFires(SkippedTimeBehavior.Skip, recorder);
        }
    }

    /// <summary>
    ///   Verifies RunAfter Advance across the Chicago spring gap fires at gap end then next-day 02:30.
    /// </summary>
    /// <remarks>
    ///   Companion cell for RunBefore spring-forward hang / VZ-148; RunAfter must stay green on unfixed code.
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalChicagoSpringGapRunAfter_Advance48Hours_FiresGapEndThenNextDay ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateChicagoSpringGapClock(SkippedTimeBehavior.RunAfter, out IPrimeTestClock clock,
            out IClockDayTimeTimer timer, out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceWithHangGuardAsync(clock, Duration.FromHours(48), cancellationToken);
            AssertSpringGapMatrixFires(SkippedTimeBehavior.RunAfter, recorder);
        }
    }

    /// <summary>
    ///   Verifies RunBefore Advance 48 h across the Chicago spring gap fires gap-start-minus-one-tick then next-day 02:30.
    /// </summary>
    /// <remarks>
    ///   Added for the RunBefore spring-forward hang / VZ-148. On unfixed <c>Duration.Epsilon</c> scheduling this
    ///   must fail (hang-guard timeout and/or runaway hit cap without healthy two-fire completion).
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalChicagoSpringGapRunBefore_Advance48Hours_FiresTickBeforeGapThenNextDay ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateChicagoSpringGapClock(SkippedTimeBehavior.RunBefore, out IPrimeTestClock clock,
            out IClockDayTimeTimer timer, out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceWithHangGuardAsync(clock, Duration.FromHours(48), cancellationToken);
            AssertSpringGapMatrixFires(SkippedTimeBehavior.RunBefore, recorder);
        }
    }

    /// <summary>
    ///   Verifies RunBefore hourly-step Advance across the Chicago spring gap yields the same Absolute fire Instants.
    /// </summary>
    /// <remarks>
    ///   Added for the RunBefore spring-forward hang / VZ-148. Proves the hang is not unique to a single large Advance.
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalChicagoSpringGapRunBefore_AdvanceHourlySteps_FiresTickBeforeGapThenNextDay ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateChicagoSpringGapClock(SkippedTimeBehavior.RunBefore, out IPrimeTestClock clock,
            out IClockDayTimeTimer timer, out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceHourlyWithHangGuardAsync(clock, Duration.FromHours(48), cancellationToken);
            AssertSpringGapMatrixFires(SkippedTimeBehavior.RunBefore, recorder);
        }
    }

    /// <summary>
    ///   Verifies Skip hourly-step Advance still yields the single next-day Absolute fire Instant.
    /// </summary>
    /// <remarks>
    ///   Companion cell for RunBefore spring-forward hang / VZ-148 matrix (Skip stays green).
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalChicagoSpringGapSkip_AdvanceHourlySteps_FiresNextDayTargetOnly ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateChicagoSpringGapClock(SkippedTimeBehavior.Skip, out IPrimeTestClock clock, out IClockDayTimeTimer timer,
            out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceHourlyWithHangGuardAsync(clock, Duration.FromHours(48), cancellationToken);
            AssertSpringGapMatrixFires(SkippedTimeBehavior.Skip, recorder);
        }
    }

    /// <summary>
    ///   Verifies Advance that lands exactly on the intended RunBefore fire tick still reaches healthy matrix fires.
    /// </summary>
    /// <remarks>
    ///   Added for the RunBefore spring-forward hang / VZ-148. Exercises due-at-exact-tick dispatch; unfixed code may
    ///   hang on subsequent recompute (hang guard applies).
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalChicagoSpringGapRunBefore_AdvanceLandsOnFireTick_FiresTickBeforeGapThenNextDay ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        Instant start = Instant.FromUtc(2025, 3, 9, 7, 0, 0);
        Instant fireTick = ExpectedChicagoSpringGapRunBeforeInstant();
        IPrimeTestClock clock = new PrimeTestClock(start, ChicagoZone());
        CappedFireRecorder recorder = new(clock);
        DayTimeTimerOptions options = CreateSpringGapOptions(SkippedTimeBehavior.RunBefore);
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(TargetLocalTime, () => recorder.OnFire(),
            cancellationToken, timerOptions: options);
        recorder.Attach(timer);

        Duration toFireTick = fireTick - start;
        await AdvanceWithHangGuardAsync(clock, toFireTick, cancellationToken);
        Instant afterGapWindow = ExpectedChicagoNextDayTargetInstant() + Duration.FromHours(1);
        Duration remainder = afterGapWindow - clock.NowInstant;
        if (remainder > Duration.Zero)
        {
            await AdvanceWithHangGuardAsync(clock, remainder, cancellationToken);
        }

        AssertSpringGapMatrixFires(SkippedTimeBehavior.RunBefore, recorder);
    }

    /// <summary>
    ///   Verifies starting after the gap-day RunBefore fire schedules the next-day 02:30 Absolute Instant only.
    /// </summary>
    /// <remarks>
    ///   Edge for RunBefore spring-forward hang / VZ-148: when the gap-day sub-tick due is never scheduled, Advance
    ///   must complete with a single next-day fire even on unfixed product code.
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalChicagoSpringGapRunBefore_StartAfterGapDayFire_Advance_FiresNextDayOnly ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        Instant start = Instant.FromUtc(2025, 3, 9, 9, 0, 0);
        IPrimeTestClock clock = new PrimeTestClock(start, ChicagoZone());
        CappedFireRecorder recorder = new(clock);
        DayTimeTimerOptions options = CreateSpringGapOptions(SkippedTimeBehavior.RunBefore);
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(TargetLocalTime, () => recorder.OnFire(),
            cancellationToken, timerOptions: options);
        recorder.Attach(timer);

        Instant end = ExpectedChicagoNextDayTargetInstant() + Duration.FromHours(1);
        await AdvanceWithHangGuardAsync(clock, end - start, cancellationToken);

        recorder.HitCount.Should().Be(1);
        recorder.Fires.Should().Equal(ExpectedChicagoNextDayTargetInstant());
        recorder.HitsAfterDispose.Should().Be(0);
    }

    /// <summary>
    ///   Verifies dispose-at-hit-cap stops further RunBefore re-fires during a spring-gap Advance (hang guard C5).
    /// </summary>
    /// <remarks>
    ///   Added for the RunBefore spring-forward hang / VZ-148 so a runaway cannot burn CPU/memory unbounded in CI.
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalChicagoSpringGapRunBefore_Advance_DisposeAtHitCap_StopsFurtherFires ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateChicagoSpringGapClock(SkippedTimeBehavior.RunBefore, out IPrimeTestClock clock,
            out IClockDayTimeTimer timer, out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            try
            {
                await AdvanceWithHangGuardAsync(clock, Duration.FromHours(48), cancellationToken);
            }
            catch (TimeoutException)
            {
                // Hang-guard timeout is acceptable red proof; healthy completion is not required for this Fact.
            }

            recorder.HitCount.Should().BeGreaterThanOrEqualTo(FireHitCap,
                "unfixed RunBefore must re-fire until the hit cap (RunBefore spring-forward hang / VZ-148).");

            int hitsAtCapObservation = recorder.HitCount;
            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
            recorder.HitCount.Should().Be(hitsAtCapObservation,
                "dispose-at-cap must stop further fires (RunBefore spring-forward hang / VZ-148 hang guard).");
            recorder.HitsAfterDispose.Should().Be(0);
        }
    }

    /// <summary>
    ///   Verifies RunFirst Advance across the Chicago fall-back overlap fires once at the earlier Absolute Instant.
    /// </summary>
    /// <remarks>
    ///   Documents unchanged fall-back / DuplicateTimeBehavior.RunFirst scheduling (C4); companion pin for VZ-148.
    ///   Uses 24 h so the Advance crosses the overlap day without the following day's 01:30.
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalChicagoFallBackRunFirst_AdvanceAcrossOverlap_FiresEarlierOverlapInstant ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateChicagoFallBackClock(DuplicateTimeBehavior.RunFirst, out IPrimeTestClock clock,
            out IClockDayTimeTimer timer, out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceWithHangGuardAsync(clock, Duration.FromHours(24), cancellationToken);

            recorder.HitCount.Should().Be(1);
            recorder.Fires.Should().Equal(ExpectedChicagoFallBackRunFirstInstant());
            recorder.HitsAfterDispose.Should().Be(0);
        }
    }

    /// <summary>
    ///   Verifies RunLast Advance across the Chicago fall-back overlap fires once at the later Absolute Instant.
    /// </summary>
    /// <remarks>
    ///   Documents unchanged fall-back / DuplicateTimeBehavior.RunLast scheduling (C4); companion pin for VZ-148.
    ///   Uses 24 h so the Advance crosses the overlap day without the following day's 01:30.
    /// </remarks>
    [Fact]
    public async Task RegisterTimeOfDay_LocalChicagoFallBackRunLast_AdvanceAcrossOverlap_FiresLaterOverlapInstant ()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CreateChicagoFallBackClock(DuplicateTimeBehavior.RunLast, out IPrimeTestClock clock,
            out IClockDayTimeTimer timer, out CappedFireRecorder recorder, cancellationToken);
        using (timer)
        {
            await AdvanceWithHangGuardAsync(clock, Duration.FromHours(24), cancellationToken);

            recorder.HitCount.Should().Be(1);
            recorder.Fires.Should().Equal(ExpectedChicagoFallBackRunLastInstant());
            recorder.HitsAfterDispose.Should().Be(0);
        }
    }
}
