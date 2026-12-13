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

//################################################################################
/// <summary>
///   Unit tests for <see cref="IPrimeClock"/> RegisterTimer and RegisterAsyncTimer
///   (interval timers) and <see cref="IClockIntervalTimer"/> (one-shot, repeating,
///   Change(Duration), Change(Duration, Duration), Unsafe).
/// </summary>
[ExcludeFromCodeCoverage]
[Collection(WallClockRealtimeTimersCollection.Name)]
public class UsingIPrimeClockIntervalTimers : UnitTestBase
{
    //----------------------------------------------------------------------------
    /// <summary>
    ///   Short initial delay used by many tests.
    /// </summary>
    private static readonly Duration ShortDelay = Duration.FromMilliseconds(80);

    /// <summary>
    ///   Repeat interval for repeating-timer tests.
    /// </summary>
    private static readonly Duration RepeatInterval = Duration.FromMilliseconds(60);

    /// <summary>
    ///   Extra wait time beyond expected delay to avoid flaky failures.
    /// </summary>
    private static readonly Duration WaitMargin = Duration.FromMilliseconds(400);

    /// <summary>
    ///   Allowed tolerance when asserting callback timing (milliseconds).
    /// </summary>
    private static readonly Duration TimingTolerance = Duration.FromMilliseconds(150);

    /// <summary>
    ///   Brief wait after callback to let state settle before assertions.
    /// </summary>
    private static readonly Duration CallbackSettle = Duration.FromMilliseconds(50);

    /// <summary>
    ///   Wait budget for overlapping interval callbacks to start or release under CI thread-pool load.
    /// </summary>
    private static readonly TimeSpan OverlapSynchronizationWait =
        GetOverlapSynchronizationWait(WaitMargin.ToTimeSpan(), RepeatInterval.ToTimeSpan());

    /// <summary>
    ///   Wait budget for a blocked overlapping callback until the test thread releases it.
    /// </summary>
    private static readonly TimeSpan OverlapCallbackReleaseWait =
        GetOverlapCallbackReleaseWait(WaitMargin.ToTimeSpan(), RepeatInterval.ToTimeSpan());

    /// <summary>
    ///   Wait budget for a subsequent overlapping callback to start after the first has entered user code.
    /// </summary>
    private static readonly TimeSpan OverlapSecondCallbackStartWaitTimeout =
        GetOverlapSecondCallbackStartWait(WaitMargin.ToTimeSpan(), RepeatInterval.ToTimeSpan());

    /// <summary>
    ///   Wait budget for the first overlapping interval callback to start under CI thread-pool load.
    /// </summary>
    private static readonly TimeSpan FirstCallbackWaitTimeout =
        GetFirstCallbackWaitTimeout(ShortDelay.ToTimeSpan(), WaitMargin.ToTimeSpan());

    /// <summary>
    ///   Wait budget for timer state to settle after a callback under CI thread-pool load.
    /// </summary>
    private static readonly TimeSpan StateSettleWaitTimeout =
        GetStateSettleWaitTimeout(WaitMargin.ToTimeSpan());

    /// <summary>
    ///   Wait budget for the second firing of a repeating timer under CI thread-pool load.
    /// </summary>
    private static readonly TimeSpan SecondRepeatingCallbackWaitTimeout =
        GetCallbackWaitTimeout((ShortDelay + RepeatInterval).ToTimeSpan(), WaitMargin.ToTimeSpan());
    //----------------------------------------------------------------------------

    #region Constructors/Finalizers

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Initializes a new instance of the <see cref="UsingIPrimeClockIntervalTimers"/> class.
    /// </summary>
    /// <param name="xUnitTestOutputHelper">
    ///   The xUnit test output helper for diagnostic output.
    /// </param>
    public UsingIPrimeClockIntervalTimers (ITestOutputHelper xUnitTestOutputHelper)
        : base(xUnitTestOutputHelper)
    {
    }
    //----------------------------------------------------------------------------

    #endregion Constructors/Finalizers

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Asserts that <see cref="IClockIntervalTimer.Change(Duration, Duration)"/> on a one-shot registration
    ///   with a positive repeat interval throws <see cref="InvalidOperationException"/>.
    /// </summary>
    /// <param name="registration">The timer registration to exercise.</param>
    private static void AssertChangeToRepeatingThrows (IClockIntervalTimer registration)
    {
        Action act = () => registration.Change(Duration.FromMilliseconds(50), Duration.FromMilliseconds(50));
        act.Should().Throw<InvalidOperationException>();
    }
    //----------------------------------------------------------------------------

    #region One-shot

    /// <summary>
    ///   Verifies that a one-shot timer invokes the callback once and reaches
    ///   <see cref="TimerState.Completed"/> with timing close to the initial delay.
    /// </summary>
    [Fact]
    public void RegisterTimer_OneShot_CallbackCalledOnceAndStateCompleted ()
    {
        IPrimeClock clock = new PrimeClock();
        ManualResetEventSlim signal = new(false);
        Instant? firedAt = null;

        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay, () =>
        {
            firedAt = clock.NowInstant;
            signal.Set();
        }, cancellationToken: TestContext.Current.CancellationToken);
        Instant start = clock.NowInstant;
        signal.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        clock.Sleep(CallbackSettle);
        timer.State.Should().Be(TimerState.Completed);
        firedAt.Should().NotBeNull();
        AssertWallClockCallbackElapsedNotBefore(
            (firedAt!.Value - start).ToTimeSpan(), ShortDelay.ToTimeSpan(), TimingTolerance.ToTimeSpan());
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that a one-shot timer with state passes the state and registration
    ///   (<see cref="IClockIntervalTimer"/>) to the callback via
    ///   <see cref="ClockTimerCallbackContext"/>.
    /// </summary>
    [Fact]
    public void RegisterTimer_OneShotWithContext_CallbackReceivesStateAndRegistration ()
    {
        IPrimeClock clock = new PrimeClock();
        object state = new();
        ManualResetEventSlim signal = new(false);
        object? receivedState = null;
        IClockIntervalTimer? receivedReg = null;

        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay, callbackContext =>
        {
            receivedState = callbackContext.CallbackState;
            receivedReg = (IClockIntervalTimer)callbackContext.Registration;
            signal.Set();
        }, TestContext.Current.CancellationToken, state);
        signal.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        receivedState.Should().BeSameAs(state);
        receivedReg.Should().BeSameAs(timer);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies the <see cref="PrimeClockNodaTimerExtensions.RegisterTimer(IPrimeClock, Duration, Action{ClockTimerCallbackContext, CancellationToken}, CancellationToken, object?, bool, IntervalTimerOptions?)"/>
    ///   overload passes the registration <see cref="CancellationToken"/> through to the callback.
    /// </summary>
    [Fact]
    public void RegisterTimer_OneShot_ExtensionWithContextAndToken_CallbackReceivesRegistrationCancellationToken ()
    {
        IPrimeClock clock = new PrimeClock();
        ManualResetEventSlim signal = new(false);
        using CancellationTokenSource cts = new();
        CancellationToken? receivedToken = null;
        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay,
            (ClockTimerCallbackContext _, CancellationToken ct) =>
            {
                receivedToken = ct;
                signal.Set();
            },
            cts.Token);
        signal.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        receivedToken.Should().NotBeNull();
        receivedToken!.Value.Should().Be(cts.Token);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that when a one-shot timer is registered with an already cancelled
    ///   <see cref="CancellationToken"/>, the timer never fires and state is
    ///   <see cref="TimerState.Cancelled"/>.
    /// </summary>
    [Fact]
    public void RegisterTimer_OneShotWithCancelledToken_StateCancelled ()
    {
        IPrimeClock clock = new PrimeClock();
        ManualResetEventSlim signal = new(false);
        using CancellationTokenSource cts = new();
        cts.Cancel();

        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay, signal.Set,
            cts.Token, timerOptions: null);
        signal.Wait((ShortDelay + CallbackSettle).ToTimeSpan(), TestContext.Current.CancellationToken).Should().BeFalse();
        timer.State.Should().Be(TimerState.Cancelled);
        timer.IsCancelled.Should().BeTrue();
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that cancelling a one-shot timer before it fires prevents the callback
    ///   from running and sets state to <see cref="TimerState.Cancelled"/>.
    /// </summary>
    [Fact]
    public void RegisterTimer_OneShot_CancelBeforeFire_StateCancelled ()
    {
        IPrimeClock clock = new PrimeClock();
        ManualResetEventSlim signal = new(false);
        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromMilliseconds(200),
            signal.Set,
            cancellationToken: TestContext.Current.CancellationToken);
        timer.Cancel();
        signal.Wait((ShortDelay + WaitMargin).ToTimeSpan(), TestContext.Current.CancellationToken).Should().BeFalse();
        timer.State.Should().Be(TimerState.Cancelled);
    }
    //----------------------------------------------------------------------------

    #endregion One-shot

    #region Repeating and reset behavior

    /// <summary>
    ///   Verifies that a repeating timer invokes the callback multiple times with spacing
    ///   close to the repeat interval and ends in a repeat-related state.
    /// </summary>
    [Fact]
    public void RegisterTimer_Repeating_CallbackCalledMultipleTimes ()
    {
        IPrimeClock clock = new PrimeClock();
        int count = 0;
        ManualResetEventSlim signal = new(false);
        Instant firstCallbackTime = default;
        Instant secondCallbackTime = default;

        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay, RepeatInterval, () =>
        {
            count++;
            switch (count)
            {
                case 1:
                    firstCallbackTime = clock.NowInstant;
                    break;

                case 2:
                    secondCallbackTime = clock.NowInstant;
                    signal.Set();
                    break;
            }
        }, cancellationToken: TestContext.Current.CancellationToken);
        Instant start = clock.NowInstant;
        signal.Wait(SecondRepeatingCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        count.Should().BeGreaterThan(1);
        (firstCallbackTime - start).Should().BeGreaterThanOrEqualTo(ShortDelay.Minus(TimingTolerance));
        (secondCallbackTime - firstCallbackTime).Should().BeGreaterThanOrEqualTo(RepeatInterval.Minus(TimingTolerance));
        timer.State.Should().BeOneOf(TimerState.RepeatCycle, TimerState.ProcessingCallback);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that a repeating timer with default <see cref="IntervalTimerOptions.ResetIntervalBeforeCallback"/>
    ///   (<c>false</c>) invokes callbacks with spacing close to the repeat interval (countdown starts after each callback completes).
    /// </summary>
    [Fact]
    public void RegisterTimer_Repeating_CountdownAfterCallback_CallbackCalledWithCorrectSpacing ()
    {
        IPrimeClock clock = new PrimeClock();
        int count = 0;
        ManualResetEventSlim signal = new(false);
        List<Instant> times = [];

        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay, RepeatInterval, callbackContext =>
        {
            times.Add(clock.NowInstant);
            count++;
            if (count >= 2)
                signal.Set();
        }, TestContext.Current.CancellationToken);
        signal.Wait(SecondRepeatingCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        times.Count.Should().BeGreaterThan(1);
        (times[1] - times[0]).Should().BeGreaterThanOrEqualTo(RepeatInterval.Minus(TimingTolerance));
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that when <see cref="IntervalTimerOptions.ResetIntervalBeforeCallback"/> is <c>true</c>,
    ///   the next repeat interval is armed before the current callback completes, allowing overlapping
    ///   callbacks and reporting <see cref="TimerState.RepeatProcessingCallback"/> during execution.
    /// </summary>
    [Fact]
    public void RegisterTimer_Repeating_WithResetIntervalBeforeCallbackTrue_AllowsOverlapAndReportsRepeatProcessingCallback ()
    {
        IPrimeClock clock = new PrimeClock();
        IntervalTimerOptions timerOptions = new() { ResetIntervalBeforeCallback = true };
        using CallbackAssertionCapture callbackAssertions = new();
        using ManualResetEventSlim firstCallbackStarted = new(false);
        using ManualResetEventSlim overlapObserved = new(false);
        using ManualResetEventSlim releaseCallbacks = new(false);
        using ManualResetEventSlim callbacksCompleted = new(false);
        int callbacksStarted = 0;
        int callbacksCompletedCount = 0;
        int callbacksRunning = 0;
        TimerState[] observedStates = new TimerState[2];

        IClockIntervalTimer? timer = null;
        timer = clock.RegisterTimer(ShortDelay,
            RepeatInterval,
            _ =>
            {
                int callbackIndex = Interlocked.Increment(ref callbacksStarted) - 1;
                int runningCount = Interlocked.Increment(ref callbacksRunning);
                if (callbackIndex < observedStates.Length)
                    // ReSharper disable once AccessToModifiedClosure
                    observedStates[callbackIndex] = timer!.State;
                if (callbackIndex == 0)
                    firstCallbackStarted.Set();
                if (runningCount > 1)
                    overlapObserved.Set();

                try
                {
                    callbackAssertions.Record(() =>
                        releaseCallbacks.Wait(OverlapCallbackReleaseWait,
                            TestContext.Current.CancellationToken).Should().BeTrue());
                }
                finally
                {
                    Interlocked.Decrement(ref callbacksRunning);
                    if (Interlocked.Increment(ref callbacksCompletedCount) >= 2)
                        callbacksCompleted.Set();
                }
            },
            TestContext.Current.CancellationToken,
            timerOptions: timerOptions);
        using (timer)
        {
            firstCallbackStarted.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
            overlapObserved.Wait(OverlapSecondCallbackStartWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
            callbackAssertions.ThrowIfRecorded();
            timer.State.Should().Be(TimerState.RepeatProcessingCallback);
            observedStates[0].Should().Be(TimerState.RepeatProcessingCallback);
            observedStates[1].Should().Be(TimerState.RepeatProcessingCallback);
            timer.CallbacksProcessing.Should().BeTrue();

            releaseCallbacks.Set();
            callbacksCompleted.Wait(OverlapSynchronizationWait,
                TestContext.Current.CancellationToken).Should().BeTrue();
            callbackAssertions.ThrowIfRecorded();
        }
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that when overlapping callbacks are enabled by
    ///   <see cref="IntervalTimerOptions.ResetIntervalBeforeCallback"/> being <c>true</c>, completing one
    ///   callback while another is still running transitions the registration to
    ///   <see cref="TimerState.ProcessingCallback"/> until the final overlapping callback completes.
    /// </summary>
    [Fact]
    public void RegisterTimer_Repeating_WithResetIntervalBeforeCallbackTrue_WhenOneOverlapCompletes_StateBecomesProcessingCallback ()
    {
        IPrimeClock clock = new PrimeClock();
        IntervalTimerOptions timerOptions = new() { ResetIntervalBeforeCallback = true };
        using CallbackAssertionCapture callbackAssertions = new();
        using ManualResetEventSlim firstCallbackStarted = new(false);
        using ManualResetEventSlim secondCallbackStarted = new(false);
        using ManualResetEventSlim firstCallbackMayExit = new(false);
        using ManualResetEventSlim secondCallbackMayExit = new(false);
        using ManualResetEventSlim firstCallbackCompleted = new(false);
        int callbacksStarted = 0;

        IClockIntervalTimer? timer = null;
        timer = clock.RegisterTimer(ShortDelay,
            RepeatInterval,
            _ =>
            {
                int callbackIndex = Interlocked.Increment(ref callbacksStarted);
                if (callbackIndex == 1)
                {
                    firstCallbackStarted.Set();
                    callbackAssertions.Record(() =>
                        firstCallbackMayExit.Wait(OverlapCallbackReleaseWait,
                            TestContext.Current.CancellationToken).Should().BeTrue());
                    firstCallbackCompleted.Set();
                    return;
                }

                if (callbackIndex != 2)
                {
                    return;
                }

                secondCallbackStarted.Set();
                callbackAssertions.Record(() =>
                    secondCallbackMayExit.Wait(OverlapCallbackReleaseWait,
                        TestContext.Current.CancellationToken).Should().BeTrue());
            },
            TestContext.Current.CancellationToken,
            timerOptions: timerOptions);
        using (timer)
        {
            firstCallbackStarted.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
            secondCallbackStarted.Wait(OverlapSecondCallbackStartWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
            callbackAssertions.ThrowIfRecorded();

            firstCallbackMayExit.Set();

            firstCallbackCompleted.Wait(GetCallbackWaitTimeout(RepeatInterval.ToTimeSpan(), WaitMargin.ToTimeSpan()), TestContext.Current.CancellationToken).Should().BeTrue();
            WaitUntilCondition(
                () => timer.State == TimerState.ProcessingCallback,
                StateSettleWaitTimeout,
                "Timed out waiting for timer state to settle to ProcessingCallback.",
                TestContext.Current.CancellationToken);
            timer.CallbacksProcessing.Should().BeTrue();
            callbackAssertions.ThrowIfRecorded();

            secondCallbackMayExit.Set();
            WaitUntilCondition(
                () => timer.State == TimerState.RepeatCycle,
                StateSettleWaitTimeout,
                "Timed out waiting for timer state to settle to RepeatCycle.",
                TestContext.Current.CancellationToken);
            callbackAssertions.ThrowIfRecorded();
        }
    }
    //----------------------------------------------------------------------------

    #endregion Repeating and reset behavior

    #region Change

    /// <summary>
    ///   Verifies that <see cref="IClockIntervalTimer.Change(Duration)"/> on an active one-shot
    ///   timer reschedules the next fire to the new interval.
    /// </summary>
    [Fact]
    public void RegisterTimer_OneShot_ChangeBeforeFire_NextFireAtNewInterval ()
    {
        IPrimeClock clock = new PrimeClock();
        Duration newInterval = Duration.FromMilliseconds(100);
        ManualResetEventSlim signal = new(false);
        Instant? firedAt = null;

        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromSeconds(2),
            () =>
            {
                firedAt = clock.NowInstant;
                signal.Set();
            },
            cancellationToken: TestContext.Current.CancellationToken);
        clock.Sleep(ShortDelay);
        timer.Change(newInterval).Should().BeTrue();
        timer.State.Should().Be(TimerState.Active);
        Instant afterChange = clock.NowInstant;
        signal.Wait(GetFirstCallbackWaitTimeout(newInterval.ToTimeSpan(), WaitMargin.ToTimeSpan()), TestContext.Current.CancellationToken).Should().BeTrue();
        (firedAt!.Value - afterChange).Should().BeGreaterThanOrEqualTo(newInterval.Minus(TimingTolerance));
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that calling <see cref="IClockIntervalTimer.Change(Duration)"/> on a completed
    ///   one-shot timer reschedules and fires the callback again, then completes.
    /// </summary>
    [Fact]
    public void RegisterTimer_OneShot_ChangeAfterFire_ReschedulesAndFiresAgain ()
    {
        IPrimeClock clock = new PrimeClock();
        Duration secondInterval = Duration.FromMilliseconds(90);
        ManualResetEventSlim signal = new(false);
        int count = 0;

        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay, () =>
        {
            count++;
            if (count == 1 || count == 2)
                signal.Set();
        }, cancellationToken: TestContext.Current.CancellationToken);
        signal.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        clock.Sleep(CallbackSettle);
        timer.State.Should().Be(TimerState.Completed);
        signal.Reset();
        timer.Change(secondInterval).Should().BeTrue();
        timer.State.Should().Be(TimerState.Active);
        Instant start = clock.NowInstant;
        bool secondFired = signal.Wait(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        secondFired.Should().BeTrue("second callback should fire after Change(interval) on completed one-shot");
        count.Should().Be(2);
        clock.Sleep(CallbackSettle);
        timer.State.Should().Be(TimerState.Completed);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="IClockIntervalTimer.Change(Duration, Duration)"/> on a repeating
    ///   timer updates both the next due time and the repeat interval for subsequent callbacks.
    /// </summary>
    [Fact]
    public void RegisterTimer_Repeating_ChangeNextAndRepeatInterval_NextFiresAtNewIntervals ()
    {
        const int TargetCount = 3;
        IPrimeClock clock = new PrimeClock();
        Duration newFirst = Duration.FromMilliseconds(70);
        Duration newRepeat = Duration.FromMilliseconds(55);
        ManualResetEventSlim signal = new(false);
        List<Instant> times = [];

        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromSeconds(1),
            RepeatInterval,
            () =>
            {
                times.Add(clock.NowInstant);
                if (times.Count >= TargetCount)
                    signal.Set();
            },
            cancellationToken: TestContext.Current.CancellationToken);
        clock.Sleep(ShortDelay);
        timer.Change(newFirst, newRepeat).Should().BeTrue();
        Instant start = clock.NowInstant;
        signal.Wait(GetCallbackWaitTimeout((newFirst + newRepeat + newRepeat).ToTimeSpan(), WaitMargin.ToTimeSpan()),
            TestContext.Current.CancellationToken).Should().BeTrue();
        times.Count.Should().BeGreaterThan(TargetCount - 1);
        (times[0] - start).Should().BeGreaterThanOrEqualTo(newFirst.Minus(TimingTolerance));
        if (times.Count >= 2)
            (times[1] - times[0]).Should().BeGreaterThanOrEqualTo(newRepeat.Minus(TimingTolerance));
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that calling <see cref="IClockIntervalTimer.Change(Duration, Duration)"/> on a
    ///   one-shot timer with a positive repeat interval throws <see cref="InvalidOperationException"/>.
    /// </summary>
    [Fact]
    public void RegisterTimer_OneShot_ChangeToRepeating_ThrowsInvalidOperationException ()
    {
        IPrimeClock clock = new PrimeClock();
        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromSeconds(1),
            () => { },
            cancellationToken: TestContext.Current.CancellationToken);
        AssertChangeToRepeatingThrows(timer);
    }
    //----------------------------------------------------------------------------

    #endregion Change

    #region Stop / Start

    /// <summary>
    ///   Verifies that <see cref="IClockTimer.Stop"/> sets state to
    ///   <see cref="TimerState.Disabled"/>, and <see cref="IClockTimer.Start"/> after
    ///   <see cref="IClockIntervalTimer.Change(Duration)"/> reschedules and allows the callback to fire.
    /// </summary>
    [Fact]
    public void RegisterTimer_Stop_StateDisabled_Start_Reschedules ()
    {
        IPrimeClock clock = new PrimeClock();
        ManualResetEventSlim signal = new(false);
        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromSeconds(2),
            signal.Set,
            cancellationToken: TestContext.Current.CancellationToken);
        clock.Sleep(ShortDelay);
        timer.Stop().Should().BeTrue();
        timer.State.Should().Be(TimerState.Disabled);
        timer.IsActive.Should().BeTrue("disabled timers are still active until cancelled, disposed, or completed");
        timer.Enabled.Should().BeFalse();
        signal.Wait(ShortDelay.ToTimeSpan(), TestContext.Current.CancellationToken).Should().BeFalse();
        timer.Change(ShortDelay).Should().BeTrue();
        timer.Start().Should().BeTrue();
        timer.State.Should().Be(TimerState.Active);
        signal.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
    }
    //----------------------------------------------------------------------------

    #endregion Stop / Start

    #region Async and Unsafe

    /// <summary>
    ///   Verifies that a one-shot async timer invokes the callback, the returned
    ///   <see cref="ValueTask"/> completes, and state becomes <see cref="TimerState.Completed"/>.
    /// </summary>
    [Fact]
    public void RegisterAsyncTimer_OneShot_ValueTaskCompletesAndStateCompleted ()
    {
        IPrimeClock clock = new PrimeClock();
        ManualResetEventSlim signal = new(false);
        Instant? firedAt = null;

        using IClockIntervalTimer timer = clock.RegisterAsyncTimer(ShortDelay, ct =>
        {
            firedAt = clock.NowInstant;
            signal.Set();
            return default;
        }, cancellationToken: TestContext.Current.CancellationToken);
        Instant start = clock.NowInstant;
        signal.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        clock.Sleep(CallbackSettle);
        timer.State.Should().Be(TimerState.Completed);
        (firedAt!.Value - start).Should().BeGreaterThanOrEqualTo(ShortDelay.Minus(TimingTolerance));
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="ClockIntervalTimerRegistration"/> supports
    ///   <see cref="TimerCallbackKind.SimpleAction"/> and completes after invoking the callback.
    /// </summary>
    [Fact]
    public void ClockIntervalTimerRegistration_WithSimpleActionCallback_InvokesCallbackAndCompletes ()
    {
        IPrimeClock clock = new PrimeClock();
        using ManualResetEventSlim callbackInvoked = new(false);
        using IClockIntervalTimer timer = new ClockIntervalTimerRegistration(clock,
            ShortDelay.ToTimeSpan(),
            Timeout.InfiniteTimeSpan,
            TimerCallbackKind.SimpleAction,
            callbackInvoked.Set,
            null,
            null,
            TestContext.Current.CancellationToken);

        callbackInvoked.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        clock.Sleep(CallbackSettle);
        timer.State.Should().Be(TimerState.Completed);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="ClockIntervalTimerRegistration"/> supports
    ///   <see cref="TimerCallbackKind.ContextActionWithToken"/> and passes both callback
    ///   state and registration cancellation token to the callback.
    /// </summary>
    [Fact]
    public void ClockIntervalTimerRegistration_WithContextActionWithTokenCallback_PassesStateAndCancellationToken ()
    {
        IPrimeClock clock = new PrimeClock();
        object state = new();
        using CancellationTokenSource cancellationTokenSource = new();
        using ManualResetEventSlim callbackInvoked = new(false);
        object? receivedState = null;
        CancellationToken? receivedToken = null;

        using IClockIntervalTimer timer = new ClockIntervalTimerRegistration(clock,
            ShortDelay.ToTimeSpan(),
            Timeout.InfiniteTimeSpan,
            TimerCallbackKind.ContextActionWithToken,
            (Action<ClockTimerCallbackContext, CancellationToken>)((ClockTimerCallbackContext callbackContext, CancellationToken cancellationToken) =>
            {
                receivedState = callbackContext.CallbackState;
                receivedToken = cancellationToken;
                callbackInvoked.Set();
            }),
            state,
            null,
            cancellationTokenSource.Token);

        callbackInvoked.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        receivedState.Should().BeSameAs(state);
        receivedToken.Should().NotBeNull();
        receivedToken!.Value.Should().Be(cancellationTokenSource.Token);
        clock.Sleep(CallbackSettle);
        timer.State.Should().Be(TimerState.Completed);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that a one-shot async timer with state passes the state to the callback
    ///   via <see cref="ClockTimerCallbackContext"/> (and receives a cancellation token).
    /// </summary>
    [Fact]
    public void RegisterAsyncTimer_OneShotWithContext_ReceivesStateAndToken ()
    {
        IPrimeClock clock = new PrimeClock();
        object state = new();
        ManualResetEventSlim signal = new(false);
        object? receivedState = null;

        using IClockIntervalTimer timer = clock.RegisterAsyncTimer(ShortDelay, (callbackContext, ct) =>
        {
            receivedState = callbackContext.CallbackState;
            signal.Set();
            return default;
        }, TestContext.Current.CancellationToken, state);
        signal.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        receivedState.Should().BeSameAs(state);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="ClockIntervalTimerRegistration"/> supports
    ///   <see cref="TimerCallbackKind.SimpleAsync"/> and completes after the async callback
    ///   returns a completed <see cref="ValueTask"/>.
    /// </summary>
    [Fact]
    public void ClockIntervalTimerRegistration_WithSimpleAsyncCallback_InvokesCallbackAndCompletes ()
    {
        IPrimeClock clock = new PrimeClock();
        using ManualResetEventSlim callbackInvoked = new(false);

        using IClockIntervalTimer timer = new ClockIntervalTimerRegistration(clock,
            ShortDelay.ToTimeSpan(),
            Timeout.InfiniteTimeSpan,
            TimerCallbackKind.SimpleAsync,
            (Func<CancellationToken, ValueTask>)(_ =>
            {
                callbackInvoked.Set();
                return default;
            }),
            null,
            null,
            TestContext.Current.CancellationToken);

        callbackInvoked.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        clock.Sleep(CallbackSettle);
        timer.State.Should().Be(TimerState.Completed);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that a repeating async timer with default
    ///   <see cref="IntervalTimerOptions.ResetIntervalBeforeCallback"/> (<c>false</c>) schedules the next tick
    ///   only after the async callback completes (not from callback start).
    /// </summary>
    [Fact]
    public void RegisterAsyncTimer_Repeating_CountdownAfterCallback_NextTickAfterAsyncCallbackCompletes ()
    {
        IPrimeClock clock = new PrimeClock();
        Duration asyncWork = Duration.FromMilliseconds(80);
        List<Instant> callbackStarts = [];
        ManualResetEventSlim signal = new(false);

        using IClockIntervalTimer timer = clock.RegisterAsyncTimer(ShortDelay,
            RepeatInterval,
            async (ct) =>
            {
                callbackStarts.Add(clock.NowInstant);
                await Task.Delay(asyncWork.ToTimeSpan(), ct);
                if (callbackStarts.Count >= 2)
                    signal.Set();
            },
            TestContext.Current.CancellationToken);
        signal.Wait(GetCallbackWaitTimeout((ShortDelay + asyncWork + RepeatInterval).ToTimeSpan(), WaitMargin.ToTimeSpan()),
            TestContext.Current.CancellationToken).Should().BeTrue();
        callbackStarts.Count.Should().BeGreaterThan(1);
        Duration betweenFirstAndSecond = callbackStarts[1] - callbackStarts[0];
        betweenFirstAndSecond.Should().BeGreaterThan(RepeatInterval,
            "next tick must be scheduled after async callback completes, so gap includes repeat interval plus async work");
        // Do not assert a tight upper bound here: under CPU load and parallel test execution, scheduler latency can
        // extend the observed gap while still preserving the required behavior (countdown starts after callback completion).
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="IClockTimer.CallbacksProcessing"/> returns <c>false</c> once the
    ///   registration is cancelled, even if an async callback is still in flight.
    /// </summary>
    [Fact]
    public void RegisterAsyncTimer_CallbackRunning_WhenCancelled_CallbacksProcessingReturnsFalse ()
    {
        IPrimeClock clock = new PrimeClock();
        using CancellationTokenSource cts = new();
        using ManualResetEventSlim callbackStarted = new(false);
        using SemaphoreSlim allowCallbackToExit = new(0, 1);
        using IClockIntervalTimer timer = clock.RegisterAsyncTimer(ShortDelay,
            async ct =>
            {
                callbackStarted.Set();
                await allowCallbackToExit.WaitAsync(GetAsyncTimerCallbackHoldTimeoutMilliseconds(WaitMargin.ToTimeSpan()), ct);
            },
            cts.Token);

        callbackStarted.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        cts.Cancel();
        WaitUntilCondition(
            () => timer.IsCancelled,
            StateSettleWaitTimeout,
            "Timed out waiting for timer to report cancelled.",
            TestContext.Current.CancellationToken);
        timer.CallbacksProcessing.Should().BeFalse();
        timer.State.Should().Be(TimerState.Cancelled);
        allowCallbackToExit.Release();
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that callbacks from two independent timers can run concurrently on real time.
    /// </summary>
    [Fact]
    public void RegisterTimer_TwoIndependentTimers_CanRunCallbacksConcurrently ()
    {
        IPrimeClock clock = new PrimeClock();
        using ManualResetEventSlim firstEntered = new(false);
        using ManualResetEventSlim secondEntered = new(false);
        using ManualResetEventSlim overlapObserved = new(false);
        using SemaphoreSlim allowExit = new(0, 2);
        int inFlight = 0;
        int maxInFlight = 0;

        using IClockIntervalTimer timer1 = clock.RegisterAsyncTimer(Duration.FromMilliseconds(30),
            ct => Callback(firstEntered, ct),
            TestContext.Current.CancellationToken);
        using IClockIntervalTimer timer2 = clock.RegisterAsyncTimer(Duration.FromMilliseconds(30),
            ct => Callback(secondEntered, ct),
            TestContext.Current.CancellationToken);

        TimeSpan concurrentTimerWaitTimeout =
            GetFirstCallbackWaitTimeout(Duration.FromMilliseconds(30).ToTimeSpan(), WaitMargin.ToTimeSpan());
        firstEntered.Wait(concurrentTimerWaitTimeout, TestContext.Current.CancellationToken)
            .Should().BeTrue();
        secondEntered.Wait(concurrentTimerWaitTimeout, TestContext.Current.CancellationToken)
            .Should().BeTrue();
        overlapObserved.Wait(Duration.FromSeconds(1).ToTimeSpan(), TestContext.Current.CancellationToken).Should().BeTrue();
        maxInFlight.Should().BeGreaterThan(1);

        allowExit.Release(2);
        return;

        ValueTask Callback (ManualResetEventSlim enteredSignal, CancellationToken ct)
        {
            enteredSignal.Set();
            int current = Interlocked.Increment(ref inFlight);
            int recordedMaxInFlight = Volatile.Read(ref maxInFlight);
            while (current > recordedMaxInFlight)
            {
                int observedMaxInFlight = Interlocked.CompareExchange(ref maxInFlight, current, recordedMaxInFlight);
                if (observedMaxInFlight == recordedMaxInFlight)
                {
                    break;
                }

                recordedMaxInFlight = observedMaxInFlight;
            }

            if (current > 1)
            {
                overlapObserved.Set();
            }

            return RunAsync();
            async ValueTask RunAsync ()
            {
                try
                {
                    await allowExit.WaitAsync(GetAsyncTimerCallbackHoldTimeoutMilliseconds(Duration.FromSeconds(2).ToTimeSpan()), ct);
                }
                finally
                {
                    Interlocked.Decrement(ref inFlight);
                }
            }
        }
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that disposing a timer while an async callback is active does not throw and transitions the timer
    ///   out of active processing state.
    /// </summary>
    [Fact]
    public void RegisterAsyncTimer_CallbackRunning_WhenDisposed_StopsActiveProcessing ()
    {
        IPrimeClock clock = new PrimeClock();
        using CancellationTokenSource cts = new();
        using ManualResetEventSlim callbackStarted = new(false);
        using SemaphoreSlim allowExit = new(0, 1);
        IClockIntervalTimer timer = clock.RegisterAsyncTimer(Duration.FromMilliseconds(30),
            async ct =>
            {
                callbackStarted.Set();
                await allowExit.WaitAsync(GetAsyncTimerCallbackHoldTimeoutMilliseconds(WaitMargin.ToTimeSpan()), ct);
            },
            cts.Token);
        using (timer)
        {
            callbackStarted.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();

            Action act = () => timer.Dispose();
            act.Should().NotThrow();
            WaitUntilCondition(
                () => !timer.CallbacksProcessing,
                StateSettleWaitTimeout,
                "Timed out waiting for CallbacksProcessing to become false.",
                TestContext.Current.CancellationToken);
            timer.State.Should().Be(TimerState.Disposed);
            allowExit.Release();
        }
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that with Unsafe option the timer callback is invoked (execution context is not
    ///   captured/restored).
    /// </summary>
    [Fact]
    public void RegisterTimer_UnsafeOption_CallbackInvoked ()
    {
        IPrimeClock clock = new PrimeClock();
        ManualResetEventSlim signal = new(false);

        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay, signal.Set,
            TestContext.Current.CancellationToken,
            timerOptions: new IntervalTimerOptions { CallbackExecutionContext = TimerCallbackExecutionContext.Unsafe });
        bool fired = signal.Wait((WaitMargin + ShortDelay + Duration.FromSeconds(1)).ToTimeSpan(),
            TestContext.Current.CancellationToken);
        fired.Should().BeTrue("callback should fire within timeout when using Unsafe option");
        clock.Sleep(CallbackSettle);
        timer.State.Should().Be(TimerState.Completed);
    }
    //----------------------------------------------------------------------------

    #endregion Async and Unsafe

    #region Enabled / Stop / Dispose lifecycle

    /// <summary>
    ///   Sentinel duration representing a non-repeating (Infinite) interval for Duration-based APIs.
    /// </summary>
    private static readonly Duration InfiniteDuration = Duration.FromTimeSpan(Timeout.InfiniteTimeSpan);

    /// <summary>
    ///   Verifies the <see cref="IClockTimer.Enabled"/> setter mirrors Stop/Start and that Enabled is false
    ///   when cancelled; setting Enabled while cancelled is a no-op.
    /// </summary>
    [Fact]
    public void RegisterTimer_EnabledSetter_StopStartAndCancelledNoOp ()
    {
        IPrimeClock clock = new PrimeClock();
        ManualResetEventSlim signal = new(false);
        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromSeconds(2), signal.Set,
            cancellationToken: TestContext.Current.CancellationToken);
        timer.Enabled.Should().BeTrue();
        timer.Enabled = false;
        timer.State.Should().Be(TimerState.Disabled);
        timer.Enabled.Should().BeFalse();
        timer.IsActive.Should().BeTrue();
        timer.Stop().Should().BeFalse();
        timer.Enabled = true;
        timer.State.Should().Be(TimerState.Active);
        timer.Enabled.Should().BeTrue();
        timer.Cancel();
        timer.Enabled.Should().BeFalse();
        timer.Enabled = true;
        timer.State.Should().Be(TimerState.Cancelled);
        timer.Enabled.Should().BeFalse();
        signal.Wait(ShortDelay.ToTimeSpan(), TestContext.Current.CancellationToken).Should().BeFalse();
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies <see cref="IClockIntervalTimer.Change(Duration)"/> after Cancel returns <c>false</c>.
    /// </summary>
    [Fact]
    public void RegisterTimer_ChangeAfterCancel_ReturnsFalse ()
    {
        IPrimeClock clock = new PrimeClock();
        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromSeconds(2), () => { },
            cancellationToken: TestContext.Current.CancellationToken);
        timer.Cancel();
        timer.Change(ShortDelay).Should().BeFalse();
        timer.State.Should().Be(TimerState.Cancelled);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies Change while Disabled stores the next interval and Start applies it so the callback fires.
    /// </summary>
    [Fact]
    public void RegisterTimer_ChangeWhileDisabled_ThenStart_FiresAtChangedInterval ()
    {
        IPrimeClock clock = new PrimeClock();
        ManualResetEventSlim signal = new(false);
        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromSeconds(5), signal.Set,
            cancellationToken: TestContext.Current.CancellationToken);
        timer.Stop().Should().BeTrue();
        timer.Change(ShortDelay).Should().BeTrue();
        signal.Wait(ShortDelay.ToTimeSpan(), TestContext.Current.CancellationToken).Should().BeFalse();
        timer.Start().Should().BeTrue();
        signal.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies a non-positive repeat period is treated as one-shot (fires once, Completes,
    ///   <see cref="IClockIntervalTimer.IsRepeating"/> is false).
    /// </summary>
    /// <param name="repeatMilliseconds">
    ///   Repeat period in milliseconds; negative values map to one-shot.
    /// </param>
    [Theory]
    [InlineData(-1)]
    [InlineData(-50)]
    public void RegisterTimer_NonPositiveRepeat_IsOneShotCompletedAfterOneFire (int repeatMilliseconds)
    {
        IPrimeClock clock = new PrimeClock();
        int invokeCount = 0;
        ManualResetEventSlim signal = new(false);
        Duration repeat = Duration.FromMilliseconds(repeatMilliseconds);
        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay, repeat, () =>
        {
            Interlocked.Increment(ref invokeCount);
            signal.Set();
        }, cancellationToken: TestContext.Current.CancellationToken);
        timer.IsRepeating.Should().BeFalse();
        signal.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        clock.Sleep(WaitMargin);
        Volatile.Read(ref invokeCount).Should().Be(1);
        timer.State.Should().Be(TimerState.Completed);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies Infinite repeat period registers as one-shot and Completes after a single fire.
    /// </summary>
    [Fact]
    public void RegisterTimer_InfiniteRepeat_IsOneShotCompletedAfterOneFire ()
    {
        IPrimeClock clock = new PrimeClock();
        int invokeCount = 0;
        ManualResetEventSlim signal = new(false);
        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay, InfiniteDuration, () =>
        {
            Interlocked.Increment(ref invokeCount);
            signal.Set();
        }, cancellationToken: TestContext.Current.CancellationToken);
        timer.IsRepeating.Should().BeFalse();
        signal.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        clock.Sleep(WaitMargin);
        Volatile.Read(ref invokeCount).Should().Be(1);
        timer.State.Should().Be(TimerState.Completed);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies one-shot <see cref="IClockIntervalTimer.Change(Duration)"/> keeps the timer non-repeating
    ///   after reschedule (Infinite/sentinel mapping on the single-arg Change path).
    /// </summary>
    [Fact]
    public void RegisterTimer_OneShot_ChangeInterval_RemainsNonRepeating ()
    {
        IPrimeClock clock = new PrimeClock();
        int invokeCount = 0;
        ManualResetEventSlim signal = new(false);
        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromSeconds(2), () =>
        {
            Interlocked.Increment(ref invokeCount);
            signal.Set();
        }, cancellationToken: TestContext.Current.CancellationToken);
        timer.IsRepeating.Should().BeFalse();
        timer.Change(ShortDelay).Should().BeTrue();
        timer.IsRepeating.Should().BeFalse();
        signal.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        clock.Sleep(WaitMargin);
        Volatile.Read(ref invokeCount).Should().Be(1);
        timer.State.Should().Be(TimerState.Completed);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies <see cref="IClockIntervalTimer.Change(Duration, Duration)"/> with Infinite repeat keeps
    ///   one-shot semantics after Change.
    /// </summary>
    [Fact]
    public void RegisterTimer_ChangeNextAndInfiniteRepeat_RemainsOneShot ()
    {
        IPrimeClock clock = new PrimeClock();
        int invokeCount = 0;
        ManualResetEventSlim signal = new(false);
        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromSeconds(2), () =>
        {
            Interlocked.Increment(ref invokeCount);
            signal.Set();
        }, cancellationToken: TestContext.Current.CancellationToken);
        timer.Change(ShortDelay, InfiniteDuration).Should().BeTrue();
        timer.IsRepeating.Should().BeFalse();
        signal.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        clock.Sleep(WaitMargin);
        Volatile.Read(ref invokeCount).Should().Be(1);
        timer.State.Should().Be(TimerState.Completed);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies Dispose twice is idempotent and subsequent Start/Change/Enabled throw
    ///   <see cref="ObjectDisposedException"/>.
    /// </summary>
    [Fact]
    public void RegisterTimer_DisposeTwice_IsIdempotentAndMembersThrowObjectDisposedException ()
    {
        IPrimeClock clock = new PrimeClock();
        IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromSeconds(2), () => { },
            cancellationToken: TestContext.Current.CancellationToken);
        timer.Dispose();
        timer.Dispose();
        timer.State.Should().Be(TimerState.Disposed);
        timer.IsActive.Should().BeFalse();
        timer.Enabled.Should().BeFalse();
        Action change = () => timer.Change(ShortDelay);
        Action start = () => timer.Start();
        Action setEnabled = () => timer.Enabled = true;
        change.Should().Throw<ObjectDisposedException>();
        start.Should().Throw<ObjectDisposedException>();
        setEnabled.Should().Throw<ObjectDisposedException>();
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies <see cref="IAsyncDisposable.DisposeAsync"/> reaches the same disposed contract as Dispose.
    /// </summary>
    [Fact]
    public async Task RegisterTimer_DisposeAsync_MembersThrowObjectDisposedException ()
    {
        IPrimeClock clock = new PrimeClock();
        IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromSeconds(2), () => { },
            cancellationToken: TestContext.Current.CancellationToken);
        await timer.DisposeAsync();
        timer.State.Should().Be(TimerState.Disposed);
        Action change = () => timer.Change(ShortDelay);
        Action start = () => timer.Start();
        Action setEnabled = () => timer.Enabled = true;
        change.Should().Throw<ObjectDisposedException>();
        start.Should().Throw<ObjectDisposedException>();
        setEnabled.Should().Throw<ObjectDisposedException>();
    }
    //----------------------------------------------------------------------------

    #endregion Enabled / Stop / Dispose lifecycle

    #region Properties

    /// <summary>
    ///   Verifies that the timer returned by RegisterTimer has the expected
    ///   <see cref="IClockIntervalTimer"/> contract properties (ID, IsTimeOfDay, IsRepeating,
    ///   RegisteredInstant, ElapsedTime, TimeUntilNextCallback).
    /// </summary>
    [Fact]
    public void RegisterTimer_ReturnsTimerWithCorrectContractProperties ()
    {
        IPrimeClock clock = new PrimeClock();
        ManualResetEventSlim signal = new(false);
        using IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay, signal.Set,
            cancellationToken: TestContext.Current.CancellationToken);
        timer.Id.Should().BeGreaterThan(0);
        timer.IsTimeOfDay.Should().BeFalse();
        timer.IsRepeating.Should().BeFalse();
        timer.IsCancelled.Should().BeFalse();
        (clock.NowInstant - timer.RegisteredInstant).Should().BeLessThan(Duration.FromSeconds(5));
        timer.ElapsedTime.Should().Be(-1);
        timer.TimeUntilNextCallback.Should().BeInRange(0L, (long)(ShortDelay + WaitMargin).TotalMilliseconds);
        signal.Wait(FirstCallbackWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        clock.Sleep(CallbackSettle);
        timer.ElapsedTime.Should().BeGreaterThanOrEqualTo(0);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that registering with <see cref="Duration.MaxValue"/> can overflow scheduling math and throws
    ///   <see cref="OverflowException"/>.
    /// </summary>
    [Fact]
    public void RegisterTimer_OneShotDurationMaxValue_ThrowsOverflowException ()
    {
        IPrimeClock clock = new PrimeClock();
        Action act = () => clock.RegisterTimer(Duration.MaxValue, () => { }, TestContext.Current.CancellationToken);
        act.Should().Throw<OverflowException>();
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="IClockIntervalTimer.Change(Duration)"/> throws
    ///   <see cref="ObjectDisposedException"/> after the timer registration has been disposed.
    /// </summary>
    [Fact]
    public void RegisterTimer_AfterDispose_Change_ThrowsObjectDisposedException ()
    {
        IPrimeClock clock = new PrimeClock();
        IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromSeconds(2),
            () => { },
            cancellationToken: TestContext.Current.CancellationToken);
        timer.Dispose();
        Action act = () => timer.Change(Duration.FromMilliseconds(50));
        act.Should().Throw<ObjectDisposedException>();
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="IClockTimer.Start"/> throws
    ///   <see cref="ObjectDisposedException"/> after the timer registration has been disposed.
    /// </summary>
    [Fact]
    public void RegisterTimer_AfterDispose_Start_ThrowsObjectDisposedException ()
    {
        IPrimeClock clock = new PrimeClock();
        IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromSeconds(2),
            () => { },
            cancellationToken: TestContext.Current.CancellationToken);
        timer.Dispose();
        Action act = () => timer.Start();
        act.Should().Throw<ObjectDisposedException>();
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that setting <see cref="IClockTimer.Enabled"/> throws
    ///   <see cref="ObjectDisposedException"/> after the timer registration has been disposed.
    /// </summary>
    [Fact]
    public void RegisterTimer_AfterDispose_SetEnabled_ThrowsObjectDisposedException ()
    {
        IPrimeClock clock = new PrimeClock();
        IClockIntervalTimer timer = clock.RegisterTimer(ShortDelay + Duration.FromSeconds(2),
            () => { },
            cancellationToken: TestContext.Current.CancellationToken);
        timer.Dispose();
        Action act = () => timer.Enabled = true;
        act.Should().Throw<ObjectDisposedException>();
    }
    //----------------------------------------------------------------------------

    #endregion Properties

    #region FakeClock lifecycle / schedule / metrics

    /// <summary>
    ///   Wait budget for FakeClock reflected-tick and AsyncLocal coordination.
    /// </summary>
    private static readonly TimeSpan ThreadSyncWaitMargin = TimeSpan.FromSeconds(5);

    /// <summary>
    ///   Fixed UTC instant used by FakeClock interval scenarios.
    /// </summary>
    private static readonly Instant FakeUtcMorning = Instant.FromUtc(2025, 6, 15, 10, 0, 0);

    /// <summary>
    ///   Creates a repeating interval registration against <paramref name="fake"/> with a long initial delay
    ///   so only reflected <c>OnTimerTick</c> drives fires.
    /// </summary>
    /// <param name="fake">Virtual clock.</param>
    /// <param name="callback">User callback.</param>
    /// <param name="options">Optional interval options.</param>
    /// <returns>The armed registration.</returns>
    private static IClockIntervalTimer CreateRepeatingForReflectedTick (FakeClock fake, Action callback,
        IntervalTimerOptions? options = null)
    {
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        return clock.RegisterTimer(Duration.FromHours(24), Duration.FromHours(1), callback,
            TestContext.Current.CancellationToken, timerOptions: options);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Regression: after the first synchronous interval tick, <see cref="IClockIntervalTimer.TimeUntilNextCallback"/>
    ///   must reflect the full repeat interval (not a spurious sub-interval).
    /// </summary>
    [Fact]
    public void RegisterTimer_Repeating_AfterFirstCallback_TimeUntilNextReflectsFullRepeat ()
    {
        FakeClock fake = new(FakeUtcMorning);
        using ManualResetEventSlim entered = new(false);
        using IClockIntervalTimer timer = CreateRepeatingForReflectedTick(fake, entered.Set);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        onTimerTick.Invoke(timer, [null]);
        entered.Wait(ThreadSyncWaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        long msUntilNext = timer.TimeUntilNextCallback;
        long minExpected = (long)Duration.FromMinutes(55).TotalMilliseconds;
        long maxExpected = (long)(Duration.FromHours(1) + Duration.FromMinutes(5)).TotalMilliseconds;
        msUntilNext.Should().BeInRange(minExpected, maxExpected);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies Cancel then a further reflected <c>OnTimerTick</c> does not invoke and Start returns false.
    /// </summary>
    [Fact]
    public void Repeating_CancelThenOnTimerTick_DoesNotInvokeAndStartReturnsFalse ()
    {
        FakeClock fake = new(FakeUtcMorning);
        int invokeCount = 0;
        using IClockIntervalTimer timer = CreateRepeatingForReflectedTick(fake,
            () => Interlocked.Increment(ref invokeCount));
        timer.Cancel();
        timer.State.Should().Be(TimerState.Cancelled);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        onTimerTick.Invoke(timer, [null]);
        Volatile.Read(ref invokeCount).Should().Be(0);
        timer.Start().Should().BeFalse();
        timer.IsActive.Should().BeFalse();
        timer.Enabled.Should().BeFalse();
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies Stop then a further reflected <c>OnTimerTick</c> does not invoke; Stop when already disabled
    ///   returns false; Start restores Active.
    /// </summary>
    [Fact]
    public void Repeating_StopThenOnTimerTick_DoesNotInvoke_StopWhenDisabledReturnsFalse ()
    {
        FakeClock fake = new(FakeUtcMorning);
        int invokeCount = 0;
        using IClockIntervalTimer timer = CreateRepeatingForReflectedTick(fake,
            () => Interlocked.Increment(ref invokeCount));
        timer.Stop().Should().BeTrue();
        timer.State.Should().Be(TimerState.Disabled);
        timer.IsActive.Should().BeTrue();
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        onTimerTick.Invoke(timer, [null]);
        Volatile.Read(ref invokeCount).Should().Be(0);
        timer.Stop().Should().BeFalse();
        timer.Start().Should().BeTrue();
        timer.State.Should().Be(TimerState.Active);
        onTimerTick.Invoke(timer, [null]);
        Volatile.Read(ref invokeCount).Should().Be(1);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies Dispose then a further reflected <c>OnTimerTick</c> does not invoke (dispose skip leg).
    /// </summary>
    [Fact]
    public void Repeating_DisposeThenOnTimerTick_DoesNotInvoke ()
    {
        FakeClock fake = new(FakeUtcMorning);
        int invokeCount = 0;
        IClockIntervalTimer timer = CreateRepeatingForReflectedTick(fake,
            () => Interlocked.Increment(ref invokeCount));
        timer.Dispose();
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        onTimerTick.Invoke(timer, [null]);
        Volatile.Read(ref invokeCount).Should().Be(0);
        timer.State.Should().Be(TimerState.Disposed);
        timer.IsActive.Should().BeFalse();
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies Enabled=false alone causes reflected <c>OnTimerTick</c> to skip user invoke (!InternalEnabled skip leg).
    /// </summary>
    [Fact]
    public void Repeating_EnabledFalseThenOnTimerTick_DoesNotInvoke ()
    {
        FakeClock fake = new(FakeUtcMorning);
        int invokeCount = 0;
        using IClockIntervalTimer timer = CreateRepeatingForReflectedTick(fake,
            () => Interlocked.Increment(ref invokeCount));
        timer.Enabled = false;
        timer.State.Should().Be(TimerState.Disabled);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        onTimerTick.Invoke(timer, [null]);
        Volatile.Read(ref invokeCount).Should().Be(0);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies DisposeAsync then reflected <c>OnTimerTick</c> does not invoke and Change throws ODE.
    /// </summary>
    [Fact]
    public async Task Repeating_DisposeAsyncThenOnTimerTick_DoesNotInvoke ()
    {
        FakeClock fake = new(FakeUtcMorning);
        int invokeCount = 0;
        IClockIntervalTimer timer = CreateRepeatingForReflectedTick(fake,
            () => Interlocked.Increment(ref invokeCount));
        await timer.DisposeAsync();
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        onTimerTick.Invoke(timer, [null]);
        Volatile.Read(ref invokeCount).Should().Be(0);
        Action change = () => timer.Change(Duration.FromHours(1));
        change.Should().Throw<ObjectDisposedException>();
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies default Capture execution context flows AsyncLocal into a child Task started from a
    ///   ContextAction callback invoked via reflected <c>OnTimerTick</c>.
    /// </summary>
    [Fact]
    public void Register_CaptureContext_AsyncLocalFlowsToChildTaskFromCallback ()
    {
        FakeClock fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        AsyncLocal<string> ambient = new();
        ambient.Value = "captured-value";
        string? observedInChild = null;
        using ManualResetEventSlim done = new(false);
        using IClockIntervalTimer timer = clock.RegisterTimer(Duration.FromHours(24),
            _ =>
            {
                Task child = Task.Run(() => observedInChild = ambient.Value);
                child.Wait(ThreadSyncWaitMargin).Should().BeTrue();
                done.Set();
            },
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        onTimerTick.Invoke(timer, [null]);
        done.Wait(ThreadSyncWaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        observedInChild.Should().Be("captured-value");
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies Unsafe option suppresses AsyncLocal flow into a child Task started from the callback
    ///   while still invoking the user callback.
    /// </summary>
    [Fact]
    public void Register_UnsafeOption_AsyncLocalDoesNotFlowToChildTaskFromCallback ()
    {
        FakeClock fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        AsyncLocal<string> ambient = new();
        ambient.Value = "should-not-flow";
        string? observedInChild = "sentinel";
        using ManualResetEventSlim done = new(false);
        IntervalTimerOptions options = new()
        {
            CallbackExecutionContext = TimerCallbackExecutionContext.Unsafe
        };
        using IClockIntervalTimer timer = clock.RegisterTimer(Duration.FromHours(24),
            _ =>
            {
                Task child = Task.Run(() => observedInChild = ambient.Value);
                child.Wait(ThreadSyncWaitMargin).Should().BeTrue();
                done.Set();
            },
            TestContext.Current.CancellationToken,
            timerOptions: options);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        onTimerTick.Invoke(timer, [null]);
        done.Wait(ThreadSyncWaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        observedInChild.Should().BeNull();
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies Capture + ContextActionWithToken still flows AsyncLocal and receives the registration token.
    /// </summary>
    [Fact]
    public void Register_CaptureContext_ContextActionWithToken_AsyncLocalFlowsAndReceivesToken ()
    {
        FakeClock fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        using CancellationTokenSource cts = new();
        AsyncLocal<int> ambient = new();
        ambient.Value = 42;
        int? observedInChild = null;
        CancellationToken? receivedToken = null;
        using ManualResetEventSlim done = new(false);
        using IClockIntervalTimer timer = new ClockIntervalTimerRegistration(clock,
            TimeSpan.FromHours(24),
            Timeout.InfiniteTimeSpan,
            TimerCallbackKind.ContextActionWithToken,
            (Action<ClockTimerCallbackContext, CancellationToken>)((_, token) =>
            {
                receivedToken = token;
                Task child = Task.Run(() => observedInChild = ambient.Value);
                child.Wait(ThreadSyncWaitMargin).Should().BeTrue();
                done.Set();
            }),
            null,
            null,
            cts.Token);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        onTimerTick.Invoke(timer, [null]);
        done.Wait(ThreadSyncWaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        observedInChild.Should().Be(42);
        receivedToken.Should().NotBeNull();
        receivedToken!.Value.Should().Be(cts.Token);
    }
    //----------------------------------------------------------------------------

#pragma warning disable xUnit1031 // Overlap holds OnTimerTick on a worker; parent drives release.
#pragma warning disable xUnit1051 // Coordination waits use CancellationToken.None so teardown cannot strand callbacks.

    /// <summary>
    ///   Verifies ResetIntervalBeforeCallback overlap keeps CallbacksProcessing true while CallbacksRunning &gt; 0,
    ///   and that cancel mid-overlap clears CallbacksProcessing.
    /// </summary>
    [Fact]
    public void Repeating_ResetBefore_OverlappingOnTimerTick_CallbacksProcessingTrueUntilCancel ()
    {
        FakeClock fake = new(FakeUtcMorning);
        IntervalTimerOptions options = new() { ResetIntervalBeforeCallback = true };
        using CallbackAssertionCapture callbackAssertions = new();
        using ManualResetEventSlim firstEntered = new(false);
        using ManualResetEventSlim secondEntered = new(false);
        using ManualResetEventSlim releaseCallbacks = new(false);
        int invokeCount = 0;
        using IClockIntervalTimer timer = CreateRepeatingForReflectedTick(fake, CallbackAction, options);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        Task firstTickWork = Task.Run(() => onTimerTick.Invoke(timer, [null]));
        firstEntered.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        timer.CallbacksProcessing.Should().BeTrue();
        Task secondTickWork = Task.Run(() => onTimerTick.Invoke(timer, [null]));
        secondEntered.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        timer.CallbacksProcessing.Should().BeTrue();
        timer.State.Should().Be(TimerState.RepeatProcessingCallback);
        timer.Cancel();
        timer.CallbacksProcessing.Should().BeFalse();
        releaseCallbacks.Set();
        firstTickWork.Wait(ThreadSyncWaitMargin).Should().BeTrue();
        secondTickWork.Wait(ThreadSyncWaitMargin).Should().BeTrue();
        Volatile.Read(ref invokeCount).Should().Be(2);
        callbackAssertions.ThrowIfRecorded();
        return;

        void CallbackAction ()
        {
            int n = Interlocked.Increment(ref invokeCount);
            if (n == 1)
                firstEntered.Set();
            else
                secondEntered.Set();
            callbackAssertions.Record(() =>
                releaseCallbacks.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue());
        }
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies incomplete SimpleAsync hold then complete schedules the next tick only after
    ///   completion when ResetIntervalBeforeCallback is false (TimeUntilNext stays unset until complete).
    /// </summary>
    [Fact]
    public void RepeatingAsync_IncompleteThenComplete_NextTickAfterCallbackCompletes ()
    {
        FakeClock fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        using ManualResetEventSlim enteredFirst = new(false);
        using ManualResetEventSlim enteredSecond = new(false);
        TaskCompletionSource<object?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int invokeCount = 0;
        Func<CancellationToken, ValueTask> run = async _ =>
        {
            int n = Interlocked.Increment(ref invokeCount);
            if (n == 1)
            {
                enteredFirst.Set();
                await completion.Task.ConfigureAwait(false);
                return;
            }

            enteredSecond.Set();
        };
        using IClockIntervalTimer timer = new ClockIntervalTimerRegistration(clock,
            TimeSpan.FromHours(24),
            TimeSpan.FromHours(1),
            TimerCallbackKind.SimpleAsync,
            run,
            null,
            null,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        Task firstTickWork = Task.Run(() => onTimerTick.Invoke(timer, [null]));
        enteredFirst.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        timer.TimeUntilNextCallback.Should().Be(-1,
            "reset-before false clears next marker until async completion reschedules");
        completion.SetResult(null);
        firstTickWork.Wait(ThreadSyncWaitMargin).Should().BeTrue();
        SpinWait.SpinUntil(() => !timer.CallbacksProcessing && timer.TimeUntilNextCallback > 0,
            ThreadSyncWaitMargin).Should().BeTrue();
        long untilNext = timer.TimeUntilNextCallback;
        untilNext.Should().BeInRange(
            (long)Duration.FromMinutes(55).TotalMilliseconds,
            (long)(Duration.FromHours(1) + Duration.FromMinutes(5)).TotalMilliseconds);
        onTimerTick.Invoke(timer, [null]);
        enteredSecond.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        Volatile.Read(ref invokeCount).Should().Be(2);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies incomplete ContextAsync hold then complete schedules the next tick only after
    ///   completion (async-kind Logical pressure for ContextAsync alongside SimpleAsync).
    /// </summary>
    [Fact]
    public void RepeatingContextAsync_IncompleteThenComplete_NextTickAfterCallbackCompletes ()
    {
        FakeClock fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        using ManualResetEventSlim enteredFirst = new(false);
        using ManualResetEventSlim enteredSecond = new(false);
        TaskCompletionSource<object?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int invokeCount = 0;
        Func<ClockTimerCallbackContext, CancellationToken, ValueTask> run = async (_, _) =>
        {
            int n = Interlocked.Increment(ref invokeCount);
            if (n == 1)
            {
                enteredFirst.Set();
                await completion.Task.ConfigureAwait(false);
                return;
            }

            enteredSecond.Set();
        };
        using IClockIntervalTimer timer = new ClockIntervalTimerRegistration(clock,
            TimeSpan.FromHours(24),
            TimeSpan.FromHours(1),
            TimerCallbackKind.ContextAsync,
            run,
            null,
            null,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        Task firstTickWork = Task.Run(() => onTimerTick.Invoke(timer, [null]));
        enteredFirst.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        timer.TimeUntilNextCallback.Should().Be(-1,
            "reset-before false clears next marker until async completion reschedules");
        completion.SetResult(null);
        firstTickWork.Wait(ThreadSyncWaitMargin).Should().BeTrue();
        SpinWait.SpinUntil(() => !timer.CallbacksProcessing && timer.TimeUntilNextCallback > 0,
            ThreadSyncWaitMargin).Should().BeTrue();
        long untilNext = timer.TimeUntilNextCallback;
        untilNext.Should().BeInRange(
            (long)Duration.FromMinutes(55).TotalMilliseconds,
            (long)(Duration.FromHours(1) + Duration.FromMinutes(5)).TotalMilliseconds);
        onTimerTick.Invoke(timer, [null]);
        enteredSecond.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        Volatile.Read(ref invokeCount).Should().Be(2);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies disposing while a ContextAsync callback is still incomplete leaves
    ///   <see cref="IClockTimer.CallbacksProcessing"/> false and suppresses further fires after completion.
    /// </summary>
    [Fact]
    public void RepeatingContextAsync_DisposeWhileIncomplete_CallbacksProcessingFalseAndNoFurtherInvoke ()
    {
        FakeClock fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        using ManualResetEventSlim entered = new(false);
        TaskCompletionSource<object?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int invokeCount = 0;
        Func<ClockTimerCallbackContext, CancellationToken, ValueTask> run = async (_, _) =>
        {
            Interlocked.Increment(ref invokeCount);
            entered.Set();
            await completion.Task.ConfigureAwait(false);
        };
        IClockIntervalTimer timer = new ClockIntervalTimerRegistration(clock,
            TimeSpan.FromHours(24),
            TimeSpan.FromHours(1),
            TimerCallbackKind.ContextAsync,
            run,
            null,
            null,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        Task firstTickWork = Task.Run(() => onTimerTick.Invoke(timer, [null]));
        entered.Wait(ThreadSyncWaitMargin, CancellationToken.None).Should().BeTrue();
        timer.Dispose();
        SpinWait.SpinUntil(() => timer.State == TimerState.Disposed, ThreadSyncWaitMargin).Should().BeTrue();
        timer.CallbacksProcessing.Should().BeFalse();
        completion.SetResult(null);
        firstTickWork.Wait(ThreadSyncWaitMargin).Should().BeTrue();
        onTimerTick.Invoke(timer, [null]);
        Volatile.Read(ref invokeCount).Should().Be(1);
        timer.State.Should().Be(TimerState.Disposed);
    }
    //----------------------------------------------------------------------------

#pragma warning restore xUnit1051
#pragma warning restore xUnit1031

    /// <summary>
    ///   Verifies ElapsedTime / TimeUntilNextCallback FakeClock boundaries for one-shot and repeating.
    /// </summary>
    [Fact]
    public void IntervalMetrics_FakeClock_ElapsedAndTimeUntilNextBoundaries ()
    {
        FakeClock fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        long? elapsedInsideCallback = null;
        using ManualResetEventSlim oneShotDone = new(false);
        IClockIntervalTimer? oneShot = null;
        oneShot = clock.RegisterTimer(Duration.FromHours(24),
            () =>
            {
                elapsedInsideCallback = oneShot!.ElapsedTime;
                oneShotDone.Set();
            },
            TestContext.Current.CancellationToken);
        using (oneShot)
        {
            oneShot.ElapsedTime.Should().Be(-1);
            oneShot.TimeUntilNextCallback.Should().BeGreaterThan(0);
            MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
                typeof(ClockIntervalTimerRegistration));
            onTimerTick.Invoke(oneShot, [null]);
            oneShotDone.Wait(ThreadSyncWaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
            elapsedInsideCallback.Should().Be(0);
            oneShot.State.Should().Be(TimerState.Completed);
            oneShot.TimeUntilNextCallback.Should().Be(-1);
            // FakeClock not advanced: last == now → ElapsedTime 0 (last >= now boundary).
            oneShot.ElapsedTime.Should().Be(0);

            using ManualResetEventSlim repeatingDone = new(false);
            using IClockIntervalTimer repeating = clock.RegisterTimer(Duration.FromHours(24), Duration.FromHours(1),
                repeatingDone.Set, TestContext.Current.CancellationToken);
            onTimerTick.Invoke(repeating, [null]);
            repeatingDone.Wait(ThreadSyncWaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
            long untilNext = repeating.TimeUntilNextCallback;
            untilNext.Should().BeInRange(
                (long)Duration.FromMinutes(55).TotalMilliseconds,
                (long)(Duration.FromHours(1) + Duration.FromMinutes(5)).TotalMilliseconds);
            fake.Advance(Duration.FromHours(2));
            repeating.TimeUntilNextCallback.Should().Be(0);
            fake.Advance(Duration.FromMinutes(5));
            repeating.ElapsedTime.Should().BeGreaterThan(0);
        }
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies Infinite initial delay does not arm a due timer (TimeUntilNext is -1; no spontaneous fire).
    /// </summary>
    [Fact]
    public void RegisterTimer_InfiniteInitialDelay_DoesNotArmDueTimer ()
    {
        FakeClock fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        int invokeCount = 0;
        using IClockIntervalTimer timer = clock.RegisterTimer(InfiniteDuration,
            () => Interlocked.Increment(ref invokeCount),
            TestContext.Current.CancellationToken);
        timer.TimeUntilNextCallback.Should().Be(-1);
        timer.State.Should().Be(TimerState.Active);
        fake.Advance(Duration.FromHours(48));
        Volatile.Read(ref invokeCount).Should().Be(0);
        timer.Change(Duration.FromHours(1)).Should().BeTrue();
        timer.TimeUntilNextCallback.Should().BeGreaterThan(0);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies negative next delay via Change does not update the armed due time (ScheduleNext no-op).
    /// </summary>
    [Fact]
    public void Change_NegativeNextDelay_DoesNotUpdateSchedule ()
    {
        FakeClock fake = new(FakeUtcMorning);
        using IClockIntervalTimer timer = CreateRepeatingForReflectedTick(fake, static () => { });
        timer.Change(Duration.FromHours(3), Duration.FromHours(1)).Should().BeTrue();
        long before = timer.TimeUntilNextCallback;
        before.Should().BeGreaterThan((long)Duration.FromHours(2).TotalMilliseconds);
        timer.Change(Duration.FromMilliseconds(-1), Duration.FromHours(1)).Should().BeTrue();
        timer.TimeUntilNextCallback.Should().Be(before);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies ContextAsync one-shot completes after sync-complete ValueTask (async-kind Logical 494 with SimpleAsync).
    /// </summary>
    [Fact]
    public void ClockIntervalTimerRegistration_ContextAsync_SyncComplete_CompletesOneShot ()
    {
        FakeClock fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        using ManualResetEventSlim done = new(false);
        using IClockIntervalTimer timer = new ClockIntervalTimerRegistration(clock,
            TimeSpan.FromHours(24),
            Timeout.InfiniteTimeSpan,
            TimerCallbackKind.ContextAsync,
            (Func<ClockTimerCallbackContext, CancellationToken, ValueTask>)((_, _) =>
            {
                done.Set();
                return default;
            }),
            null,
            null,
            TestContext.Current.CancellationToken);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        onTimerTick.Invoke(timer, [null]);
        done.Wait(ThreadSyncWaitMargin, TestContext.Current.CancellationToken).Should().BeTrue();
        timer.State.Should().Be(TimerState.Completed);
        timer.IsRepeating.Should().BeFalse();
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies registering with an already-cancelled token never fires on reflected tick.
    /// </summary>
    [Fact]
    public void RegisterTimer_AlreadyCancelledToken_OnTimerTickDoesNotInvoke ()
    {
        FakeClock fake = new(FakeUtcMorning);
        IPrimeClock clock = new PrimeClock(fake, DateTimeZone.Utc);
        using CancellationTokenSource cts = new();
        cts.Cancel();
        int invokeCount = 0;
        using IClockIntervalTimer timer = clock.RegisterTimer(Duration.FromHours(24),
            () => Interlocked.Increment(ref invokeCount),
            cts.Token);
        timer.State.Should().Be(TimerState.Cancelled);
        MethodInfo onTimerTick = ClockTimerRegistrationTestReflection.GetIntervalOnTimerTickMethod(
            typeof(ClockIntervalTimerRegistration));
        onTimerTick.Invoke(timer, [null]);
        Volatile.Read(ref invokeCount).Should().Be(0);
    }
    //----------------------------------------------------------------------------

    #endregion FakeClock lifecycle / schedule / metrics
}
//################################################################################

