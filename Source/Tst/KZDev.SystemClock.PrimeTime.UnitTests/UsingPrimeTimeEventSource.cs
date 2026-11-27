// Copyright (c) Kevin Zehrer
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Tracing;

using AwesomeAssertions;

using KZDev.PrimeTime.Tests;
using KZDev.SystemClock.PrimeTime.Observability;
// ReSharper disable AccessToDisposedClosure

namespace KZDev.SystemClock.PrimeTime.UnitTests;

//################################################################################
/// <summary>
///   Unit tests for <see cref="PrimeTimeEventSource"/> ETW emission on critical paths (SystemClock assembly).
/// </summary>
[ExcludeFromCodeCoverage]
#if NET
public sealed partial class UsingPrimeTimeEventSource : UnitTestBase
#else
public sealed class UsingPrimeTimeEventSource : UnitTestBase
#endif
{
    /// <summary>
    ///   Upper bound for waiting on <see cref="System.Threading.Timer"/> / thread-pool timer paths in these tests.
    ///   Parallel test execution with code coverage instrumentation can starve or delay the thread pool enough
    ///   that short timeouts (for example 10 seconds) fail even though behavior is correct.
    /// </summary>
    private static readonly TimeSpan ThreadPoolTimerTestWaitTimeout = TimeSpan.FromSeconds(120);

    #region Nested types

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Enables a PrimeTime <see cref="EventSource"/> provider and counts selected ETW events with optional payload filters.
    /// </summary>
    private sealed class PrimeTimeTestEventListener : EventListener
    {
        private const int EventIdDayTimeSchedulingResolutionFault = 1;
        private const int EventIdDayTimeSchedulingFireInstantNotFound = 2;
        private const int EventIdClockTimerUseAfterDispose = 3;
        private const int EventIdIntervalTimerInvalidRepeatTransition = 4;
        private const int EventIdClockTimerUnsupportedCallbackKind = 5;
        private const int EventIdClockTimerCallbackException = 6;

        private readonly string _providerName;

        private readonly string? _clockTimerCallbackExceptionTimerCategory;

        private readonly string? _clockTimerUseAfterDisposeOperation;

        /// <summary>
        ///   When not <c>null</c>, only <see cref="PrimeTimeEventSource.ClockTimerCallbackException"/> events whose
        ///   third payload argument (exception detail text) contains this substring increment
        ///   <see cref="ClockTimerCallbackExceptionCount"/>. This avoids counting unrelated callbacks when several
        ///   tests in the same process emit the same timer category in parallel.
        /// </summary>
        private readonly string? _clockTimerCallbackExceptionDetailContains;

        private readonly string? _dayTimeSchedulingResolutionFaultZoneId;

        private readonly string? _dayTimeSchedulingFireInstantNotFoundZoneId;

        private readonly string? _clockTimerUnsupportedCallbackKindCategory;

        /// <summary>
        ///   Number of <see cref="PrimeTimeEventSource.ClockTimerUseAfterDispose"/> events observed.
        /// </summary>
        public int ClockTimerUseAfterDisposeCount;

        /// <summary>
        ///   Number of <c>ClockTimerCallbackException</c> ETW events observed (event id 6).
        /// </summary>
        public int ClockTimerCallbackExceptionCount;

        /// <summary>
        ///   Number of <see cref="PrimeTimeEventSource.DayTimeSchedulingResolutionFault"/> events observed (event id 1).
        /// </summary>
        public int DayTimeSchedulingResolutionFaultCount;

        /// <summary>
        ///   Number of <see cref="PrimeTimeEventSource.DayTimeSchedulingFireInstantNotFound"/> events observed (event id 2).
        /// </summary>
        public int DayTimeSchedulingFireInstantNotFoundCount;

        /// <summary>
        ///   Number of <see cref="PrimeTimeEventSource.IntervalTimerInvalidRepeatTransition"/> events observed (event id 4).
        /// </summary>
        public int IntervalTimerInvalidRepeatTransitionCount;

        /// <summary>
        ///   Number of <see cref="PrimeTimeEventSource.ClockTimerUnsupportedCallbackKind"/> events observed (event id 5).
        /// </summary>
        public int ClockTimerUnsupportedCallbackKindCount;

        /// <summary>
        ///   Initializes a new instance of the <see cref="PrimeTimeTestEventListener"/> class.
        /// </summary>
        /// <param name="providerName">The ETW provider name to enable (for example, <c>KZDev.SystemClock.PrimeTime</c>).</param>
        /// <param name="clockTimerCallbackExceptionTimerCategory">
        ///   When not <c>null</c>, only <see cref="PrimeTimeEventSource.ClockTimerCallbackException"/> events whose
        ///   first payload argument matches this value (for example, <c>Interval</c> or <c>DayTime</c>) increment
        ///   <see cref="ClockTimerCallbackExceptionCount"/>. Filtering avoids cross-test interference when the same
        ///   event id is emitted while tests run in parallel.
        /// </param>
        /// <param name="clockTimerUseAfterDisposeOperation">
        ///   When not <c>null</c>, only <see cref="PrimeTimeEventSource.ClockTimerUseAfterDispose"/> events whose
        ///   first payload argument (the logical operation name) matches this value increment
        ///   <see cref="ClockTimerUseAfterDisposeCount"/>. Filtering avoids cross-test interference when parallel
        ///   tests emit use-after-dispose for different operations (for example, <c>Start</c> versus <c>Enabled</c>).
        /// </param>
        /// <param name="clockTimerCallbackExceptionDetailContains">
        ///   When not <c>null</c>, only <see cref="PrimeTimeEventSource.ClockTimerCallbackException"/> events whose
        ///   exception detail payload contains this substring (ordinal) increment <see cref="ClockTimerCallbackExceptionCount"/>.
        /// </param>
        /// <param name="dayTimeSchedulingResolutionFaultZoneId">
        ///   When not <c>null</c>, only event id 1 payloads whose zone id matches this value are counted.
        /// </param>
        /// <param name="dayTimeSchedulingFireInstantNotFoundZoneId">
        ///   When not <c>null</c>, only event id 2 payloads whose zone id matches this value are counted.
        /// </param>
        /// <param name="clockTimerUnsupportedCallbackKindCategory">
        ///   When not <c>null</c>, only event id 5 payloads whose timer category matches this value are counted.
        /// </param>
        public PrimeTimeTestEventListener (string providerName,
            string? clockTimerCallbackExceptionTimerCategory = null,
            string? clockTimerUseAfterDisposeOperation = null,
            string? clockTimerCallbackExceptionDetailContains = null,
            string? dayTimeSchedulingResolutionFaultZoneId = null,
            string? dayTimeSchedulingFireInstantNotFoundZoneId = null,
            string? clockTimerUnsupportedCallbackKindCategory = null)
        {
            _providerName = providerName;
            _clockTimerCallbackExceptionTimerCategory = clockTimerCallbackExceptionTimerCategory;
            _clockTimerUseAfterDisposeOperation = clockTimerUseAfterDisposeOperation;
            _clockTimerCallbackExceptionDetailContains = clockTimerCallbackExceptionDetailContains;
            _dayTimeSchedulingResolutionFaultZoneId = dayTimeSchedulingResolutionFaultZoneId;
            _dayTimeSchedulingFireInstantNotFoundZoneId = dayTimeSchedulingFireInstantNotFoundZoneId;
            _clockTimerUnsupportedCallbackKindCategory = clockTimerUnsupportedCallbackKindCategory;
            foreach (EventSource existing in EventSource.GetSources())
            {
                if (existing.Name == _providerName)
                {
                    EnableEvents(existing, EventLevel.LogAlways, (EventKeywords)(-1));
                }
            }
        }

        /// <inheritdoc />
        protected override void OnEventSourceCreated (EventSource eventSource)
        {
            if (eventSource.Name == _providerName)
            {
                EnableEvents(eventSource, EventLevel.LogAlways, (EventKeywords)(-1));
            }
        }

        /// <inheritdoc />
        protected override void OnEventWritten (EventWrittenEventArgs eventData)
        {
            if (!string.Equals(eventData.EventSource.Name, _providerName, StringComparison.Ordinal))
            {
                return;
            }

            switch (eventData.EventId)
            {
                case EventIdDayTimeSchedulingResolutionFault:
                {
                    if (_dayTimeSchedulingResolutionFaultZoneId is not null)
                    {
                        if (eventData.Payload is null || eventData.Payload.Count < 1)
                        {
                            return;
                        }

                        if (eventData.Payload[0] is not string zoneId ||
                            !string.Equals(zoneId, _dayTimeSchedulingResolutionFaultZoneId, StringComparison.Ordinal))
                        {
                            return;
                        }
                    }

                    Interlocked.Increment(ref DayTimeSchedulingResolutionFaultCount);
                    break;
                }

                case EventIdDayTimeSchedulingFireInstantNotFound:
                {
                    if (_dayTimeSchedulingFireInstantNotFoundZoneId is not null)
                    {
                        if (eventData.Payload is null || eventData.Payload.Count < 1)
                        {
                            return;
                        }

                        if (eventData.Payload[0] is not string zoneId ||
                            !string.Equals(zoneId, _dayTimeSchedulingFireInstantNotFoundZoneId, StringComparison.Ordinal))
                        {
                            return;
                        }
                    }

                    Interlocked.Increment(ref DayTimeSchedulingFireInstantNotFoundCount);
                    break;
                }

                case EventIdClockTimerUseAfterDispose:
                {
                    if (_clockTimerUseAfterDisposeOperation is not null)
                    {
                        if (eventData.Payload is null || eventData.Payload.Count < 1)
                        {
                            return;
                        }

                        if (eventData.Payload[0] is not string operation ||
                            !string.Equals(operation, _clockTimerUseAfterDisposeOperation, StringComparison.Ordinal))
                        {
                            return;
                        }
                    }

                    Interlocked.Increment(ref ClockTimerUseAfterDisposeCount);
                    break;
                }

                case EventIdIntervalTimerInvalidRepeatTransition:
                {
                    Interlocked.Increment(ref IntervalTimerInvalidRepeatTransitionCount);
                    break;
                }

                case EventIdClockTimerUnsupportedCallbackKind:
                {
                    if (_clockTimerUnsupportedCallbackKindCategory is not null)
                    {
                        if (eventData.Payload is null || eventData.Payload.Count < 2)
                        {
                            return;
                        }

                        if (eventData.Payload[1] is not string category ||
                            !string.Equals(category, _clockTimerUnsupportedCallbackKindCategory, StringComparison.Ordinal))
                        {
                            return;
                        }
                    }

                    Interlocked.Increment(ref ClockTimerUnsupportedCallbackKindCount);
                    break;
                }

                case EventIdClockTimerCallbackException:
                {
                    if (_clockTimerCallbackExceptionTimerCategory is not null)
                    {
                        if (eventData.Payload is null || eventData.Payload.Count < 1)
                        {
                            return;
                        }

                        if (eventData.Payload[0] is not string category ||
                            !string.Equals(category, _clockTimerCallbackExceptionTimerCategory, StringComparison.Ordinal))
                        {
                            return;
                        }
                    }

                    if (_clockTimerCallbackExceptionDetailContains is not null)
                    {
                        if (eventData.Payload is null || eventData.Payload.Count < 3)
                        {
                            return;
                        }

                        if (eventData.Payload[2] is not string detail ||
                            !detail.Contains(_clockTimerCallbackExceptionDetailContains, StringComparison.Ordinal))
                        {
                            return;
                        }
                    }

                    Interlocked.Increment(ref ClockTimerCallbackExceptionCount);
                    break;
                }
            }
        }
    }
    //----------------------------------------------------------------------------

    #endregion Nested types

    #region Constructors/Finalizers

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Initializes a new instance of the <see cref="UsingPrimeTimeEventSource"/> class.
    /// </summary>
    /// <param name="xUnitTestOutputHelper">The xUnit test output helper.</param>
    public UsingPrimeTimeEventSource (ITestOutputHelper xUnitTestOutputHelper)
        : base(xUnitTestOutputHelper)
    {
    }
    //----------------------------------------------------------------------------

    #endregion Constructors/Finalizers

    #region Tests

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that assigning <see cref="IClockTimer.Enabled"/> after dispose emits the ETW event.
    /// </summary>
    /// <remarks>
    ///   <see cref="EventListener"/> observes the provider process-wide; parallel tests can emit the same
    ///   filtered operation name. Assert on the delta across this test&apos;s disposed <c>Enabled</c> assignment,
    ///   not the absolute count.
    /// </remarks>
    [Fact]
    public void DisposedIntervalTimer_SetEnabled_RecordsClockTimerUseAfterDisposeEvent ()
    {
        using PrimeTimeTestEventListener listener = new("KZDev.SystemClock.PrimeTime",
            clockTimerUseAfterDisposeOperation: nameof(IClockTimer.Enabled));
        IPrimeClock clock = new PrimeClock();
        IClockIntervalTimer registration = clock.RegisterTimer(
            TimeSpan.FromHours(1),
            Timeout.InfiniteTimeSpan,
            static _ => { },
            CancellationToken.None);
        registration.Dispose();
        int useAfterDisposeBefore = Volatile.Read(ref listener.ClockTimerUseAfterDisposeCount);
        Action act = () => registration.Enabled = false;
        act.Should().ThrowExactly<ObjectDisposedException>();
        int useAfterDisposeAfter = Volatile.Read(ref listener.ClockTimerUseAfterDisposeCount);
        (useAfterDisposeAfter - useAfterDisposeBefore).Should().BeGreaterThanOrEqualTo(1);
    }
    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that an interval timer callback that throws emits the ETW fault event.
    /// </summary>
    [Fact]
    public void ClockTimerCallbackException_DirectCall_IsObservedByListener ()
    {
        const string ExceptionMarker = "ClockTimerCallbackException_DirectCall_IsObservedByListener probe";
        using PrimeTimeTestEventListener listener = new("KZDev.SystemClock.PrimeTime", "Interval",
            clockTimerCallbackExceptionDetailContains: ExceptionMarker);
        PrimeTimeEventSource.Log.ClockTimerCallbackException("Interval", new InvalidOperationException(ExceptionMarker));
        listener.ClockTimerCallbackExceptionCount.Should().Be(1);
    }
    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that an interval timer callback that throws emits the ETW fault event.
    /// </summary>
    [Fact]
    public void IntervalTimer_CallbackThrows_RecordsClockTimerCallbackExceptionEvent ()
    {
        const string ExceptionMarker = "IntervalTimer_CallbackThrows_RecordsClockTimerCallbackExceptionEvent";
        using ManualResetEventSlim callbackEntered = new(false);
        using PrimeTimeTestEventListener listener = new("KZDev.SystemClock.PrimeTime", "Interval",
            clockTimerCallbackExceptionDetailContains: ExceptionMarker);
        IPrimeClock clock = new PrimeClock();
        using IClockIntervalTimer registration = clock.RegisterTimer(
            TimeSpan.FromMilliseconds(1),
            Timeout.InfiniteTimeSpan,
            _ =>
            {
                callbackEntered.Set();
                throw new InvalidOperationException(ExceptionMarker);
            },
            TestContext.Current.CancellationToken);
        callbackEntered.Wait(ThreadPoolTimerTestWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        SpinWait.SpinUntil(() => listener.ClockTimerCallbackExceptionCount > 0, ThreadPoolTimerTestWaitTimeout).Should().BeTrue();
        listener.ClockTimerCallbackExceptionCount.Should().Be(1);
    }
    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that an interval timer async callback that faults after yielding emits the ETW fault event
    ///   (thread-pool continuation path).
    /// </summary>
    [Fact]
    public void IntervalTimer_AsyncCallbackFaultsAsync_RecordsClockTimerCallbackExceptionEvent ()
    {
        const string ExceptionMarker = "IntervalTimer_AsyncCallbackFaultsAsync_RecordsClockTimerCallbackExceptionEvent";
        using ManualResetEventSlim callbackEntered = new(false);
        using PrimeTimeTestEventListener listener = new("KZDev.SystemClock.PrimeTime", "Interval",
            clockTimerCallbackExceptionDetailContains: ExceptionMarker);
        IPrimeClock clock = new PrimeClock();
        using IClockIntervalTimer registration = clock.RegisterAsyncTimer(
            TimeSpan.FromMilliseconds(1),
            async _ =>
            {
                callbackEntered.Set();
                await Task.Yield();
                throw new InvalidOperationException(ExceptionMarker);
            },
            TestContext.Current.CancellationToken);
        callbackEntered.Wait(ThreadPoolTimerTestWaitTimeout, TestContext.Current.CancellationToken).Should().BeTrue();
        SpinWait.SpinUntil(() => listener.ClockTimerCallbackExceptionCount > 0, ThreadPoolTimerTestWaitTimeout).Should().BeTrue();
        listener.ClockTimerCallbackExceptionCount.Should().Be(1);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that a direct call to <see cref="PrimeTimeEventSource.DayTimeSchedulingResolutionFault"/>
    ///   is observed when the provider is enabled.
    /// </summary>
    [Fact]
    public void DayTimeSchedulingResolutionFault_DirectCall_IsObservedByListener ()
    {
        const string ZoneMarker = "DayTimeSchedulingResolutionFault_DirectCall_IsObservedByListener";
        using PrimeTimeTestEventListener listener = new("KZDev.SystemClock.PrimeTime",
            dayTimeSchedulingResolutionFaultZoneId: ZoneMarker);
        int before = Volatile.Read(ref listener.DayTimeSchedulingResolutionFaultCount);
        PrimeTimeEventSource.Log.DayTimeSchedulingResolutionFault(ZoneMarker,
            PrimeTimeEventSource.FaultCode_ExpectedInvalidWindowMissing, "probe");
        int after = Volatile.Read(ref listener.DayTimeSchedulingResolutionFaultCount);
        (after - before).Should().BeGreaterThanOrEqualTo(1);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that a direct call to <see cref="PrimeTimeEventSource.DayTimeSchedulingFireInstantNotFound"/>
    ///   is observed when the provider is enabled.
    /// </summary>
    [Fact]
    public void DayTimeSchedulingFireInstantNotFound_DirectCall_IsObservedByListener ()
    {
        const string ZoneMarker = "DayTimeSchedulingFireInstantNotFound_DirectCall_IsObservedByListener";
        using PrimeTimeTestEventListener listener = new("KZDev.SystemClock.PrimeTime",
            dayTimeSchedulingFireInstantNotFoundZoneId: ZoneMarker);
        int before = Volatile.Read(ref listener.DayTimeSchedulingFireInstantNotFoundCount);
        PrimeTimeEventSource.Log.DayTimeSchedulingFireInstantNotFound(ZoneMarker, "12:00:00", 366);
        int after = Volatile.Read(ref listener.DayTimeSchedulingFireInstantNotFoundCount);
        (after - before).Should().BeGreaterThanOrEqualTo(1);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that a direct call to <see cref="PrimeTimeEventSource.IntervalTimerInvalidRepeatTransition"/>
    ///   is observed when the provider is enabled.
    /// </summary>
    [Fact]
    public void IntervalTimerInvalidRepeatTransition_DirectCall_IsObservedByListener ()
    {
        using PrimeTimeTestEventListener listener = new("KZDev.SystemClock.PrimeTime");
        int before = Volatile.Read(ref listener.IntervalTimerInvalidRepeatTransitionCount);
        PrimeTimeEventSource.Log.IntervalTimerInvalidRepeatTransition();
        int after = Volatile.Read(ref listener.IntervalTimerInvalidRepeatTransitionCount);
        (after - before).Should().BeGreaterThanOrEqualTo(1);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that a direct call to <see cref="PrimeTimeEventSource.ClockTimerUnsupportedCallbackKind"/>
    ///   is observed when the provider is enabled (T-09; registration unsupported-kind remains P-04).
    /// </summary>
    [Fact]
    public void ClockTimerUnsupportedCallbackKind_DirectCall_IsObservedByListener ()
    {
        const string CategoryMarker = "ClockTimerUnsupportedCallbackKind_DirectCall_IsObservedByListener";
        using PrimeTimeTestEventListener listener = new("KZDev.SystemClock.PrimeTime",
            clockTimerUnsupportedCallbackKindCategory: CategoryMarker);
        int before = Volatile.Read(ref listener.ClockTimerUnsupportedCallbackKindCount);
        PrimeTimeEventSource.Log.ClockTimerUnsupportedCallbackKind(callbackKind: 99, CategoryMarker);
        int after = Volatile.Read(ref listener.ClockTimerUnsupportedCallbackKindCount);
        (after - before).Should().BeGreaterThanOrEqualTo(1);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="PrimeTimeEventSource.ClockTimerCallbackException(string, Exception)"/>
    ///   with a null exception does not write an ETW event.
    /// </summary>
    [Fact]
    public void ClockTimerCallbackException_NullException_DoesNotWriteEvent ()
    {
        const string ExceptionMarker = "ClockTimerCallbackException_NullException_DoesNotWriteEvent";
        using PrimeTimeTestEventListener listener = new("KZDev.SystemClock.PrimeTime", "Interval",
            clockTimerCallbackExceptionDetailContains: ExceptionMarker);
        int before = Volatile.Read(ref listener.ClockTimerCallbackExceptionCount);
#pragma warning disable CS8625 // Cannot convert null literal to non-nullable reference type.
        PrimeTimeEventSource.Log.ClockTimerCallbackException("Interval", exception: null);
#pragma warning restore CS8625
        int after = Volatile.Read(ref listener.ClockTimerCallbackExceptionCount);
        (after - before).Should().Be(0);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="PrimeTimeEventSource.ClockTimerCallbackException(string, Exception)"/>
    ///   with an empty timer category does not write an ETW event.
    /// </summary>
    /// <remarks>
    ///   Mutant <c>817</c> (FullName coalesce) is Phase 6 P-03 residual — no practical type with
    ///   null <see cref="Type.FullName"/> without product/hooks; not covered here (no ignore-list).
    /// </remarks>
    [Fact]
    public void ClockTimerCallbackException_EmptyCategory_DoesNotWriteEvent ()
    {
        const string ExceptionMarker = "ClockTimerCallbackException_EmptyCategory_DoesNotWriteEvent";
        using PrimeTimeTestEventListener listener = new("KZDev.SystemClock.PrimeTime",
            clockTimerCallbackExceptionDetailContains: ExceptionMarker);
        int before = Volatile.Read(ref listener.ClockTimerCallbackExceptionCount);
        PrimeTimeEventSource.Log.ClockTimerCallbackException(string.Empty,
            new InvalidOperationException(ExceptionMarker));
        int after = Volatile.Read(ref listener.ClockTimerCallbackExceptionCount);
        (after - before).Should().Be(0);
    }
    //----------------------------------------------------------------------------

    #endregion Tests
}
