// Copyright (c) Kevin Zehrer
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Diagnostics.CodeAnalysis;
using System.Reflection;

using AwesomeAssertions;

using KZDev.PrimeTime.Tests;

using NodaTime;
using NodaTime.Testing;
// ReSharper disable AccessToDisposedClosure

namespace KZDev.PrimeTime.UnitTests;

/// <summary>
///   Unit tests for Noda <see cref="ClockDayTimeTimerRegistration"/> behavior exposed through
///   <see cref="IClockDayTimeTimer"/> (elapsed / time-until-next metrics, dynamic
///   <see cref="IClockDayTimeTimer.Change(LocalTime)"/>, <see cref="ConcurrentTriggerProcessing"/> overlap
///   handling, async callback completion paths, and <see cref="IClockDayTimeTimer.Start"/>), including UTC
///   calendar-day scheduling constructed without <c>System.TimeOnly</c> APIs so the same scenarios run when the
///   library is consumed from <c>netstandard2.0</c> (for example under the unit test
///   <c>net481</c> target).
/// </summary>
[ExcludeFromCodeCoverage]
[Collection(WallClockRealtimeTimersCollection.Name)]
public class UsingClockDayTimeTimerRegistration : UnitTestBase
{
    /// <summary>
    ///   Initializes a new instance of the <see cref="UsingClockDayTimeTimerRegistration"/> class.
    /// </summary>
    /// <param name="xUnitTestOutputHelper">The xUnit test output helper.</param>
    public UsingClockDayTimeTimerRegistration (ITestOutputHelper xUnitTestOutputHelper)
        : base(xUnitTestOutputHelper)
    {
    }

    /// <summary>
    ///   Verifies <see cref="IDayTimeTimer.ElapsedTime"/> is <c>-1</c> before any callback has started.
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_Local_BeforeFirstFire_ElapsedTime_IsNegativeOne ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        IPrimeClock clock = new PrimeClock(new FakeClock(utcNow), DateTimeZone.Utc);
        LocalTime target = new(18, 0, 0);
        using IClockDayTimeTimer registration = clock.RegisterTimeOfDay(target,
            static _ => { },
            TestContext.Current.CancellationToken);
        registration.ElapsedTime.Should().Be(-1L);
    }

    /// <summary>
    ///   Verifies <see cref="IDayTimeTimer.ElapsedTime"/> is <c>0</c> while a synchronous callback is executing,
    ///   even after the virtual clock advances inside the callback (pressures <c>CallbacksRunning &gt; 0</c>).
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_Local_InsideSyncCallback_ElapsedTime_IsZero ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        LocalTime target = new(18, 0, 0);
        long observedElapsedInsideCallback = -2;
        using IClockDayTimeTimer registration = clock.RegisterTimeOfDay(target,
            context =>
            {
                IClockDayTimeTimer dayTimer = (IClockDayTimeTimer)context.Registration;
                fake.Advance(Duration.FromMilliseconds(250));
                observedElapsedInsideCallback = dayTimer.ElapsedTime;
            },
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        observedElapsedInsideCallback.Should().Be(0L);
    }

    /// <summary>
    ///   Verifies <see cref="IDayTimeTimer.ElapsedTime"/> reflects milliseconds since the last callback start after
    ///   the virtual clock advances.
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_Local_AfterCallbackAndClockAdvance_ElapsedTime_IsPositive ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        LocalTime target = new(18, 0, 0);
        using IClockDayTimeTimer registration = clock.RegisterTimeOfDay(target,
            static _ => { },
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        fake.Advance(Duration.FromMilliseconds(150));
        registration.ElapsedTime.Should().BeGreaterThanOrEqualTo(100L).And.BeLessThanOrEqualTo(300L);
    }

    /// <summary>
    ///   Verifies <see cref="IDayTimeTimer.TimeUntilNextCallback"/> is <c>0</c> when the stored next-fire instant is
    ///   not after the current virtual instant (no timer tick required).
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_Local_NextFireInstantInPast_TimeUntilNext_IsZero ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        LocalTime target = new(14, 0, 0);
        using IClockDayTimeTimer registration = clock.RegisterTimeOfDay(target,
            static _ => { },
            TestContext.Current.CancellationToken);
        registration.TimeUntilNextCallback.Should().BeGreaterThan(0L);
        fake.Advance(Duration.FromHours(6));
        registration.TimeUntilNextCallback.Should().Be(0L);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Change(LocalTime)"/> while the registration is enabled reschedules so
    ///   <see cref="IDayTimeTimer.TimeUntilNextCallback"/> reflects the new target.
    /// </summary>
    [Fact]
    public void Change_LocalTimeOfDayWhileEnabled_TimeUntilNextReflectsNewTarget ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        IPrimeClock clock = new PrimeClock(new FakeClock(utcNow), DateTimeZone.Utc);
        LocalTime initialTarget = new(18, 0, 0);
        using IClockDayTimeTimer registration = clock.RegisterTimeOfDay(initialTarget,
            static _ => { },
            TestContext.Current.CancellationToken);
        long beforeChange = registration.TimeUntilNextCallback;
        LocalTime newTarget = new(20, 0, 0);
        bool changed = registration.Change(newTarget);
        changed.Should().BeTrue();
        long afterChange = registration.TimeUntilNextCallback;
        afterChange.Should().BeGreaterThan(beforeChange);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Change(LocalTime)"/> returns <c>false</c> after the registration is
    ///   disposed.
    /// </summary>
    [Fact]
    public void Change_AfterDispose_ReturnsFalse ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        IPrimeClock clock = new PrimeClock(new FakeClock(utcNow), DateTimeZone.Utc);
        LocalTime target = new(18, 0, 0);
        IClockDayTimeTimer registration = clock.RegisterTimeOfDay(target,
            static _ => { },
            TestContext.Current.CancellationToken);
        registration.Dispose();
        bool changed = registration.Change(new LocalTime(19, 0, 0));
        changed.Should().BeFalse();
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Change(LocalTime)"/> returns <c>false</c> after
    ///   <see cref="IClockTimer.Cancel"/> is called.
    /// </summary>
    [Fact]
    public void Change_AfterCancel_ReturnsFalse ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        IPrimeClock clock = new PrimeClock(new FakeClock(utcNow), DateTimeZone.Utc);
        LocalTime target = new(18, 0, 0);
        IClockDayTimeTimer registration = clock.RegisterTimeOfDay(target,
            static _ => { },
            TestContext.Current.CancellationToken);
        registration.Cancel();
        bool changed = registration.Change(new LocalTime(19, 0, 0));
        changed.Should().BeFalse();
    }

    /// <summary>
    ///   Verifies UTC calendar-day scheduling moves to the next UTC day when the current instant is already past
    ///   today's nominal fire (delay math in the UTC branch of the registration).
    /// </summary>
    [Fact]
    public void UtcSchedule_AfterTodaysTarget_TimeUntilNext_TargetsTomorrowsOccurrence ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 14, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        LocalTime targetUtc = new(12, 0, 0);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            targetUtc,
            TimerCallbackKind.SimpleAction,
            (Action)(static () => { }),
            null,
            null,
            TestContext.Current.CancellationToken);
        Instant nextExpected = Instant.FromUtc(2025, 6, 16, 12, 0, 0);
        Duration expectedDelay = nextExpected - utcNow;
        long expectedMs = (long)expectedDelay.TotalMilliseconds;
        registration.TimeUntilNextCallback.Should()
            .BeInRange(expectedMs - VirtualClockTimerAssertionToleranceMilliseconds,
                expectedMs + VirtualClockTimerAssertionToleranceMilliseconds);
    }

    /// <summary>
    ///   Verifies a UTC day-time registration that receives a timer tick slightly before today's nominal fire, while
    ///   the callback start is recorded in the same engine pass, rolls the next schedule to the next UTC calendar day
    ///   instead of re-arming the same date with a tiny delay (exact next-UTC-day delay).
    /// </summary>
    [Fact]
    public void UtcSchedule_EarlyTickSameEnginePass_TimeUntilNext_SkipsToNextUtcDay ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 11, 59, 59) + Duration.FromMilliseconds(900);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        LocalTime targetUtc = new(12, 0, 0);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            targetUtc,
            TimerCallbackKind.SimpleAction,
            (Action)(static () => { }),
            null,
            null,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        onTimerTick.Invoke(registration, [null]);
        Instant nextExpected = Instant.FromUtc(2025, 6, 16, 12, 0, 0);
        long expectedMs = (long)(nextExpected - utcNow).TotalMilliseconds;
        registration.TimeUntilNextCallback.Should()
            .BeInRange(expectedMs - VirtualClockTimerAssertionToleranceMilliseconds,
                expectedMs + VirtualClockTimerAssertionToleranceMilliseconds);
    }

    /// <summary>
    ///   Verifies <see cref="IDayTimeTimer.ElapsedTime"/> is <c>-1</c> before any callback for a UTC-scheduled
    ///   registration created without <c>System.TimeOnly</c> surface APIs.
    /// </summary>
    [Fact]
    public void UtcSchedule_BeforeFirstFire_ElapsedTime_IsNegativeOne ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        IPrimeClock clock = new PrimeClock(new FakeClock(utcNow), DateTimeZone.Utc);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(18, 0, 0),
            TimerCallbackKind.SimpleAction,
            (Action)(static () => { }),
            null,
            null,
            TestContext.Current.CancellationToken);
        registration.ElapsedTime.Should().Be(-1L);
    }

    /// <summary>
    ///   Verifies <see cref="IDayTimeTimer.ElapsedTime"/> is <c>0</c> inside a synchronous UTC-scheduled callback
    ///   tick even after the virtual clock advances (pressures <c>CallbacksRunning &gt; 0</c>).
    /// </summary>
    [Fact]
    public void UtcSchedule_InsideSyncCallback_ElapsedTime_IsZero ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        long observedElapsedInsideCallback = -2;
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(18, 0, 0),
            TimerCallbackKind.ContextAction,
            (Action<ClockTimerCallbackContext>)(context =>
            {
                IClockDayTimeTimer dayTimer = (IClockDayTimeTimer)context.Registration;
                fake.Advance(Duration.FromMilliseconds(250));
                observedElapsedInsideCallback = dayTimer.ElapsedTime;
            }),
            null,
            null,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        observedElapsedInsideCallback.Should().Be(0L);
    }

    /// <summary>
    ///   Verifies <see cref="IDayTimeTimer.ElapsedTime"/> increases after a UTC-scheduled tick when the virtual clock
    ///   advances.
    /// </summary>
    [Fact]
    public void UtcSchedule_AfterCallbackAndClockAdvance_ElapsedTime_IsPositive ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(18, 0, 0),
            TimerCallbackKind.SimpleAction,
            (Action)(static () => { }),
            null,
            null,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        fake.Advance(Duration.FromMilliseconds(150));
        registration.ElapsedTime.Should().BeGreaterThanOrEqualTo(100L).And.BeLessThanOrEqualTo(300L);
    }

    /// <summary>
    ///   Verifies <see cref="IDayTimeTimer.ElapsedTime"/> is <c>0</c> immediately after a UTC-scheduled sync callback
    ///   when the virtual clock has not advanced (last callback start is not strictly before <c>now</c>).
    /// </summary>
    [Fact]
    public void UtcSchedule_ImmediatelyAfterCallbackWithoutClockAdvance_ElapsedTime_IsZero ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(18, 0, 0),
            TimerCallbackKind.SimpleAction,
            (Action)(static () => { }),
            null,
            null,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        registration.ElapsedTime.Should().Be(0L);
    }

    /// <summary>
    ///   Verifies <see cref="IDayTimeTimer.TimeUntilNextCallback"/> becomes <c>0</c> when the stored next-fire instant
    ///   is no longer strictly after <c>now</c> for a UTC-scheduled registration.
    /// </summary>
    [Fact]
    public void UtcSchedule_NextFireInstantInPast_TimeUntilNext_IsZero ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(14, 0, 0),
            TimerCallbackKind.SimpleAction,
            (Action)(static () => { }),
            null,
            null,
            TestContext.Current.CancellationToken);
        registration.TimeUntilNextCallback.Should().BeGreaterThan(0L);
        fake.Advance(Duration.FromHours(6));
        registration.TimeUntilNextCallback.Should().Be(0L);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Change(LocalTime)"/> on a UTC calendar-day registration reschedules from
    ///   tomorrow's prior target to a later wall time that still falls on the current UTC calendar day.
    /// </summary>
    [Fact]
    public void UtcSchedule_Change_LocalTimeWhileEnabled_TimeUntilNextReflectsNewTarget ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 12, 30, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(12, 0, 0),
            TimerCallbackKind.SimpleAction,
            (Action)(static () => { }),
            null,
            null,
            TestContext.Current.CancellationToken);
        long beforeChange = registration.TimeUntilNextCallback;
        beforeChange.Should().BeGreaterThan((long)Duration.FromHours(20).TotalMilliseconds);
        bool changed = registration.Change(new LocalTime(13, 0, 0));
        changed.Should().BeTrue();
        long afterChange = registration.TimeUntilNextCallback;
        long expectedThirtyMinutesMs = (long)Duration.FromMinutes(30).TotalMilliseconds;
        afterChange.Should()
            .BeInRange(expectedThirtyMinutesMs - VirtualClockTimerAssertionToleranceMilliseconds,
                expectedThirtyMinutesMs + VirtualClockTimerAssertionToleranceMilliseconds);
    }

    /// <summary>
    ///   Millisecond wall-clock budget for thread synchronization waits in callback-overlap tests.
    /// </summary>
    private static readonly TimeSpan ThreadSyncWaitMargin = TimeSpan.FromSeconds(5);

    /// <summary>
    ///   Verifies that <see cref="TimerCallbackKind.ContextActionWithToken"/> passes the registration
    ///   cancellation token into the user callback when <c>OnTimerTick</c> runs.
    /// </summary>
    [Fact]
    public void UtcSchedule_OnTimerTick_ContextActionWithToken_PassesRegistrationCancellationToken ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        LocalTime targetUtc = new(18, 0, 0);
        using ManualResetEventSlim done = new(false);
        using CancellationTokenSource cts = new();
        CancellationToken? receivedToken = null;
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            targetUtc,
            TimerCallbackKind.ContextActionWithToken,
            (Action<ClockTimerCallbackContext, CancellationToken>)((_, ct) =>
            {
                receivedToken = ct;
                done.Set();
            }),
            null,
            null,
            cts.Token);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        done.Wait(ThreadSyncWaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        receivedToken.Should().NotBeNull();
        receivedToken!.Value.Should().Be(cts.Token);
    }

#pragma warning disable xUnit1031 // Overlap tests host OnTimerTick on a worker; parent thread drives the second tick and release.
#pragma warning disable xUnit1051 // Coordination waits use CancellationToken.None so test teardown cannot strand callbacks before release.

    /// <summary>
    ///   Verifies that with <see cref="ConcurrentTriggerProcessing.Skip"/>, a second <c>OnTimerTick</c>
    ///   while the first callback is still running does not run the user callback again for that overlap.
    /// </summary>
    [Fact]
    public void UtcSchedule_ConcurrentSkip_OverlappingOnTimerTick_SecondCallbackSkipped ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        LocalTime targetUtc = new(18, 0, 0);
        DayTimeTimerOptions options = new()
        {
            ConcurrentTriggerProcessing = ConcurrentTriggerProcessing.Skip
        };
        using CallbackAssertionCapture callbackAssertions = new();
        using ManualResetEventSlim enteredFirstCallback = new(false);
        using ManualResetEventSlim releaseFirstCallback = new(false);
        using ManualResetEventSlim firstCallbackExited = new(false);
        int invokeCount = 0;

        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            targetUtc,
            TimerCallbackKind.SimpleAction,
            (Action)CallbackAction,
            null,
            options,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        Task firstTickWork = Task.Run(() => onTimerTick.Invoke(registration, [null]));
        enteredFirstCallback.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        onTimerTick.Invoke(registration, [null]);
        releaseFirstCallback.Set();
        firstCallbackExited.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        firstTickWork.Wait(ThreadSyncWaitMargin).Should().BeTrue();
        Volatile.Read(ref invokeCount).Should().Be(1);
        callbackAssertions.ThrowIfRecorded();
        return;

        void CallbackAction ()
        {
            // ReSharper disable once AccessToModifiedClosure
            if (Interlocked.Increment(ref invokeCount) != 1)
            {
                return;
            }

            enteredFirstCallback.Set();
            callbackAssertions.Record(() =>
                releaseFirstCallback.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue());
            firstCallbackExited.Set();
        }
    }

    /// <summary>
    ///   Verifies that with <see cref="ConcurrentTriggerProcessing.RunSequentially"/>, a second
    ///   <c>OnTimerTick</c> while the first callback is still running defers work and the registration
    ///   eventually runs the deferred callback (exercising <c>ProcessCallback</c>).
    /// </summary>
    [Fact]
    public void UtcSchedule_ConcurrentRunSequentially_OverlappingOnTimerTick_DeferredCallbackRuns ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        LocalTime targetUtc = new(18, 0, 0);
        DayTimeTimerOptions options = new()
        {
            ConcurrentTriggerProcessing = ConcurrentTriggerProcessing.RunSequentially
        };
        using CallbackAssertionCapture callbackAssertions = new();
        using ManualResetEventSlim enteredFirstCallback = new(false);
        using ManualResetEventSlim releaseFirstCallback = new(false);
        int invokeCount = 0;

        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            targetUtc,
            TimerCallbackKind.SimpleAction,
            (Action)CallbackAction,
            null,
            options,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        Task firstTickWork = Task.Run(() => onTimerTick.Invoke(registration, [null]));
        enteredFirstCallback.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        onTimerTick.Invoke(registration, [null]);
        releaseFirstCallback.Set();
        SpinWait.SpinUntil(() => Volatile.Read(ref invokeCount) >= 2, ThreadSyncWaitMargin).Should().BeTrue();
        firstTickWork.Wait(ThreadSyncWaitMargin).Should().BeTrue();
        Volatile.Read(ref invokeCount).Should().Be(2);
        callbackAssertions.ThrowIfRecorded();
        return;

        void CallbackAction ()
        {
            if (Interlocked.Increment(ref invokeCount) != 1)
            {
                return;
            }

            enteredFirstCallback.Set();
            callbackAssertions.Record(() =>
                releaseFirstCallback.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue());
        }
    }

    /// <summary>
    ///   Verifies that <see cref="TimerCallbackKind.SimpleAsync"/> with a synchronously completed
    ///   <see cref="ValueTask"/> runs the synchronous completion loop in <c>RunAsync</c> twice when a
    ///   sequential run is pending after an overlapping tick.
    /// </summary>
    [Fact]
    public void UtcSchedule_SimpleAsync_SyncCompleteWithPendingSequential_InvokesTwiceInOneRunAsync ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        LocalTime targetUtc = new(18, 0, 0);
        DayTimeTimerOptions options = new()
        {
            ConcurrentTriggerProcessing = ConcurrentTriggerProcessing.RunSequentially
        };
        using CallbackAssertionCapture callbackAssertions = new();
        using ManualResetEventSlim innerStarted = new(false);
        using ManualResetEventSlim allowSecondTick = new(false);
        int callCount = 0;

        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            targetUtc,
            TimerCallbackKind.SimpleAsync,
            (Func<CancellationToken, ValueTask>)CallbackFunc,
            null,
            options,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        Task firstTickWork = Task.Run(() => onTimerTick.Invoke(registration, [null]));
        innerStarted.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        onTimerTick.Invoke(registration, [null]);
        allowSecondTick.Set();
        SpinWait.SpinUntil(() => Volatile.Read(ref callCount) >= 2, ThreadSyncWaitMargin).Should().BeTrue();
        firstTickWork.Wait(ThreadSyncWaitMargin).Should().BeTrue();
        Volatile.Read(ref callCount).Should().Be(2);
        callbackAssertions.ThrowIfRecorded();
        return;

        ValueTask CallbackFunc (CancellationToken _)
        {
            int newCount = Interlocked.Increment(ref callCount);
            if (newCount != 1)
            {
                return default;
            }

            innerStarted.Set();
            callbackAssertions.Record(() =>
                allowSecondTick.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue());

            return default;
        }
    }

    /// <summary>
    ///   Verifies that <see cref="TimerCallbackKind.ContextAsync"/> with
    ///   <see cref="ConcurrentTriggerProcessing.RunSequentially"/>, when a second tick arrives while the
    ///   first callback is still incomplete, eventually runs the deferred callback (async completion and
    ///   <c>Task.Run</c> continuation path).
    /// </summary>
    [Fact]
    public void UtcSchedule_ContextAsync_OverlappingOnTimerTickWhileIncomplete_RunsDeferredCallback ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        LocalTime targetUtc = new(18, 0, 0);
        DayTimeTimerOptions options = new()
        {
            ConcurrentTriggerProcessing = ConcurrentTriggerProcessing.RunSequentially
        };
        using CallbackAssertionCapture callbackAssertions = new();
        using ManualResetEventSlim enteredAsyncBody = new(false);
        using ManualResetEventSlim allowSecondTick = new(false);
        int enteredCount = 0;

        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            targetUtc,
            TimerCallbackKind.ContextAsync,
            (Func<ClockTimerCallbackContext, CancellationToken, ValueTask>)CallbackFunc,
            null,
            options,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        Task firstTickWork = Task.Run(() => onTimerTick.Invoke(registration, [null]));
        enteredAsyncBody.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        onTimerTick.Invoke(registration, [null]);
        allowSecondTick.Set();
        SpinWait.SpinUntil(() => Volatile.Read(ref enteredCount) >= 2, ThreadSyncWaitMargin).Should().BeTrue();
        firstTickWork.Wait(ThreadSyncWaitMargin).Should().BeTrue();
        Volatile.Read(ref enteredCount).Should().Be(2);
        callbackAssertions.ThrowIfRecorded();
        return;

        async ValueTask CallbackFunc (ClockTimerCallbackContext _, CancellationToken ct)
        {
            if (Interlocked.Increment(ref enteredCount) != 1)
            {
                return;
            }

            enteredAsyncBody.Set();
            callbackAssertions.Record(() =>
                allowSecondTick.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue());
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    ///   Verifies Cancel while a SimpleAsync callback is incomplete suppresses further user invokes after completion.
    /// </summary>
    [Fact]
    public void UtcSchedule_SimpleAsync_CancelWhileIncomplete_DoesNotInvokeFurther ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        using ManualResetEventSlim enteredAsyncBody = new(false);
        TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int invokeCount = 0;
        Func<CancellationToken, ValueTask> run = async _ =>
        {
            Interlocked.Increment(ref invokeCount);
            enteredAsyncBody.Set();
            await completion.Task.ConfigureAwait(false);
        };
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(18, 0, 0),
            TimerCallbackKind.SimpleAsync,
            run,
            null,
            null,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        Task firstTickWork = Task.Run(() => onTimerTick.Invoke(registration, [null]));
        enteredAsyncBody.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        registration.Cancel();
        completion.SetResult(true);
        firstTickWork.Wait(ThreadSyncWaitMargin).Should().BeTrue();
        SpinWait.SpinUntil(() => !registration.CallbacksProcessing, ThreadSyncWaitMargin).Should().BeTrue();
        onTimerTick.Invoke(registration, [null]);
        Volatile.Read(ref invokeCount).Should().Be(1);
        registration.State.Should().Be(TimerState.Cancelled);
    }

    /// <summary>
    ///   Verifies Dispose while a ContextAsync callback is incomplete suppresses further user invokes after completion.
    /// </summary>
    [Fact]
    public void UtcSchedule_ContextAsync_DisposeWhileIncomplete_DoesNotInvokeFurther ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        using ManualResetEventSlim enteredAsyncBody = new(false);
        TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int invokeCount = 0;
        Func<ClockTimerCallbackContext, CancellationToken, ValueTask> run = async (_, _) =>
        {
            Interlocked.Increment(ref invokeCount);
            enteredAsyncBody.Set();
            await completion.Task.ConfigureAwait(false);
        };
        IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(18, 0, 0),
            TimerCallbackKind.ContextAsync,
            run,
            null,
            null,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        Task firstTickWork = Task.Run(() => onTimerTick.Invoke(registration, [null]));
        enteredAsyncBody.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        registration.Dispose();
        completion.SetResult(true);
        firstTickWork.Wait(ThreadSyncWaitMargin).Should().BeTrue();
        SpinWait.SpinUntil(() => registration.State == TimerState.Disposed && !registration.CallbacksProcessing,
            ThreadSyncWaitMargin).Should().BeTrue();
        onTimerTick.Invoke(registration, [null]);
        Volatile.Read(ref invokeCount).Should().Be(1);
        registration.State.Should().Be(TimerState.Disposed);
    }

    /// <summary>
    ///   Verifies Cancel while SimpleAsync sync-complete work is blocked with a pending sequential run suppresses
    ///   the deferred second invoke after the first callback returns.
    /// </summary>
    [Fact]
    public void UtcSchedule_SimpleAsync_CancelWithPendingSequential_DoesNotInvokeSecondTime ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        DayTimeTimerOptions options = new()
        {
            ConcurrentTriggerProcessing = ConcurrentTriggerProcessing.RunSequentially
        };
        using CallbackAssertionCapture callbackAssertions = new();
        using ManualResetEventSlim innerStarted = new(false);
        using ManualResetEventSlim allowFirstComplete = new(false);
        int callCount = 0;
        Func<CancellationToken, ValueTask> run = _ =>
        {
            int n = Interlocked.Increment(ref callCount);
            if (n != 1)
            {
                return default;
            }

            innerStarted.Set();
            callbackAssertions.Record(() =>
                allowFirstComplete.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue());
            return default;
        };
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(18, 0, 0),
            TimerCallbackKind.SimpleAsync,
            run,
            null,
            options,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        Task firstTickWork = Task.Run(() => onTimerTick.Invoke(registration, [null]));
        innerStarted.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        onTimerTick.Invoke(registration, [null]);
        registration.Cancel();
        allowFirstComplete.Set();
        firstTickWork.Wait(ThreadSyncWaitMargin).Should().BeTrue();
        SpinWait.SpinUntil(() => !registration.CallbacksProcessing, ThreadSyncWaitMargin).Should().BeTrue();
        Volatile.Read(ref callCount).Should().Be(1);
        callbackAssertions.ThrowIfRecorded();
    }

#pragma warning restore xUnit1051
#pragma warning restore xUnit1031

    /// <summary>
    ///   Verifies Local vs Utc day-time registrations against a FakeClock whose local zone is non-UTC use
    ///   the matching schedule basis so <see cref="IDayTimeTimer.TimeUntilNextCallback"/> differs.
    /// </summary>
    [Fact]
    public void LocalVsUtc_NonUtcZone_TimeUntilNextUsesMatchingBasis ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 12, 0, 0);
        FakeClock fake = new(utcNow);
        DateTimeZone localZone = DateTimeZone.ForOffset(Offset.FromHours(3));
        IPrimeClock clock = new PrimeClock(fake, localZone);
        LocalTime target = new(18, 0, 0);
        using IClockDayTimeTimer utcRegistration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            target,
            TimerCallbackKind.SimpleAction,
            (Action)(static () => { }),
            null,
            null,
            TestContext.Current.CancellationToken);
        using IClockDayTimeTimer localRegistration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: false,
            target,
            TimerCallbackKind.SimpleAction,
            (Action)(static () => { }),
            null,
            null,
            TestContext.Current.CancellationToken);
        long expectedUtcMs = (long)Duration.FromHours(6).TotalMilliseconds;
        long expectedLocalMs = (long)Duration.FromHours(3).TotalMilliseconds;
        utcRegistration.TimeUntilNextCallback.Should()
            .BeInRange(expectedUtcMs - VirtualClockTimerAssertionToleranceMilliseconds,
                expectedUtcMs + VirtualClockTimerAssertionToleranceMilliseconds);
        localRegistration.TimeUntilNextCallback.Should()
            .BeInRange(expectedLocalMs - VirtualClockTimerAssertionToleranceMilliseconds,
                expectedLocalMs + VirtualClockTimerAssertionToleranceMilliseconds);
        utcRegistration.TimeUntilNextCallback.Should().BeGreaterThan(localRegistration.TimeUntilNextCallback);
    }

    /// <summary>
    ///   Verifies <see cref="IClockTimer.Stop"/> then a further <c>OnTimerTick</c> does not invoke the user callback
    ///   and leaves the registration disabled.
    /// </summary>
    [Fact]
    public void UtcSchedule_StopThenOnTimerTick_DoesNotInvoke ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        int invokeCount = 0;
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(18, 0, 0),
            TimerCallbackKind.SimpleAction,
            (Action)(() => Interlocked.Increment(ref invokeCount)),
            null,
            null,
            TestContext.Current.CancellationToken);
        registration.Stop().Should().BeTrue();
        registration.State.Should().Be(TimerState.Disabled);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        Volatile.Read(ref invokeCount).Should().Be(0);
        registration.State.Should().Be(TimerState.Disabled);
    }

    /// <summary>
    ///   Verifies <see cref="IClockTimer.Cancel"/> then a further <c>OnTimerTick</c> does not invoke and
    ///   <see cref="IClockDayTimeTimer.Start"/> returns <c>false</c>.
    /// </summary>
    [Fact]
    public void UtcSchedule_CancelThenOnTimerTick_DoesNotInvokeAndStartReturnsFalse ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        int invokeCount = 0;
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(18, 0, 0),
            TimerCallbackKind.SimpleAction,
            (Action)(() => Interlocked.Increment(ref invokeCount)),
            null,
            null,
            TestContext.Current.CancellationToken);
        registration.Cancel();
        registration.State.Should().Be(TimerState.Cancelled);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        Volatile.Read(ref invokeCount).Should().Be(0);
        registration.Start().Should().BeFalse();
        registration.State.Should().Be(TimerState.Cancelled);
    }

    /// <summary>
    ///   Verifies dispose then a further <c>OnTimerTick</c> does not invoke and
    ///   <see cref="IClockDayTimeTimer.Change(LocalTime)"/> returns <c>false</c>.
    /// </summary>
    [Fact]
    public void UtcSchedule_DisposeThenOnTimerTickAndChange_DoesNotInvokeAndChangeReturnsFalse ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        int invokeCount = 0;
        IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(18, 0, 0),
            TimerCallbackKind.SimpleAction,
            (Action)(() => Interlocked.Increment(ref invokeCount)),
            null,
            null,
            TestContext.Current.CancellationToken);
        registration.Dispose();
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        Volatile.Read(ref invokeCount).Should().Be(0);
        registration.Change(new LocalTime(19, 0, 0)).Should().BeFalse();
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Start"/> after dispose returns <c>false</c> (Disposed without Cancel).
    /// </summary>
    [Fact]
    public void UtcSchedule_StartAfterDispose_ReturnsFalse ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(20, 0, 0),
            TimerCallbackKind.SimpleAction,
            (Action)(static () => { }),
            null,
            null,
            TestContext.Current.CancellationToken);
        registration.Dispose();
        registration.Start().Should().BeFalse();
        registration.State.Should().Be(TimerState.Disposed);
    }

    /// <summary>
    ///   Verifies Change while Disabled updates the stored time of day without arming a fire until Start.
    /// </summary>
    [Fact]
    public void UtcSchedule_ChangeWhileDisabled_UpdatesScheduleWithoutFiringUntilStart ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        int invokeCount = 0;
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(18, 0, 0),
            TimerCallbackKind.SimpleAction,
            (Action)(() => Interlocked.Increment(ref invokeCount)),
            null,
            null,
            TestContext.Current.CancellationToken);
        registration.Stop().Should().BeTrue();
        registration.Change(new LocalTime(15, 0, 0)).Should().BeTrue();
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(2));
        onTimerTick.Invoke(registration, [null]);
        Volatile.Read(ref invokeCount).Should().Be(0);
        registration.Start().Should().BeTrue();
        long expectedMs = (long)Duration.FromHours(3).TotalMilliseconds;
        registration.TimeUntilNextCallback.Should()
            .BeInRange(expectedMs - VirtualClockTimerAssertionToleranceMilliseconds,
                expectedMs + VirtualClockTimerAssertionToleranceMilliseconds);
    }

    /// <summary>
    ///   Verifies registering with <see cref="TimerCallbackExecutionContext.Unsafe"/> still invokes the user callback
    ///   (FinishConstruction capture-context equality).
    /// </summary>
    [Fact]
    public void Register_UnsafeCallbackExecutionContext_StillInvokes ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        DayTimeTimerOptions options = new()
        {
            CallbackExecutionContext = TimerCallbackExecutionContext.Unsafe
        };
        using ManualResetEventSlim done = new(false);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock,
            utcTimeOfDaySchedule: true,
            new LocalTime(18, 0, 0),
            TimerCallbackKind.SimpleAction,
            (Action)done.Set,
            null,
            options,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        done.Wait(ThreadSyncWaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
    }

    /// <summary>
    ///   Verifies that <see cref="IClockDayTimeTimer.Start"/> after <see cref="IClockTimer.Stop"/> returns
    ///   <c>true</c> and restores an active registration.
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_StopThenStart_ReturnsTrueAndRestoresActive ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        LocalTime farTarget = new(20, 0, 0);
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(farTarget,
            static () => { },
            TestContext.Current.CancellationToken);
        timer.State.Should().Be(TimerState.Active);
        timer.Stop().Should().BeTrue();
        timer.State.Should().Be(TimerState.Disabled);
        timer.Start().Should().BeTrue();
        timer.State.Should().Be(TimerState.Active);
    }

    /// <summary>
    ///   Verifies that <see cref="IClockDayTimeTimer.Start"/> returns <c>false</c> when the registration is
    ///   already active.
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_StartWhenActive_ReturnsFalse ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        LocalTime farTarget = new(20, 0, 0);
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(farTarget,
            static () => { },
            TestContext.Current.CancellationToken);
        timer.State.Should().Be(TimerState.Active);
        timer.Start().Should().BeFalse();
    }

    /// <summary>
    ///   Verifies that <see cref="IClockDayTimeTimer.Start"/> returns <c>false</c> when the registration is
    ///   cancelled.
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_StartWhenCancelled_ReturnsFalse ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        LocalTime farTarget = new(20, 0, 0);
        using (IClockDayTimeTimer timer = clock.RegisterTimeOfDay(farTarget,
                   static () => { },
                   TestContext.Current.CancellationToken))
        {
            timer.Cancel();
            timer.Start().Should().BeFalse();
        }
    }

#if NET
    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Change(LocalTimeOfDay)"/> on a local registration applies the
    ///   <see cref="TimeOnly"/> tick resolution path and reschedules to a later fire.
    /// </summary>
    [Fact]
    public void Change_LocalTimeOfDayNetSurfaceWhileEnabled_TimeUntilNextReflectsNewTarget ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        IPrimeClock clock = new PrimeClock(new FakeClock(utcNow), DateTimeZone.Utc);
        LocalTimeOfDay initialTarget = new(new TimeOnly(18, 0, 0));
        using IClockDayTimeTimer registration = clock.RegisterTimeOfDay(initialTarget,
            static _ => { },
            TestContext.Current.CancellationToken);
        long beforeChange = registration.TimeUntilNextCallback;
        LocalTimeOfDay newTarget = new(new TimeOnly(20, 0, 0));
        bool changed = registration.Change(newTarget);
        changed.Should().BeTrue();
        long afterChange = registration.TimeUntilNextCallback;
        afterChange.Should().BeGreaterThan(beforeChange);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Change(UtcTimeOfDay)"/> on a UTC registration applies the
    ///   <see cref="TimeOnly"/> tick resolution path and reschedules to a later fire.
    /// </summary>
    [Fact]
    public void Change_UtcTimeOfDayNetSurfaceWhileEnabled_TimeUntilNextReflectsNewTarget ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        IPrimeClock clock = new PrimeClock(new FakeClock(utcNow), DateTimeZone.Utc);
        UtcTimeOfDay initialTarget = new(new TimeOnly(18, 0, 0));
        using IClockDayTimeTimer registration = clock.RegisterTimeOfDay(initialTarget,
            static _ => { },
            TestContext.Current.CancellationToken);
        long beforeChange = registration.TimeUntilNextCallback;
        UtcTimeOfDay newTarget = new(new TimeOnly(20, 0, 0));
        bool changed = registration.Change(newTarget);
        changed.Should().BeTrue();
        long afterChange = registration.TimeUntilNextCallback;
        afterChange.Should().BeGreaterThan(beforeChange);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Change(UtcTimeOfDay)"/> on a local registration returns
    ///   <c>false</c> (schedule-basis mismatch).
    /// </summary>
    [Fact]
    public void Change_UtcTimeOfDayOnLocalRegistration_ReturnsFalse ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        IPrimeClock clock = new PrimeClock(new FakeClock(utcNow), DateTimeZone.Utc);
        using IClockDayTimeTimer registration = clock.RegisterTimeOfDay(new LocalTimeOfDay(new TimeOnly(18, 0, 0)),
            static _ => { },
            TestContext.Current.CancellationToken);
        registration.Change(new UtcTimeOfDay(new TimeOnly(19, 0, 0))).Should().BeFalse();
        registration.State.Should().Be(TimerState.Active);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Change(LocalTimeOfDay)"/> on a UTC registration returns
    ///   <c>false</c> (schedule-basis mismatch).
    /// </summary>
    [Fact]
    public void Change_LocalTimeOfDayOnUtcRegistration_ReturnsFalse ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        IPrimeClock clock = new PrimeClock(new FakeClock(utcNow), DateTimeZone.Utc);
        using IClockDayTimeTimer registration = clock.RegisterTimeOfDay(new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            static _ => { },
            TestContext.Current.CancellationToken);
        registration.Change(new LocalTimeOfDay(new TimeOnly(19, 0, 0))).Should().BeFalse();
        registration.State.Should().Be(TimerState.Active);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Change(UtcTimeOfDay)"/> while Disabled updates the stored UTC
    ///   time of day without firing until Start.
    /// </summary>
    [Fact]
    public void UtcSchedule_ChangeUtcTimeOfDayWhileDisabled_UpdatesScheduleWithoutFiringUntilStart ()
    {
        Instant utcNow = Instant.FromUtc(2025, 6, 15, 10, 0, 0);
        FakeClock fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        int invokeCount = 0;
        using IClockDayTimeTimer registration = clock.RegisterTimeOfDay(new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            () => Interlocked.Increment(ref invokeCount),
            TestContext.Current.CancellationToken);
        registration.Stop().Should().BeTrue();
        registration.Change(new UtcTimeOfDay(new TimeOnly(15, 0, 0))).Should().BeTrue();
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(Duration.FromHours(2));
        onTimerTick.Invoke(registration, [null]);
        Volatile.Read(ref invokeCount).Should().Be(0);
        registration.Start().Should().BeTrue();
        long expectedMs = (long)Duration.FromHours(3).TotalMilliseconds;
        registration.TimeUntilNextCallback.Should()
            .BeInRange(expectedMs - VirtualClockTimerAssertionToleranceMilliseconds,
                expectedMs + VirtualClockTimerAssertionToleranceMilliseconds);
    }
#endif
}
