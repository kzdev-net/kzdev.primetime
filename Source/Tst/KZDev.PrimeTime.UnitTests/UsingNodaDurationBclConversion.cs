// Copyright (c) Kevin Zehrer
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Diagnostics.CodeAnalysis;

using AwesomeAssertions;

using NodaTime;

namespace KZDev.PrimeTime.UnitTests;

//################################################################################
/// <summary>
///   Validates Noda <see cref="Duration"/> to BCL conversion helpers used for superset alignment with
///   <see cref="TimeSpan"/>-based <see cref="IPrimeClock"/> timer and delay semantics.
/// </summary>
[ExcludeFromCodeCoverage]
public sealed class UsingNodaDurationBclConversion
{
    //----------------------------------------------------------------------------
    /// <summary>
    ///   Duration strictly larger than <see cref="TimeSpan.MaxValue"/> in the Noda ordering used by
    ///   <see cref="NodaDurationBclConversion"/>.
    /// </summary>
    private static readonly Duration DurationStrictlyBeyondTimeSpanMaxValue =
        Duration.FromTimeSpan(TimeSpan.MaxValue) + Duration.FromMilliseconds(1);
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="NodaDurationBclConversion.ToTimeSpanForDelay"/> maps zero and negative
    ///   <see cref="Duration"/> values to <see cref="TimeSpan.Zero"/> for BCL delay semantics.
    /// </summary>
    /// <remarks>
    ///   Mutants <c>214</c> (<c>&lt;=</c>→<c>&lt;</c> on Zero) remain Phase 6 <b>P-05</b>: for
    ///   <see cref="Duration.Zero"/> both branches return <see cref="TimeSpan.Zero"/> via
    ///   <see cref="Duration.ToTimeSpan"/> identity — do not soft-assert equivalence away; keep the
    ///   negative edge below as the distinguishable kill.
    /// </remarks>
    [Fact]
    public void ToTimeSpanForDelay_WhenNonPositive_ReturnsZero ()
    {
        NodaDurationBclConversion.ToTimeSpanForDelay(Duration.Zero).Should().Be(TimeSpan.Zero);
        NodaDurationBclConversion.ToTimeSpanForDelay(Duration.FromMilliseconds(-1)).Should().Be(TimeSpan.Zero);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="NodaDurationBclConversion.ToTimeSpanForDelay"/> clamps durations above
    ///   <see cref="TimeSpan.MaxValue"/> to <see cref="TimeSpan.MaxValue"/>.
    /// </summary>
    [Fact]
    public void ToTimeSpanForDelay_WhenExceedsTimeSpanMaxValue_ReturnsTimeSpanMaxValue ()
    {
        NodaDurationBclConversion.ToTimeSpanForDelay(DurationStrictlyBeyondTimeSpanMaxValue).Should().Be(TimeSpan.MaxValue);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="NodaDurationBclConversion.ToTimeSpanForCancellationToken"/> caps huge
    ///   durations at <see cref="int.MaxValue"/> milliseconds as a <see cref="TimeSpan"/>.
    /// </summary>
    [Fact]
    public void ToTimeSpanForCancellationToken_WhenExceedsIntMillisCap_ReturnsIntMaxValueAsTimeSpan ()
    {
        Duration huge = Duration.FromDays(300_000);
        TimeSpan ts = NodaDurationBclConversion.ToTimeSpanForCancellationToken(huge);
        ts.Should().Be(TimeSpan.FromMilliseconds(int.MaxValue));
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="NodaDurationBclConversion.ToTimeSpanForCancellationToken"/> maps zero and negative
    ///   values to <see cref="TimeSpan.Zero"/>.
    /// </summary>
    /// <remarks>
    ///   Mutant <c>223</c> (<c>&lt;=</c>→<c>&lt;</c> on Zero) remains Phase 6 <b>P-05</b> equivalence
    ///   candidate with <c>214</c>; negative input below is the distinguishable assert.
    /// </remarks>
    [Fact]
    public void ToTimeSpanForCancellationToken_WhenNonPositive_ReturnsZero ()
    {
        NodaDurationBclConversion.ToTimeSpanForCancellationToken(Duration.Zero).Should().Be(TimeSpan.Zero);
        NodaDurationBclConversion.ToTimeSpanForCancellationToken(Duration.FromMilliseconds(-1)).Should().Be(TimeSpan.Zero);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="NodaDurationBclConversion.ToTimeSpanForTimerInterval"/> clamps positive
    ///   durations above <see cref="TimeSpan.MaxValue"/> to <see cref="TimeSpan.MaxValue"/>.
    /// </summary>
    [Fact]
    public void ToTimeSpanForTimerInterval_WhenPositiveAndBeyondTimeSpanMaxValue_ReturnsTimeSpanMaxValue ()
    {
        NodaDurationBclConversion.ToTimeSpanForTimerInterval(DurationStrictlyBeyondTimeSpanMaxValue).Should().Be(
            TimeSpan.MaxValue);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="NodaDurationBclConversion.ToTimeSpanForTimerInterval"/> clamps
    ///   <see cref="Duration.MaxValue"/> to <see cref="TimeSpan.MaxValue"/>.
    /// </summary>
    [Fact]
    public void ToTimeSpanForTimerInterval_WhenDurationMaxValue_ReturnsTimeSpanMaxValue ()
    {
        NodaDurationBclConversion.ToTimeSpanForTimerInterval(Duration.MaxValue).Should().Be(TimeSpan.MaxValue);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that <see cref="NodaDurationBclConversion.ToTimeSpanForTimerInterval"/> preserves
    ///   <see cref="Timeout.InfiniteTimeSpan"/> for one-shot timer due-time registration.
    /// </summary>
    [Fact]
    public void ToTimeSpanForTimerInterval_WhenInfiniteDueTime_PreservesInfiniteTimeSpan ()
    {
        Duration infiniteDueTime = Duration.FromTimeSpan(Timeout.InfiniteTimeSpan);
        NodaDurationBclConversion.ToTimeSpanForTimerInterval(infiniteDueTime).Should().Be(Timeout.InfiniteTimeSpan);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Documents intentional difference from <see cref="NodaDurationBclConversion.ToTimeSpanForDelay"/>: timer paths
    ///   pass zero and negative <see cref="Duration"/> through <see cref="Duration.ToTimeSpan"/> instead of coercing
    ///   to <see cref="TimeSpan.Zero"/> so they match BCL <see cref="TimeSpan"/> timer registration semantics.
    ///   Zero/negative must <b>not</b> take the <see cref="TimeSpan.MaxValue"/> clamp path (mutants 234/236 pressure).
    /// </summary>
    [Fact]
    public void ToTimeSpanForTimerInterval_WhenZeroOrNegative_MatchesDurationToTimeSpan_NotDelayCoercion ()
    {
        Duration zero = Duration.Zero;
        NodaDurationBclConversion.ToTimeSpanForTimerInterval(zero).Should().Be(zero.ToTimeSpan());
        NodaDurationBclConversion.ToTimeSpanForTimerInterval(zero).Should().Be(TimeSpan.Zero);
        NodaDurationBclConversion.ToTimeSpanForTimerInterval(zero).Should().NotBe(TimeSpan.MaxValue,
            "zero must not take the MaxValue clamp branch");

        Duration negative = Duration.FromMilliseconds(-10);
        NodaDurationBclConversion.ToTimeSpanForTimerInterval(negative).Should().Be(negative.ToTimeSpan());
        NodaDurationBclConversion.ToTimeSpanForTimerInterval(negative).Should().NotBe(TimeSpan.MaxValue,
            "negative must not take the MaxValue clamp branch");
        NodaDurationBclConversion.ToTimeSpanForDelay(negative).Should().Be(TimeSpan.Zero,
            "non-positive durations coerce to zero for delay APIs only");
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies the upper inclusive bound for delay clamping maps <see cref="TimeSpan.MaxValue"/> durations to
    ///   <see cref="TimeSpan.MaxValue"/>.
    /// </summary>
    /// <remarks>
    ///   Mutant <c>220</c> (<c>&gt;=</c>→<c>&gt;</c> at Max) may be observationally equivalent because
    ///   <see cref="Duration.ToTimeSpan"/> of an exact Max duration also yields <see cref="TimeSpan.MaxValue"/>;
    ///   if it still Survives after this assert, record for Phase 6 — do not soft-assert.
    /// </remarks>
    [Fact]
    public void ToTimeSpanForDelay_WhenExactlyTimeSpanMaxDuration_ReturnsTimeSpanMaxValue ()
    {
        Duration atCap = Duration.FromTimeSpan(TimeSpan.MaxValue);
        NodaDurationBclConversion.ToTimeSpanForDelay(atCap).Should().Be(TimeSpan.MaxValue);
        NodaDurationBclConversion.ToTimeSpanForDelay(atCap + Duration.FromTicks(1)).Should().Be(TimeSpan.MaxValue);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies durations just below the delay cap use <see cref="Duration.ToTimeSpan"/> without clamping.
    /// </summary>
    [Fact]
    public void ToTimeSpanForDelay_WhenOneTickBelowTimeSpanMax_ReturnsEquivalentTimeSpan ()
    {
        Duration belowCap = Duration.FromTimeSpan(TimeSpan.MaxValue) - Duration.FromTicks(1);
        NodaDurationBclConversion.ToTimeSpanForDelay(belowCap).Should().Be(belowCap.ToTimeSpan());
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies the inclusive millisecond cap for cancellation timers maps exactly to
    ///   <see cref="int.MaxValue"/> milliseconds.
    /// </summary>
    /// <remarks>
    ///   Mutant <c>229</c> (<c>&gt;=</c>→<c>&gt;</c> at Max) may be observationally equivalent at exact
    ///   cap via <see cref="Duration.ToTimeSpan"/>; residual → Phase 6 if still Survived.
    /// </remarks>
    [Fact]
    public void ToTimeSpanForCancellationToken_WhenExactlyIntMaxMillis_ReturnsIntMaxValueAsTimeSpan ()
    {
        Duration atCap = Duration.FromMilliseconds(int.MaxValue);
        TimeSpan expected = TimeSpan.FromMilliseconds(int.MaxValue);
        NodaDurationBclConversion.ToTimeSpanForCancellationToken(atCap).Should().Be(expected);
        NodaDurationBclConversion.ToTimeSpanForCancellationToken(atCap + Duration.FromTicks(1)).Should().Be(expected);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies timer-interval conversion treats <see cref="TimeSpan.MaxValue"/> durations like other
    ///   non-representable positive spans.
    /// </summary>
    /// <remarks>
    ///   Mutant <c>236</c> (<c>&gt;=</c>→<c>&gt;</c> at Max) may be observationally equivalent at exact
    ///   cap; residual → Phase 6 if still Survived. Combined with Zero/negative ≠ MaxValue above for 234.
    /// </remarks>
    [Fact]
    public void ToTimeSpanForTimerInterval_WhenExactlyTimeSpanMaxDuration_ReturnsTimeSpanMaxValue ()
    {
        Duration atCap = Duration.FromTimeSpan(TimeSpan.MaxValue);
        NodaDurationBclConversion.ToTimeSpanForTimerInterval(atCap).Should().Be(TimeSpan.MaxValue);
        NodaDurationBclConversion.ToTimeSpanForTimerInterval(atCap + Duration.FromTicks(1)).Should().Be(TimeSpan.MaxValue);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that a duration immediately below the cancellation timer limit is not rounded up to the cap.
    /// </summary>
    [Fact]
    public void ToTimeSpanForCancellationToken_WhenOneTickBelowCap_ReturnsEquivalentTimeSpan ()
    {
        TimeSpan expected = TimeSpan.FromMilliseconds(int.MaxValue) - TimeSpan.FromTicks(1);

        NodaDurationBclConversion.ToTimeSpanForCancellationToken(Duration.FromTimeSpan(expected)).Should().Be(expected);
    }
    //----------------------------------------------------------------------------

    /// <summary>
    ///   Verifies that a timer interval immediately below the maximum is preserved.
    /// </summary>
    [Fact]
    public void ToTimeSpanForTimerInterval_WhenOneTickBelowTimeSpanMax_ReturnsEquivalentTimeSpan ()
    {
        TimeSpan expected = TimeSpan.MaxValue - TimeSpan.FromTicks(1);

        NodaDurationBclConversion.ToTimeSpanForTimerInterval(Duration.FromTimeSpan(expected)).Should().Be(expected);
    }
    //----------------------------------------------------------------------------
}
//################################################################################
