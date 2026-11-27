// Copyright (c) Kevin Zehrer
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Diagnostics.CodeAnalysis;

using AwesomeAssertions;

using KZDev.PrimeTime.Tests;

namespace KZDev.PrimeTime.UnitTests;

//################################################################################
/// <summary>
///   Isolate unit tests for <see cref="ClockTimerCallbackContext"/> equality operators
///   (T-08 mutation-kill survivors: Equals <c>&amp;&amp;</c>→<c>||</c> and <c>!=</c> LogicalNot).
///   Justified Isolate: no prior equality coverage under PrimeTime.UnitTests; two targeted mutants.
/// </summary>
[ExcludeFromCodeCoverage]
public sealed class UsingClockTimerCallbackContext : UnitTestBase
{
    #region Constructors/Finalizers

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Initializes a new instance of the <see cref="UsingClockTimerCallbackContext"/> class.
    /// </summary>
    /// <param name="xUnitTestOutputHelper">
    ///   The xUnit test output helper that can be used to output test messages.
    /// </param>
    public UsingClockTimerCallbackContext (ITestOutputHelper xUnitTestOutputHelper)
        : base(xUnitTestOutputHelper)
    {
    }
    //----------------------------------------------------------------------------

    #endregion Constructors/Finalizers

    #region Tests

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that two contexts with the same registration reference and callback state
    ///   compare equal via <see cref="ClockTimerCallbackContext.Equals(ClockTimerCallbackContext)"/>,
    ///   <c>==</c>, and not via <c>!=</c>.
    /// </summary>
    [Fact]
    public void SameRegistrationAndState_EqualsAndOperators_ReportEqual ()
    {
        IPrimeClock clock = new PrimeClock();
        object state = new();
        using IClockIntervalTimer registration = clock.RegisterTimer(
            TimeSpan.FromHours(1),
            Timeout.InfiniteTimeSpan,
            static _ => { },
            CancellationToken.None);
        ClockTimerCallbackContext left = new(registration, state);
        ClockTimerCallbackContext right = new(registration, state);
        left.Equals(right).Should().BeTrue();
        (left == right).Should().BeTrue();
        (left != right).Should().BeFalse();
        left.Equals((object)right).Should().BeTrue();
    }
    //----------------------------------------------------------------------------

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that the same registration with different callback state is not equal
    ///   (kills <c>&amp;&amp;</c>→<c>||</c> when only Registration matches).
    /// </summary>
    [Fact]
    public void SameRegistrationDifferentState_EqualsAndOperators_ReportNotEqual ()
    {
        IPrimeClock clock = new PrimeClock();
        object stateA = new();
        object stateB = new();
        using IClockIntervalTimer registration = clock.RegisterTimer(
            TimeSpan.FromHours(1),
            Timeout.InfiniteTimeSpan,
            static _ => { },
            CancellationToken.None);
        ClockTimerCallbackContext left = new(registration, stateA);
        ClockTimerCallbackContext right = new(registration, stateB);
        left.Equals(right).Should().BeFalse();
        (left == right).Should().BeFalse();
        (left != right).Should().BeTrue();
    }
    //----------------------------------------------------------------------------

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that different registrations with the same callback state are not equal
    ///   (kills the other arm of <c>&amp;&amp;</c>→<c>||</c>).
    /// </summary>
    [Fact]
    public void DifferentRegistrationSameState_EqualsAndOperators_ReportNotEqual ()
    {
        IPrimeClock clock = new PrimeClock();
        object state = new();
        using IClockIntervalTimer registrationA = clock.RegisterTimer(
            TimeSpan.FromHours(1),
            Timeout.InfiniteTimeSpan,
            static _ => { },
            CancellationToken.None);
        using IClockIntervalTimer registrationB = clock.RegisterTimer(
            TimeSpan.FromHours(2),
            Timeout.InfiniteTimeSpan,
            static _ => { },
            CancellationToken.None);
        ClockTimerCallbackContext left = new(registrationA, state);
        ClockTimerCallbackContext right = new(registrationB, state);
        left.Equals(right).Should().BeFalse();
        (left == right).Should().BeFalse();
        (left != right).Should().BeTrue();
    }
    //----------------------------------------------------------------------------

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that <see cref="object.Equals(object?)"/> returns false for null and non-context values.
    /// </summary>
    [Fact]
    public void ObjectEquals_NullOrNonContext_ReturnsFalse ()
    {
        IPrimeClock clock = new PrimeClock();
        using IClockIntervalTimer registration = clock.RegisterTimer(
            TimeSpan.FromHours(1),
            Timeout.InfiniteTimeSpan,
            static _ => { },
            CancellationToken.None);
        ClockTimerCallbackContext context = new(registration, callbackState: null);
        context.Equals(null).Should().BeFalse();
        context.Equals("not-a-context").Should().BeFalse();
    }
    //----------------------------------------------------------------------------

    #endregion Tests
}
//################################################################################
