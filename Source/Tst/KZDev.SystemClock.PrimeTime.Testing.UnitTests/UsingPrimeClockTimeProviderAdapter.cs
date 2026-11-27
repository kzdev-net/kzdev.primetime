// Copyright (c) Kevin Zehrer
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

// Unit tests for TimeProvider adapter.
// Verifies that ToTimeProvider() returns a TimeProvider driven by the PrimeTime clock,
// and that GetUtcNow and CreateTimer are controllable via the test clock.

using System.Diagnostics.CodeAnalysis;

using AwesomeAssertions;

using KZDev.PrimeTime.Tests;

namespace KZDev.SystemClock.PrimeTime.Testing.UnitTests;

//################################################################################
/// <summary>
///   Unit tests for <see cref="PrimeClockTimeProviderAdapter"/> and
///   <see cref="PrimeClockTimeProviderExtensions.ToTimeProvider(IPrimeClock)"/>.
/// </summary>
[ExcludeFromCodeCoverage]
public class UsingPrimeClockTimeProviderAdapter : UnitTestBase
{
    #region Constructors/Finalizers

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Initializes a new instance of the <see cref="UsingPrimeClockTimeProviderAdapter"/> class.
    /// </summary>
    /// <param name="xUnitTestOutputHelper">
    ///   The xUnit test output helper that can be used to output test messages.
    /// </param>
    public UsingPrimeClockTimeProviderAdapter (ITestOutputHelper xUnitTestOutputHelper)
        : base(xUnitTestOutputHelper)
    {
    }
    //----------------------------------------------------------------------------

    #endregion Constructors/Finalizers

    #region ToTimeProvider extension

    /// <summary>
    ///   Verifies that <see cref="PrimeClockTimeProviderExtensions.ToTimeProvider(IPrimeClock)"/>
    ///   returns a non-null TimeProvider when given a test clock.
    /// </summary>
    [Fact]
    public void ToTimeProvider_WithPrimeTestClock_ReturnsNonNullTimeProvider ()
    {
        IPrimeTestClock clock = new PrimeTestClock(new DateTimeOffset(2020, 6, 15, 12, 0, 0, TimeSpan.Zero));
        TimeProvider provider = clock.ToTimeProvider();
        provider.Should().NotBeNull();
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="PrimeClockTimeProviderExtensions.ToTimeProvider(IPrimeClock)"/>
    ///   throws <see cref="ArgumentNullException"/> when the clock is null.
    /// </summary>
    [Fact]
    public void ToTimeProvider_WithNullClock_ThrowsArgumentNullException ()
    {
        IPrimeClock? clock = null;
        Action act = () => clock!.ToTimeProvider();
        act.Should().Throw<ArgumentNullException>().WithParameterName("clock");
    }
    //----------------------------------------------------------------------------

    #endregion ToTimeProvider extension

    #region GetUtcNow driven by test clock

    /// <summary>
    ///   Verifies that the TimeProvider returned from the test clock reports GetUtcNow
    ///   equal to the clock's UtcNowDateTimeOffset after SetTime.
    /// </summary>
    [Fact]
    public void GetUtcNow_AfterSetTime_ReturnsSetTime ()
    {
        DateTimeOffset setTime = new(2025, 1, 10, 14, 30, 0, TimeSpan.Zero);
        IPrimeTestClock clock = new PrimeTestClock();
        clock.SetTime(setTime);
        TimeProvider provider = clock.ToTimeProvider();
        provider.GetUtcNow().Should().Be(setTime);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that the TimeProvider's GetUtcNow advances when the test clock is advanced.
    /// </summary>
    [Fact]
    public void GetUtcNow_AfterAdvance_ReturnsAdvancedTime ()
    {
        DateTimeOffset initial = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        IPrimeTestClock clock = new PrimeTestClock(initial);
        TimeProvider provider = clock.ToTimeProvider();
        provider.GetUtcNow().Should().Be(initial);
        clock.Advance(TimeSpan.FromHours(2));
        provider.GetUtcNow().Should().Be(initial + TimeSpan.FromHours(2));
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that the TimeProvider's GetUtcNow advances when RunFor is called.
    /// </summary>
    [Fact]
    public void GetUtcNow_AfterRunFor_ReturnsAdvancedTime ()
    {
        DateTimeOffset initial = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        TimeSpan runDuration = TimeSpan.FromMinutes(30);
        IPrimeTestClock clock = new PrimeTestClock(initial);
        TimeProvider provider = clock.ToTimeProvider();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        clock.RunFor(runDuration, RunForTestFastPerSecondRate).Should().BeTrue();
        WaitUntilClockStopped(() => clock.IsRunning, RunForTestWaitTimeout, cancellationToken);
        provider.GetUtcNow().Should().Be(initial + runDuration);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that the adapter reports local time consistently with its exposed
    ///   <see cref="TimeProvider.LocalTimeZone"/>.
    /// </summary>
    [Fact]
    public void GetLocalNow_UsesProviderLocalTimeZone ()
    {
        DateTimeOffset initial = new(2025, 1, 1, 12, 0, 0, TimeSpan.Zero);
        IPrimeTestClock clock = new PrimeTestClock(initial);
        TimeProvider provider = clock.ToTimeProvider();

        provider.GetLocalNow().Should().Be(TimeZoneInfo.ConvertTime(provider.GetUtcNow(), provider.LocalTimeZone));
        provider.LocalTimeZone.Should().Be(clock.LocalScheduleTimeZone);
    }
    //----------------------------------------------------------------------------

    #endregion GetUtcNow driven by test clock

    #region CreateTimer driven by test clock

    [Fact]
    public void CreateTimer_PassesStateToCallbackAtDueTime ()
    {
        IPrimeTestClock clock = new PrimeTestClock(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        TimeProvider provider = clock.ToTimeProvider();
        object state = new();
        object? received = null;
        using ITimer timer = provider.CreateTimer(value => received = value, state,
            TimeSpan.FromMinutes(5), Timeout.InfiniteTimeSpan);

        clock.Advance(TimeSpan.FromMinutes(4));
        received.Should().BeNull();
        clock.Advance(TimeSpan.FromMinutes(1));
        received.Should().BeSameAs(state);
    }

    /// <summary>
    ///   Verifies that <see cref="TimeProvider.CreateTimer(TimerCallback, object?, TimeSpan, TimeSpan)"/>
    ///   throws <see cref="ArgumentNullException"/> when the callback is null.
    /// </summary>
    [Fact]
    public void CreateTimer_WithNullCallback_ThrowsArgumentNullException ()
    {
        IPrimeTestClock clock = new PrimeTestClock();
        TimeProvider provider = clock.ToTimeProvider();

        Action act = () => provider.CreateTimer(null!, null, TimeSpan.Zero, Timeout.InfiniteTimeSpan);

        act.Should().Throw<ArgumentNullException>().WithParameterName("callback");
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that a timer created via the adapter fires when the test clock is advanced
    ///   past the due time.
    /// </summary>
    [Fact]
    public void CreateTimer_WithDueTime_AfterAdvance_FiresCallback ()
    {
        DateTimeOffset initial = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        IPrimeTestClock clock = new PrimeTestClock(initial);
        TimeProvider provider = clock.ToTimeProvider();
        int fired = 0;
        using ITimer timer = provider.CreateTimer(_ => { fired++; }, null, TimeSpan.FromMinutes(10), Timeout.InfiniteTimeSpan);
        fired.Should().Be(0);
        clock.Advance(TimeSpan.FromMinutes(5));
        fired.Should().Be(0);
        clock.Advance(TimeSpan.FromMinutes(10));
        fired.Should().Be(1);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that a repeating timer created via the adapter fires multiple times when
    ///   the test clock is advanced.
    /// </summary>
    [Fact]
    public void CreateTimer_Repeating_AfterAdvance_FiresMultipleTimes ()
    {
        DateTimeOffset initial = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        IPrimeTestClock clock = new PrimeTestClock(initial);
        TimeProvider provider = clock.ToTimeProvider();
        int fired = 0;
        using ITimer timer = provider.CreateTimer(_ => { fired++; }, null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
        clock.Advance(TimeSpan.FromMinutes(5));
        fired.Should().Be(1);
        clock.Advance(TimeSpan.FromMinutes(5));
        fired.Should().Be(2);
        clock.Advance(TimeSpan.FromMinutes(5));
        fired.Should().Be(3);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Period cases for CreateTimer one-shot vs repeating predicate coverage.
    /// </summary>
    public static TheoryData<string, TimeSpan, int> CreateTimerPeriodMatrixCases =>
        new()
        {
            { "Infinite", Timeout.InfiniteTimeSpan, 1 },
            { "Negative", TimeSpan.FromSeconds(-1), 1 },
            { "Zero", TimeSpan.Zero, 1 },
            { "Positive", TimeSpan.FromMinutes(5), 3 },
        };
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies CreateTimer maps Infinite / negative / zero periods to one-shot fire counts
    ///   and positive period to repeating fire counts under virtual Advance.
    /// </summary>
    /// <param name="caseName">
    ///   Descriptive period case name for test output.
    /// </param>
    /// <param name="period">
    ///   The CreateTimer period argument under test.
    /// </param>
    /// <param name="expectedFires">
    ///   Expected callback count after due Advance plus two further five-minute Advances.
    /// </param>
    [Theory]
    [MemberData(nameof(CreateTimerPeriodMatrixCases))]
    public void CreateTimer_WithPeriodCase_AfterDueAndFurtherAdvances_FiresExpectedCount (
        string caseName, TimeSpan period, int expectedFires)
    {
        _ = caseName;
        DateTimeOffset initial = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        IPrimeTestClock clock = new PrimeTestClock(initial);
        TimeProvider provider = clock.ToTimeProvider();
        int fired = 0;

        using ITimer timer = provider.CreateTimer(_ => fired++, null, TimeSpan.FromMinutes(5), period);

        clock.Advance(TimeSpan.FromMinutes(5));
        clock.Advance(TimeSpan.FromMinutes(5));
        clock.Advance(TimeSpan.FromMinutes(5));

        fired.Should().Be(expectedFires);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that a negative period is treated as one-shot by the adapter.
    /// </summary>
    [Fact]
    public void CreateTimer_WithNegativePeriod_FiresOnlyOnce ()
    {
        DateTimeOffset initial = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        IPrimeTestClock clock = new PrimeTestClock(initial);
        TimeProvider provider = clock.ToTimeProvider();
        int fired = 0;

        using ITimer timer = provider.CreateTimer(_ => fired++, null, TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(-1));

        clock.Advance(TimeSpan.FromMinutes(5));
        clock.Advance(TimeSpan.FromMinutes(10));

        fired.Should().Be(1);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that changing a created timer reschedules the next fire using the adapter.
    /// </summary>
    [Fact]
    public void CreateTimer_Change_ReschedulesNextFire ()
    {
        DateTimeOffset initial = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        IPrimeTestClock clock = new PrimeTestClock(initial);
        TimeProvider provider = clock.ToTimeProvider();
        int fired = 0;

        using ITimer timer = provider.CreateTimer(_ => fired++, null, TimeSpan.FromMinutes(10), Timeout.InfiniteTimeSpan);

        clock.Advance(TimeSpan.FromMinutes(5));
        timer.Change(TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan).Should().BeTrue();
        clock.Advance(TimeSpan.FromMinutes(1));
        fired.Should().Be(0);
        clock.Advance(TimeSpan.FromMinutes(1));
        fired.Should().Be(1);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Period cases for nested ITimer.Change from a repeating CreateTimer base.
    /// </summary>
    public static TheoryData<string, TimeSpan, int> ChangePeriodMatrixCases =>
        new()
        {
            { "Infinite", Timeout.InfiniteTimeSpan, 1 },
            { "Negative", TimeSpan.FromSeconds(-1), 1 },
            { "Zero", TimeSpan.Zero, 1 },
            { "Positive", TimeSpan.FromMinutes(5), 3 },
        };
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies nested ITimer.Change period mapping from a repeating CreateTimer base so
    ///   Infinite / negative / zero remain one-shot after Change and positive keeps repeating.
    /// </summary>
    /// <param name="caseName">
    ///   Descriptive period case name for test output.
    /// </param>
    /// <param name="changePeriod">
    ///   The period passed to <see cref="ITimer.Change(TimeSpan, TimeSpan)"/>.
    /// </param>
    /// <param name="expectedFires">
    ///   Expected callback count after Change due Advance plus two further five-minute Advances.
    /// </param>
    [Theory]
    [MemberData(nameof(ChangePeriodMatrixCases))]
    public void CreateTimer_Change_WithPeriodCase_FromRepeatingBase_FiresExpectedCount (
        string caseName, TimeSpan changePeriod, int expectedFires)
    {
        _ = caseName;
        DateTimeOffset initial = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        IPrimeTestClock clock = new PrimeTestClock(initial);
        TimeProvider provider = clock.ToTimeProvider();
        int fired = 0;

        using ITimer timer = provider.CreateTimer(_ => fired++, null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));

        timer.Change(TimeSpan.FromMinutes(5), changePeriod).Should().BeTrue();

        clock.Advance(TimeSpan.FromMinutes(5));
        clock.Advance(TimeSpan.FromMinutes(5));
        clock.Advance(TimeSpan.FromMinutes(5));

        fired.Should().Be(expectedFires);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that disposing a created timer asynchronously prevents future callbacks.
    /// </summary>
    [Fact]
    public async Task CreateTimer_DisposeAsync_PreventsFutureCallbacks ()
    {
        DateTimeOffset initial = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        IPrimeTestClock clock = new PrimeTestClock(initial);
        TimeProvider provider = clock.ToTimeProvider();
        int fired = 0;

        ITimer timer = provider.CreateTimer(_ => fired++, null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));

        clock.Advance(TimeSpan.FromMinutes(5));
        fired.Should().Be(1);

        await timer.DisposeAsync();
        clock.Advance(TimeSpan.FromMinutes(10));

        fired.Should().Be(1);
    }
    //----------------------------------------------------------------------------

    #endregion CreateTimer driven by test clock
}
//################################################################################


