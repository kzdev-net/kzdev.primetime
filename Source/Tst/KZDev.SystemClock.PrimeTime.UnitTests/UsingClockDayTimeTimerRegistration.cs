// Copyright (c) Kevin Zehrer
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

#if NET

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Threading;

using AwesomeAssertions;
using KZDev.PrimeTime.Testing;
using KZDev.PrimeTime.Tests;

using Microsoft.Extensions.Time.Testing;
// ReSharper disable AccessToDisposedClosure

namespace KZDev.SystemClock.PrimeTime.UnitTests;

//################################################################################
/// <summary>
///   Unit tests for <see cref="ClockDayTimeTimerRegistration"/> callback dispatch, sequential
///   overlap handling, lifecycle, and <see cref="IClockDayTimeTimer"/> surface members that are not
///   otherwise exercised through <see cref="PrimeTestClock"/> virtual day-time timers.
/// </summary>
[ExcludeFromCodeCoverage]
[Collection(WallClockRealtimeTimersCollection.Name)]
public class UsingClockDayTimeTimerRegistration : UnitTestBase
{
    /// <summary>
    ///   Short delay from &quot;now&quot; used to compute a UTC time-of-day that fires soon (milliseconds).
    /// </summary>
    private static readonly TimeSpan ShortDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>
    ///   Extra wait time beyond expected delay to avoid flaky failures.
    /// </summary>
    private static readonly TimeSpan WaitMargin = TimeSpan.FromSeconds(5);

    /// <summary>
    ///   Millisecond wall-clock budget for thread synchronization waits in callback-overlap tests.
    /// </summary>
    private static readonly TimeSpan ThreadSyncWaitMargin = TimeSpan.FromSeconds(5);

    /// <summary>
    ///   Fixed UTC instant used by FakeTimeProvider day-time scheduling scenarios.
    /// </summary>
    private static readonly DateTimeOffset FakeUtcMorning = new(2025, 6, 15, 10, 0, 0, TimeSpan.Zero);

    #region Constructors/Finalizers

    /// <summary>
    ///   Initializes a new instance of the <see cref="UsingClockDayTimeTimerRegistration"/> class.
    /// </summary>
    /// <param name="xUnitTestOutputHelper">The xUnit test output helper.</param>
    public UsingClockDayTimeTimerRegistration (ITestOutputHelper xUnitTestOutputHelper)
        : base(xUnitTestOutputHelper)
    {
    }

    #endregion Constructors/Finalizers

    /// <summary>
    ///   Regression: when a UTC day-time tick runs slightly before today's nominal <see cref="TimeOnly"/>
    ///   instant, the next reschedule must advance to the next UTC calendar day instead of arming a
    ///   short follow-up for the same slot (which caused duplicate callbacks under load).
    /// </summary>
    [Fact]
    public void ClockDayTimeTimerRegistration_UtcEarlyTimerTick_ReschedulesNextDayNotSameSlot ()
    {
        DateTimeOffset startUtc = new(2025, 6, 15, 12, 0, 0, 490, TimeSpan.Zero);
        TimeOnly target = new(12, 0, 0, 640);
        FakeTimeProvider fake = new(startUtc);
        IPrimeClock clock = new PrimeClock(fake);
        using ManualResetEventSlim entered = new(false);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(target),
            TimerCallbackKind.SimpleAction, entered.Set, null, null, TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        onTimerTick.Invoke(registration, [null]);
        entered.Wait(WaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        long msUntilNext = registration.TimeUntilNextCallback;
        long minOneDayLessSkew = (long)TimeSpan.FromHours(23).TotalMilliseconds;
        long maxOneDayPlusSkew = (long)TimeSpan.FromHours(25).TotalMilliseconds;
        msUntilNext.Should().BeInRange(minOneDayLessSkew, maxOneDayPlusSkew);
    }

    /// <summary>
    ///   Verifies that <see cref="TimerCallbackKind.SimpleAction"/> uses the synchronous simple-action
    ///   dispatch path on <see cref="ClockDayTimeTimerRegistration"/>.
    /// </summary>
    /// <remarks>
    ///   A wall-clock <see cref="PrimeClock"/> can deliver the first <see cref="Timer"/> tick slightly
    ///   before the nominal <see cref="TimeOnly"/> instant; the next-delay calculation may then arm a
    ///   short follow-up tick. Cancelling the registration token on the first callback stops further
    ///   scheduling so the assertion stays stable under parallel test load.
    /// </remarks>
    [Fact]
    public void ClockDayTimeTimerRegistration_SimpleActionCallback_InvokesUserAction ()
    {
        using CancellationTokenSource stopAfterFirstInvoke =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        IPrimeClock clock = new PrimeClock();
        TimeOnly target = TimeOnly.FromDateTime((clock.UtcNowDateTimeOffset + ShortDelay).UtcDateTime);
        using ManualResetEventSlim done = new(false);
        int fired = 0;
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(target),
            TimerCallbackKind.SimpleAction, (Action)(() =>
            {
                stopAfterFirstInvoke.Cancel();
                // ReSharper disable once AccessToModifiedClosure
                Interlocked.Increment(ref fired);
                done.Set();
            }), null, null, stopAfterFirstInvoke.Token);
        done.Wait(WaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        Volatile.Read(ref fired).Should().Be(1);
    }

    /// <summary>
    ///   Verifies that <see cref="TimerCallbackKind.ContextActionWithToken"/> passes the registration
    ///   cancellation token into the user callback.
    /// </summary>
    [Fact]
    public void ClockDayTimeTimerRegistration_ContextActionWithTokenCallback_PassesRegistrationToken ()
    {
        IPrimeClock clock = new PrimeClock();
        TimeOnly target = TimeOnly.FromDateTime((clock.UtcNowDateTimeOffset + ShortDelay).UtcDateTime);
        using ManualResetEventSlim done = new(false);
        using CancellationTokenSource cts = new();
        CancellationToken? receivedToken = null;
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(target),
            TimerCallbackKind.ContextActionWithToken,
            (Action<ClockTimerCallbackContext, CancellationToken>)((_, ct) =>
            {
                receivedToken = ct;
                done.Set();
            }), null, null, cts.Token);
        done.Wait(WaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        receivedToken.Should().NotBeNull();
        receivedToken!.Value.Should().Be(cts.Token);
    }

    /// <summary>
    ///   Verifies that with <see cref="ConcurrentTriggerProcessing.RunSequentially"/>, a second timer tick
    ///   while the first callback is still running defers work and <see cref="ClockDayTimeTimerRegistration"/>
    ///   eventually runs the deferred callback (exercising <c>_pendingRunSequential</c>, <c>ProcessCallback</c>,
    ///   and synchronous completion paths).
    /// </summary>
    [Fact]
    public void ClockDayTimeTimerRegistration_RunSequentially_OverlappingTick_DeferredCallbackRuns ()
    {
        IPrimeClock clock = new PrimeClock();
        TimeOnly target = TimeOnly.FromDateTime((clock.UtcNowDateTimeOffset + ShortDelay).UtcDateTime);
        DayTimeTimerOptions options = new()
        {
            ConcurrentTriggerProcessing = ConcurrentTriggerProcessing.RunSequentially
        };
        using CallbackAssertionCapture callbackAssertions = new();
        using ManualResetEventSlim enteredFirstCallback = new(false);
        using ManualResetEventSlim releaseFirstCallback = new(false);
        int invokeCount = 0;
        Action userCallback = () =>
        {
            if (Interlocked.Increment(ref invokeCount) != 1)
            {
                return;
            }

            enteredFirstCallback.Set();
            callbackAssertions.Record(() =>
                releaseFirstCallback.Wait(WaitMargin, TestContext.Current.CancellationToken).Should().BeTrue());
        };
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(target),
            TimerCallbackKind.SimpleAction, userCallback, null, options, TestContext.Current.CancellationToken);
        enteredFirstCallback.Wait(WaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        onTimerTick.Invoke(registration, [null]);
        releaseFirstCallback.Set();
        SpinWait.SpinUntil(() => Volatile.Read(ref invokeCount) >= 2, WaitMargin).Should().BeTrue();
        Volatile.Read(ref invokeCount).Should().Be(2);
        callbackAssertions.ThrowIfRecorded();
    }

    /// <summary>
    ///   Verifies that <see cref="TimerCallbackKind.SimpleAsync"/> with a synchronously completed
    ///   <see cref="ValueTask"/> runs through <c>RunAsync</c> and, when a sequential run is pending,
    ///   invokes the user delegate twice in one loop (the <c>continue</c> path after clearing
    ///   <c>_pendingRunSequential</c>).
    /// </summary>
    [Fact]
    public void ClockDayTimeTimerRegistration_SimpleAsync_SyncCompleteWithPendingSequential_InvokesTwiceInOneRunAsync ()
    {
        IPrimeClock clock = new PrimeClock();
        TimeOnly target = TimeOnly.FromDateTime((clock.UtcNowDateTimeOffset + ShortDelay).UtcDateTime);
        DayTimeTimerOptions options = new()
        {
            ConcurrentTriggerProcessing = ConcurrentTriggerProcessing.RunSequentially
        };
        using CallbackAssertionCapture callbackAssertions = new();
        using ManualResetEventSlim innerStarted = new(false);
        using ManualResetEventSlim allowSecondTick = new(false);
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
                allowSecondTick.Wait(WaitMargin, TestContext.Current.CancellationToken).Should().BeTrue());

            return default;
        };
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(target),
            TimerCallbackKind.SimpleAsync, run, null, options, TestContext.Current.CancellationToken);
        innerStarted.Wait(WaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        onTimerTick.Invoke(registration, [null]);
        allowSecondTick.Set();
        SpinWait.SpinUntil(() => Volatile.Read(ref callCount) >= 2, WaitMargin).Should().BeTrue();
        Volatile.Read(ref callCount).Should().Be(2);
        callbackAssertions.ThrowIfRecorded();
    }

    /// <summary>
    ///   Verifies that an asynchronous context callback with <see cref="ConcurrentTriggerProcessing.RunSequentially"/>,
    ///   when a second tick arrives while the first callback is still incomplete, schedules the deferred
    ///   continuation path (<c>OnAsyncComplete</c> with <c>Task.Run</c> / continuation wiring).
    /// </summary>
    [Fact]
    public void ClockDayTimeTimerRegistration_ContextAsync_OverlappingTickWhileIncomplete_RunsDeferredCallback ()
    {
        IPrimeClock clock = new PrimeClock();
        TimeOnly target = TimeOnly.FromDateTime((clock.UtcNowDateTimeOffset + ShortDelay).UtcDateTime);
        DayTimeTimerOptions options = new()
        {
            ConcurrentTriggerProcessing = ConcurrentTriggerProcessing.RunSequentially
        };
        using CallbackAssertionCapture callbackAssertions = new();
        using ManualResetEventSlim enteredAsyncBody = new(false);
        using ManualResetEventSlim allowSecondTick = new(false);
        int enteredCount = 0;
        Func<ClockTimerCallbackContext, CancellationToken, ValueTask> callback = async (_, _) =>
        {
            if (Interlocked.Increment(ref enteredCount) != 1)
            {
                return;
            }

            enteredAsyncBody.Set();
            callbackAssertions.Record(() =>
                allowSecondTick.Wait(WaitMargin, TestContext.Current.CancellationToken).Should().BeTrue());
            await Task.Delay(50, TestContext.Current.CancellationToken).ConfigureAwait(false);
        };
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(target),
            TimerCallbackKind.ContextAsync, callback, null, options, TestContext.Current.CancellationToken);
        enteredAsyncBody.Wait(WaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        onTimerTick.Invoke(registration, [null]);
        allowSecondTick.Set();
        SpinWait.SpinUntil(() => Volatile.Read(ref enteredCount) >= 2, WaitMargin).Should().BeTrue();
        Volatile.Read(ref enteredCount).Should().Be(2);
        callbackAssertions.ThrowIfRecorded();
    }

    /// <summary>
    ///   Verifies that <see cref="TimerCallbackKind.SimpleAsync"/> uses <c>RunAsync</c> with a synchronously
    ///   completed <see cref="ValueTask"/> (the fast path in <see cref="ClockDayTimeTimerRegistration"/>).
    /// </summary>
    [Fact]
    public void ClockDayTimeTimerRegistration_SimpleAsync_DefaultValueTask_CompletesCallback ()
    {
        IPrimeClock clock = new PrimeClock();
        TimeOnly target = TimeOnly.FromDateTime((clock.UtcNowDateTimeOffset + ShortDelay).UtcDateTime);
        using ManualResetEventSlim done = new(false);
        Func<CancellationToken, ValueTask> run = _ =>
        {
            done.Set();
            return default;
        };
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(target),
            TimerCallbackKind.SimpleAsync, run, null, null, TestContext.Current.CancellationToken);
        done.Wait(WaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
    }

    /// <summary>
    ///   Verifies that <see cref="IClockDayTimeTimer.Start"/> after <see cref="IClockTimer.Stop"/> returns
    ///   <c>true</c> and restores an active registration.
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_Utc_StopThenStart_ReturnsTrueAndRestoresActive ()
    {
        IPrimeClock clock = new PrimeClock();
        TimeOnly farTarget = TimeOnly.FromDateTime((clock.UtcNowDateTimeOffset + TimeSpan.FromHours(6)).UtcDateTime);
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(new UtcTimeOfDay(farTarget), () => { },
            TestContext.Current.CancellationToken);
        timer.State.Should().Be(TimerState.Active);
        timer.Stop().Should().BeTrue();
        timer.State.Should().Be(TimerState.Disabled);
        timer.Start().Should().BeTrue();
        timer.State.Should().Be(TimerState.Active);
    }

    /// <summary>
    ///   Verifies that <see cref="IClockDayTimeTimer.Change(LocalTimeOfDay)"/> on a local registration updates the
    ///   schedule so the callback fires near the new local time of day.
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_Local_ChangeLocalTimeOfDay_ReschedulesAndFiresAtNewTime ()
    {
        IPrimeClock clock = new PrimeClock();
        TimeOnly farTarget = TimeOnly.FromDateTime((clock.LocalNowDateTimeOffset + TimeSpan.FromSeconds(8)).DateTime);
        LocalTimeOfDay initial = new(farTarget);
        using ManualResetEventSlim signal = new(false);
        DateTimeOffset? firedAt = null;
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(initial, () =>
        {
            firedAt = clock.LocalNowDateTimeOffset;
            signal.Set();
        }, TestContext.Current.CancellationToken);
        TimeOnly newTarget = TimeOnly.FromDateTime((clock.LocalNowDateTimeOffset + ShortDelay).DateTime);
        timer.Change(new LocalTimeOfDay(newTarget)).Should().BeTrue();
        DateTimeOffset afterChange = clock.LocalNowDateTimeOffset;
        signal.Wait(WaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        firedAt.Should().NotBeNull();
        AssertWallClockCallbackElapsedNotBefore(firedAt!.Value - afterChange, ShortDelay, TimeSpan.FromMilliseconds(400));
    }

    /// <summary>
    ///   Verifies that <see cref="IClockDayTimeTimer.Change(UtcTimeOfDay)"/> on a UTC registration updates the
    ///   schedule so the callback fires near the new UTC time of day.
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_Utc_ChangeUtcTimeOfDay_ReschedulesAndFiresAtNewTime ()
    {
        IPrimeClock clock = new PrimeClock();
        TimeOnly farTarget = TimeOnly.FromDateTime((clock.UtcNowDateTimeOffset + TimeSpan.FromSeconds(8)).UtcDateTime);
        UtcTimeOfDay initial = new(farTarget);
        using ManualResetEventSlim signal = new(false);
        DateTimeOffset? firedAt = null;
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(initial, () =>
        {
            firedAt = clock.UtcNowDateTimeOffset;
            signal.Set();
        }, TestContext.Current.CancellationToken);
        TimeOnly newTarget = TimeOnly.FromDateTime((clock.UtcNowDateTimeOffset + ShortDelay).UtcDateTime);
        timer.Change(new UtcTimeOfDay(newTarget)).Should().BeTrue();
        DateTimeOffset afterChange = clock.UtcNowDateTimeOffset;
        signal.Wait(WaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        firedAt.Should().NotBeNull();
        AssertWallClockCallbackElapsedNotBefore(firedAt!.Value - afterChange, ShortDelay, TimeSpan.FromMilliseconds(400));
    }

    /// <summary>
    ///   Verifies that <see cref="IClockDayTimeTimer.ElapsedTime"/> reports <c>-1</c> before any callback and
    ///   a non-negative value after a callback has completed.
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_Utc_ElapsedTime_BeforeFireIsNegativeOne_AfterFireIsNonNegative ()
    {
        IPrimeClock clock = new PrimeClock();
        TimeOnly farTarget = TimeOnly.FromDateTime((clock.UtcNowDateTimeOffset + TimeSpan.FromSeconds(6)).UtcDateTime);
        using ManualResetEventSlim signal = new(false);
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(new UtcTimeOfDay(farTarget), signal.Set,
            TestContext.Current.CancellationToken);
        timer.ElapsedTime.Should().Be(-1);
        TimeOnly nearTarget = TimeOnly.FromDateTime((clock.UtcNowDateTimeOffset + ShortDelay).UtcDateTime);
        timer.Change(new UtcTimeOfDay(nearTarget)).Should().BeTrue();
        signal.Wait(WaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        Thread.Sleep(30);
        timer.ElapsedTime.Should().BeGreaterThanOrEqualTo(0);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.ElapsedTime"/> is <c>-1</c> before any callback for a UTC
    ///   FakeTimeProvider registration.
    /// </summary>
    [Fact]
    public void UtcSchedule_BeforeFirstFire_ElapsedTime_IsNegativeOne ()
    {
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        registration.ElapsedTime.Should().Be(-1L);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.ElapsedTime"/> is <c>0</c> while a synchronous UTC callback is executing.
    /// </summary>
    [Fact]
    public void UtcSchedule_InsideSyncCallback_ElapsedTime_IsZero ()
    {
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        long observedInsideCallback = -2;
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.ContextAction, (Action<ClockTimerCallbackContext>)(context =>
            {
                IClockDayTimeTimer dayTimer = (IClockDayTimeTimer)context.Registration;
                observedInsideCallback = dayTimer.ElapsedTime;
            }), null, null, TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(TimeSpan.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        observedInsideCallback.Should().Be(0L);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.ElapsedTime"/> increases after a UTC tick when the virtual clock advances.
    /// </summary>
    [Fact]
    public void UtcSchedule_AfterCallbackAndClockAdvance_ElapsedTime_IsPositive ()
    {
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(TimeSpan.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        fake.Advance(TimeSpan.FromMilliseconds(150));
        registration.ElapsedTime.Should().BeGreaterThanOrEqualTo(100L).And.BeLessThanOrEqualTo(300L);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.TimeUntilNextCallback"/> becomes <c>0</c> when the stored next-fire
    ///   instant is no longer strictly after the FakeTimeProvider clock for a UTC registration.
    /// </summary>
    [Fact]
    public void UtcSchedule_NextFireInstantInPast_TimeUntilNext_IsZero ()
    {
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(14, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        registration.TimeUntilNextCallback.Should().BeGreaterThan(0L);
        fake.Advance(TimeSpan.FromHours(6));
        registration.TimeUntilNextCallback.Should().Be(0L);
    }

    /// <summary>
    ///   Verifies UTC calendar-day scheduling moves to the next UTC day when the current instant is already past
    ///   today's nominal fire.
    /// </summary>
    [Fact]
    public void UtcSchedule_AfterTodaysTarget_TimeUntilNext_TargetsTomorrowsOccurrence ()
    {
        DateTimeOffset utcNow = new(2025, 6, 15, 14, 0, 0, TimeSpan.Zero);
        FakeTimeProvider fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(12, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        DateTimeOffset nextExpected = new(2025, 6, 16, 12, 0, 0, TimeSpan.Zero);
        long expectedMs = (long)(nextExpected - utcNow).TotalMilliseconds;
        registration.TimeUntilNextCallback.Should()
            .BeInRange(expectedMs - VirtualClockTimerAssertionToleranceMilliseconds,
                expectedMs + VirtualClockTimerAssertionToleranceMilliseconds);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.ElapsedTime"/> is <c>-1</c> before any callback for a local
    ///   FakeTimeProvider registration.
    /// </summary>
    [Fact]
    public void LocalSchedule_BeforeFirstFire_ElapsedTime_IsNegativeOne ()
    {
        FakeTimeProvider fake = CreateFakeWithLocalOffset(FakeUtcMorning, TimeSpan.FromHours(3));
        IPrimeClock clock = new PrimeClock(fake);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new LocalTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        registration.ElapsedTime.Should().Be(-1L);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.ElapsedTime"/> is <c>0</c> while a synchronous local callback is executing.
    /// </summary>
    [Fact]
    public void LocalSchedule_InsideSyncCallback_ElapsedTime_IsZero ()
    {
        FakeTimeProvider fake = CreateFakeWithLocalOffset(FakeUtcMorning, TimeSpan.FromHours(3));
        IPrimeClock clock = new PrimeClock(fake);
        long observedInsideCallback = -2;
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new LocalTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.ContextAction, (Action<ClockTimerCallbackContext>)(context =>
            {
                IClockDayTimeTimer dayTimer = (IClockDayTimeTimer)context.Registration;
                observedInsideCallback = dayTimer.ElapsedTime;
            }), null, null, TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(TimeSpan.FromHours(5));
        onTimerTick.Invoke(registration, [null]);
        observedInsideCallback.Should().Be(0L);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.ElapsedTime"/> increases after a local tick when the virtual clock advances.
    /// </summary>
    [Fact]
    public void LocalSchedule_AfterCallbackAndClockAdvance_ElapsedTime_IsPositive ()
    {
        FakeTimeProvider fake = CreateFakeWithLocalOffset(FakeUtcMorning, TimeSpan.FromHours(3));
        IPrimeClock clock = new PrimeClock(fake);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new LocalTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(TimeSpan.FromHours(5));
        onTimerTick.Invoke(registration, [null]);
        fake.Advance(TimeSpan.FromMilliseconds(150));
        registration.ElapsedTime.Should().BeGreaterThanOrEqualTo(100L).And.BeLessThanOrEqualTo(300L);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.TimeUntilNextCallback"/> becomes <c>0</c> when the stored next-fire
    ///   instant is no longer strictly after the FakeTimeProvider local clock.
    /// </summary>
    [Fact]
    public void LocalSchedule_NextFireInstantInPast_TimeUntilNext_IsZero ()
    {
        FakeTimeProvider fake = CreateFakeWithLocalOffset(FakeUtcMorning, TimeSpan.FromHours(3));
        IPrimeClock clock = new PrimeClock(fake);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new LocalTimeOfDay(new TimeOnly(14, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        registration.TimeUntilNextCallback.Should().BeGreaterThan(0L);
        fake.Advance(TimeSpan.FromHours(2));
        registration.TimeUntilNextCallback.Should().Be(0L);
    }

    /// <summary>
    ///   Verifies Local vs Utc day-time registrations against a FakeTimeProvider whose local offset is non-zero use
    ///   the matching schedule basis for <c>GetScheduleNowOffset</c> so <see cref="IClockDayTimeTimer.TimeUntilNextCallback"/>
    ///   differs (kills always-Utc / always-Local ternary flips).
    /// </summary>
    [Fact]
    public void LocalVsUtc_GetScheduleNowOffset_TimeUntilNextUsesMatchingBasis ()
    {
        DateTimeOffset startUtc = new(2025, 6, 15, 12, 0, 0, TimeSpan.Zero);
        FakeTimeProvider fake = CreateFakeWithLocalOffset(startUtc, TimeSpan.FromHours(3));
        IPrimeClock clock = new PrimeClock(fake);
        TimeOnly target = new(18, 0, 0);
        using IClockDayTimeTimer utcRegistration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(target),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        using IClockDayTimeTimer localRegistration = new ClockDayTimeTimerRegistration(clock, new LocalTimeOfDay(target),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        long expectedUtcMs = (long)TimeSpan.FromHours(6).TotalMilliseconds;
        long expectedLocalMs = (long)TimeSpan.FromHours(3).TotalMilliseconds;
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
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        int invokeCount = 0;
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(() => Interlocked.Increment(ref invokeCount)), null, null,
            TestContext.Current.CancellationToken);
        registration.Stop().Should().BeTrue();
        registration.State.Should().Be(TimerState.Disabled);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(TimeSpan.FromHours(8));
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
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        int invokeCount = 0;
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(() => Interlocked.Increment(ref invokeCount)), null, null,
            TestContext.Current.CancellationToken);
        registration.Cancel();
        registration.State.Should().Be(TimerState.Cancelled);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(TimeSpan.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        Volatile.Read(ref invokeCount).Should().Be(0);
        registration.Start().Should().BeFalse();
        registration.State.Should().Be(TimerState.Cancelled);
    }

    /// <summary>
    ///   Verifies dispose then a further <c>OnTimerTick</c> does not invoke and
    ///   <see cref="IClockDayTimeTimer.Change(UtcTimeOfDay)"/> returns <c>false</c>.
    /// </summary>
    [Fact]
    public void UtcSchedule_DisposeThenOnTimerTickAndChange_DoesNotInvokeAndChangeReturnsFalse ()
    {
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        int invokeCount = 0;
        IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(() => Interlocked.Increment(ref invokeCount)), null, null,
            TestContext.Current.CancellationToken);
        registration.Dispose();
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(TimeSpan.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        Volatile.Read(ref invokeCount).Should().Be(0);
        registration.Change(new UtcTimeOfDay(new TimeOnly(19, 0, 0))).Should().BeFalse();
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Start"/> after <see cref="IClockTimer.Stop"/> restores Active on a
    ///   FakeTimeProvider clock and that Start while Active returns <c>false</c>.
    /// </summary>
    [Fact]
    public void UtcSchedule_StopThenStart_RestoresActive_StartWhenActiveReturnsFalse ()
    {
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(20, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        registration.State.Should().Be(TimerState.Active);
        registration.Start().Should().BeFalse();
        registration.Stop().Should().BeTrue();
        registration.State.Should().Be(TimerState.Disabled);
        registration.Start().Should().BeTrue();
        registration.State.Should().Be(TimerState.Active);
        registration.Start().Should().BeFalse();
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Start"/> returns <c>false</c> when the registration is cancelled.
    /// </summary>
    [Fact]
    public void UtcSchedule_StartWhenCancelled_ReturnsFalse ()
    {
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(20, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        registration.Cancel();
        registration.Start().Should().BeFalse();
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Change(UtcTimeOfDay)"/> while enabled reschedules so
    ///   <see cref="IClockDayTimeTimer.TimeUntilNextCallback"/> reflects the new target.
    /// </summary>
    [Fact]
    public void UtcSchedule_ChangeUtcTimeOfDayWhileEnabled_TimeUntilNextReflectsNewTarget ()
    {
        DateTimeOffset utcNow = new(2025, 6, 15, 12, 30, 0, TimeSpan.Zero);
        FakeTimeProvider fake = new(utcNow);
        IPrimeClock clock = new PrimeClock(fake);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(12, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        long beforeChange = registration.TimeUntilNextCallback;
        beforeChange.Should().BeGreaterThan((long)TimeSpan.FromHours(20).TotalMilliseconds);
        registration.Change(new UtcTimeOfDay(new TimeOnly(13, 0, 0))).Should().BeTrue();
        long expectedThirtyMinutesMs = (long)TimeSpan.FromMinutes(30).TotalMilliseconds;
        registration.TimeUntilNextCallback.Should()
            .BeInRange(expectedThirtyMinutesMs - VirtualClockTimerAssertionToleranceMilliseconds,
                expectedThirtyMinutesMs + VirtualClockTimerAssertionToleranceMilliseconds);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Change(LocalTimeOfDay)"/> while enabled reschedules so
    ///   <see cref="IClockDayTimeTimer.TimeUntilNextCallback"/> reflects the new local target.
    /// </summary>
    [Fact]
    public void LocalSchedule_ChangeLocalTimeOfDayWhileEnabled_TimeUntilNextReflectsNewTarget ()
    {
        FakeTimeProvider fake = CreateFakeWithLocalOffset(FakeUtcMorning, TimeSpan.FromHours(3));
        IPrimeClock clock = new PrimeClock(fake);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new LocalTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        long beforeChange = registration.TimeUntilNextCallback;
        registration.Change(new LocalTimeOfDay(new TimeOnly(20, 0, 0))).Should().BeTrue();
        registration.TimeUntilNextCallback.Should().BeGreaterThan(beforeChange);
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Change(UtcTimeOfDay)"/> returns <c>false</c> after cancel.
    /// </summary>
    [Fact]
    public void UtcSchedule_ChangeAfterCancel_ReturnsFalse ()
    {
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        registration.Cancel();
        registration.Change(new UtcTimeOfDay(new TimeOnly(19, 0, 0))).Should().BeFalse();
    }

    /// <summary>
    ///   Verifies <see cref="IClockDayTimeTimer.Change(LocalTimeOfDay)"/> returns <c>false</c> after dispose.
    /// </summary>
    [Fact]
    public void LocalSchedule_ChangeAfterDispose_ReturnsFalse ()
    {
        FakeTimeProvider fake = CreateFakeWithLocalOffset(FakeUtcMorning, TimeSpan.FromHours(3));
        IPrimeClock clock = new PrimeClock(fake);
        IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new LocalTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(static () => { }), null, null, TestContext.Current.CancellationToken);
        registration.Dispose();
        registration.Change(new LocalTimeOfDay(new TimeOnly(19, 0, 0))).Should().BeFalse();
    }

    /// <summary>
    ///   Verifies Change while Disabled updates the stored time of day without arming a fire until Start.
    /// </summary>
    [Fact]
    public void UtcSchedule_ChangeWhileDisabled_UpdatesScheduleWithoutFiringUntilStart ()
    {
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        int invokeCount = 0;
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)(() => Interlocked.Increment(ref invokeCount)), null, null,
            TestContext.Current.CancellationToken);
        registration.Stop().Should().BeTrue();
        registration.Change(new UtcTimeOfDay(new TimeOnly(15, 0, 0))).Should().BeTrue();
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(TimeSpan.FromHours(2));
        onTimerTick.Invoke(registration, [null]);
        Volatile.Read(ref invokeCount).Should().Be(0);
        registration.Start().Should().BeTrue();
        long expectedMs = (long)TimeSpan.FromHours(3).TotalMilliseconds;
        registration.TimeUntilNextCallback.Should()
            .BeInRange(expectedMs - VirtualClockTimerAssertionToleranceMilliseconds,
                expectedMs + VirtualClockTimerAssertionToleranceMilliseconds);
    }

    /// <summary>
    ///   Verifies registering with <see cref="TimerCallbackExecutionContext.Unsafe"/> still invokes the user callback
    ///   (FinishConstruction <c>!= Unsafe</c> capture-context equality).
    /// </summary>
    [Fact]
    public void Register_UnsafeCallbackExecutionContext_StillInvokes ()
    {
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        DayTimeTimerOptions options = new()
        {
            CallbackExecutionContext = TimerCallbackExecutionContext.Unsafe
        };
        using ManualResetEventSlim done = new(false);
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)done.Set, null, options, TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(TimeSpan.FromHours(8));
        onTimerTick.Invoke(registration, [null]);
        done.Wait(ThreadSyncWaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
    }

#pragma warning disable xUnit1031 // Overlap tests host OnTimerTick on a worker; parent thread drives the second tick and release.
#pragma warning disable xUnit1051 // Coordination waits use CancellationToken.None so test teardown cannot strand callbacks before release.

    /// <summary>
    ///   Verifies that with <see cref="ConcurrentTriggerProcessing.Skip"/>, a second <c>OnTimerTick</c>
    ///   while the first callback is still running does not run the user callback again (exact invoke count 1).
    /// </summary>
    [Fact]
    public void UtcSchedule_ConcurrentSkip_OverlappingOnTimerTick_SecondCallbackSkipped ()
    {
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        DayTimeTimerOptions options = new()
        {
            ConcurrentTriggerProcessing = ConcurrentTriggerProcessing.Skip
        };
        using CallbackAssertionCapture callbackAssertions = new();
        using ManualResetEventSlim enteredFirstCallback = new(false);
        using ManualResetEventSlim releaseFirstCallback = new(false);
        using ManualResetEventSlim firstCallbackExited = new(false);
        int invokeCount = 0;
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)CallbackAction, null, options, TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(TimeSpan.FromHours(8));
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
    ///   Verifies FakeTimeProvider sequential overlap runs the deferred callback exactly twice.
    /// </summary>
    [Fact]
    public void UtcSchedule_ConcurrentRunSequentially_OverlappingOnTimerTick_DeferredCallbackRunsExactlyTwice ()
    {
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        DayTimeTimerOptions options = new()
        {
            ConcurrentTriggerProcessing = ConcurrentTriggerProcessing.RunSequentially
        };
        using CallbackAssertionCapture callbackAssertions = new();
        using ManualResetEventSlim enteredFirstCallback = new(false);
        using ManualResetEventSlim releaseFirstCallback = new(false);
        int invokeCount = 0;
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAction, (Action)CallbackAction, null, options, TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(TimeSpan.FromHours(8));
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
    ///   Verifies Cancel while a SimpleAsync callback is incomplete suppresses further user invokes after completion.
    /// </summary>
    [Fact]
    public void UtcSchedule_SimpleAsync_CancelWhileIncomplete_DoesNotInvokeFurther ()
    {
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        using ManualResetEventSlim enteredAsyncBody = new(false);
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int invokeCount = 0;
        Func<CancellationToken, ValueTask> run = async _ =>
        {
            Interlocked.Increment(ref invokeCount);
            enteredAsyncBody.Set();
            await completion.Task.ConfigureAwait(false);
        };
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAsync, run, null, null, TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(TimeSpan.FromHours(8));
        Task firstTickWork = Task.Run(() => onTimerTick.Invoke(registration, [null]));
        enteredAsyncBody.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        registration.Cancel();
        completion.SetResult();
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
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
        using ManualResetEventSlim enteredAsyncBody = new(false);
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int invokeCount = 0;
        Func<ClockTimerCallbackContext, CancellationToken, ValueTask> run = async (_, _) =>
        {
            Interlocked.Increment(ref invokeCount);
            enteredAsyncBody.Set();
            await completion.Task.ConfigureAwait(false);
        };
        IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.ContextAsync, run, null, null, TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(TimeSpan.FromHours(8));
        Task firstTickWork = Task.Run(() => onTimerTick.Invoke(registration, [null]));
        enteredAsyncBody.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        registration.Dispose();
        completion.SetResult();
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
        FakeTimeProvider fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake);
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
        using IClockDayTimeTimer registration = new ClockDayTimeTimerRegistration(clock, new UtcTimeOfDay(new TimeOnly(18, 0, 0)),
            TimerCallbackKind.SimpleAsync, run, null, options, TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetDayTimeOnTimerTickMethod(
            typeof(ClockDayTimeTimerRegistration));
        fake.Advance(TimeSpan.FromHours(8));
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
    ///   Creates a <see cref="FakeTimeProvider"/> at <paramref name="utcNow"/> with a fixed local offset zone.
    /// </summary>
    /// <param name="utcNow">UTC instant for the provider.</param>
    /// <param name="localOffset">Fixed UTC offset for the synthetic local zone.</param>
    /// <returns>A FakeTimeProvider with <see cref="FakeTimeProvider.LocalTimeZone"/> set.</returns>
    private static FakeTimeProvider CreateFakeWithLocalOffset (DateTimeOffset utcNow, TimeSpan localOffset)
    {
        string zoneId = $"KZDevDayTimeTest{localOffset.TotalHours:+0;-0}";
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone(zoneId, localOffset, zoneId, zoneId);
        FakeTimeProvider fake = new(utcNow);
        fake.SetLocalTimeZone(zone);
        return fake;
    }
}
//################################################################################

#endif
