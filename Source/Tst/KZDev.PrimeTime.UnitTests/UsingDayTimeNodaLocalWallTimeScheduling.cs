// Copyright (c) Kevin Zehrer
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

#if NET

using System.Diagnostics.CodeAnalysis;

using AwesomeAssertions;
using KZDev.PrimeTime.Tests;
using NodaTime;
using NodaTime.Testing;
using NodaTime.TimeZones;

namespace KZDev.PrimeTime.UnitTests;

/// <summary>
///   Unit tests for <see cref="DayTimeNodaLocalWallTimeScheduling"/> and Noda
///   <see cref="ClockDayTimeTimerRegistration"/> local day-time policy alignment with
///   <see cref="DayTimeBclLocalWallTimeScheduling"/> under a shared synthetic zone.
/// </summary>
[ExcludeFromCodeCoverage]
public class UsingDayTimeNodaLocalWallTimeScheduling : UnitTestBase
{
    /// <summary>
    ///   Initializes a new instance of the <see cref="UsingDayTimeNodaLocalWallTimeScheduling"/> class.
    /// </summary>
    /// <param name="xUnitTestOutputHelper">The xUnit test output helper.</param>
    public UsingDayTimeNodaLocalWallTimeScheduling (ITestOutputHelper xUnitTestOutputHelper)
        : base(xUnitTestOutputHelper)
    {
    }

    /// <summary>
    ///   Builds a synthetic US Eastern-style zone: DST from 2:00 on the second Sunday in March through
    ///   2:00 on the first Sunday in November (base offset -5, daylight delta +1).
    /// </summary>
    /// <returns>A custom <see cref="TimeZoneInfo"/> with predictable spring and fall transitions.</returns>
    private static TimeZoneInfo CreateUsEasternStyleZone ()
    {
        TimeSpan standardOffset = TimeSpan.FromHours(-5);
        TimeSpan daylightDelta = TimeSpan.FromHours(1);
        DateTime ruleTimeOfDay = new(1, 1, 1, 2, 0, 0, DateTimeKind.Unspecified);
        TimeZoneInfo.TransitionTime springStart = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(ruleTimeOfDay, 3,
            2, DayOfWeek.Sunday);
        TimeZoneInfo.TransitionTime fallEnd = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(ruleTimeOfDay, 11, 1,
            DayOfWeek.Sunday);
        TimeZoneInfo.AdjustmentRule rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2000, 1, 1),
            DateTime.MaxValue.Date,
            daylightDelta,
            springStart,
            fallEnd);
        return TimeZoneInfo.CreateCustomTimeZone("KZDevPrimeTimeTestEastern", standardOffset, "EST", "EST", "EDT",
            [rule]);
    }

    /// <summary>
    ///   Converts a Noda <see cref="LocalTime"/> to a BCL <see cref="TimeOnly"/> for the shared BCL scheduling oracle.
    /// </summary>
    /// <param name="localTime">The local time of day.</param>
    /// <returns>The equivalent <see cref="TimeOnly"/>.</returns>
    private static TimeOnly LocalTimeToTimeOnly (LocalTime localTime) =>
        new(localTime.Hour, localTime.Minute, localTime.Second, localTime.Millisecond);

    /// <summary>
    ///   Builds the BCL-aligned Eastern spring-gap <see cref="SkippedTimeBehavior.RunBefore"/> fire instant:
    ///   last valid local wall tick before the gap (01:59:59.9999999 at −5) as an <see cref="Instant"/>.
    /// </summary>
    /// <returns>
    ///   Expected tick-aligned Instant <c>2025-03-09T06:59:59.9999999Z</c> for the synthetic Eastern fixture.
    /// </returns>
    private static Instant ExpectedEasternSpringGapRunBeforeInstant ()
    {
        DateTime lastValidLocalWall = new DateTime(2025, 3, 9, 2, 0, 0, DateTimeKind.Unspecified).AddTicks(-1);
        DateTimeOffset expected = new(lastValidLocalWall, TimeSpan.FromHours(-5));
        return Instant.FromDateTimeOffset(expected);
    }

    /// <summary>
    ///   Truncates a Noda <see cref="Instant"/> to BCL tick resolution the same way Noda
    ///   <c>PrimeTestClock</c> virtual day-time scheduling does via <see cref="Instant.ToDateTimeUtc"/>.
    /// </summary>
    /// <param name="instant">The high-resolution instant.</param>
    /// <returns>The Instant reconstructed from the truncated UTC <see cref="DateTime"/>.</returns>
    private static Instant TruncateToBclTick (Instant instant) =>
        Instant.FromDateTimeUtc(instant.ToDateTimeUtc());

    /// <summary>
    ///   Verifies Noda delay computation matches the BCL helper for a spring-gap target with
    ///   <see cref="SkippedTimeBehavior.Skip"/>.
    /// </summary>
    [Fact]
    public void GetDelayUntilNextLocalDayTime_SpringGap_Skip_MatchesBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        Instant now = Instant.FromUtc(2025, 3, 9, 6, 0, 0);
        LocalTime target = new(2, 30, 0);
        TimeSpan bcl = DayTimeBclLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(
            new DateTimeOffset(now.ToDateTimeUtc(), TimeSpan.Zero), tz, LocalTimeToTimeOnly(target),
            SkippedTimeBehavior.Skip, DuplicateTimeBehavior.RunLast);
        Duration noda = DayTimeNodaLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(now, zone, target,
            SkippedTimeBehavior.Skip, DuplicateTimeBehavior.RunLast);
        noda.ToTimeSpan().Should().Be(bcl);
    }

    /// <summary>
    ///   Verifies Noda delay computation matches the BCL helper for a spring-gap target with
    ///   <see cref="SkippedTimeBehavior.RunAfter"/>.
    /// </summary>
    [Fact]
    public void GetDelayUntilNextLocalDayTime_SpringGap_RunAfter_MatchesBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        Instant now = Instant.FromUtc(2025, 3, 9, 6, 0, 0);
        LocalTime target = new(2, 30, 0);
        TimeSpan bcl = DayTimeBclLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(
            new DateTimeOffset(now.ToDateTimeUtc(), TimeSpan.Zero), tz, LocalTimeToTimeOnly(target),
            SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunLast);
        Duration noda = DayTimeNodaLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(now, zone, target,
            SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunLast);
        noda.ToTimeSpan().Should().Be(bcl);
    }

    /// <summary>
    ///   Verifies Noda delay computation matches the BCL helper for a spring-gap target with
    ///   <see cref="SkippedTimeBehavior.RunBefore"/>.
    /// </summary>
    [Fact]
    public void GetDelayUntilNextLocalDayTime_SpringGap_RunBefore_MatchesBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        Instant now = Instant.FromUtc(2025, 3, 9, 6, 0, 0);
        LocalTime target = new(2, 30, 0);
        TimeSpan bcl = DayTimeBclLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(
            new DateTimeOffset(now.ToDateTimeUtc(), TimeSpan.Zero), tz, LocalTimeToTimeOnly(target),
            SkippedTimeBehavior.RunBefore, DuplicateTimeBehavior.RunLast);
        Duration noda = DayTimeNodaLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(now, zone, target,
            SkippedTimeBehavior.RunBefore, DuplicateTimeBehavior.RunLast);
        noda.ToTimeSpan().Should().Be(bcl);
    }

    /// <summary>
    ///   Verifies spring-gap <see cref="SkippedTimeBehavior.Skip"/> Instant resolution parity with the BCL helper
    ///   (both unresolved for the gap calendar day).
    /// </summary>
    /// <remarks>
    ///   Instant/tick equality companion to the existing <c>ToTimeSpan()</c> oracle. Covers the RunBefore
    ///   spring-forward hang / VZ-148 helper contract (Skip cell must stay green).
    /// </remarks>
    [Fact]
    public void TryGetLocalDayTimeFireInstantForDate_SpringGap_Skip_InstantParityWithBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        LocalDate date = new(2025, 3, 9);
        LocalTime target = new(2, 30, 0);
        DateOnly calendarDate = new(date.Year, date.Month, date.Day);
        TimeOnly targetBcl = LocalTimeToTimeOnly(target);

        bool bclResolved = DayTimeBclLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(calendarDate,
            targetBcl, tz, SkippedTimeBehavior.Skip, DuplicateTimeBehavior.RunLast, out DateTimeOffset bclFire);
        bool nodaResolved = DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(date, target, zone,
            SkippedTimeBehavior.Skip, DuplicateTimeBehavior.RunLast, out Instant nodaFire);

        nodaResolved.Should().Be(bclResolved);
        nodaResolved.Should().BeFalse();
        nodaFire.Should().Be(default);
        bclFire.Should().Be(default);
    }

    /// <summary>
    ///   Verifies spring-gap <see cref="SkippedTimeBehavior.RunAfter"/> fire Instant equals the BCL helper Instant
    ///   (not truncated via <see cref="Duration.ToTimeSpan"/>).
    /// </summary>
    /// <remarks>
    ///   Instant/tick equality companion to the existing <c>ToTimeSpan()</c> oracle. Covers the RunBefore
    ///   spring-forward hang / VZ-148 helper contract (RunAfter cell must stay green).
    /// </remarks>
    [Fact]
    public void TryGetLocalDayTimeFireInstantForDate_SpringGap_RunAfter_InstantEqualsBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        LocalDate date = new(2025, 3, 9);
        LocalTime target = new(2, 30, 0);
        DateOnly calendarDate = new(date.Year, date.Month, date.Day);
        TimeOnly targetBcl = LocalTimeToTimeOnly(target);

        DayTimeBclLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(calendarDate, targetBcl, tz,
            SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunLast, out DateTimeOffset bclFire)
            .Should().BeTrue();
        DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(date, target, zone,
            SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunLast, out Instant nodaFire)
            .Should().BeTrue();

        nodaFire.Should().Be(Instant.FromDateTimeOffset(bclFire));
    }

    /// <summary>
    ///   Verifies spring-gap <see cref="SkippedTimeBehavior.RunBefore"/> fire Instant equals the BCL helper Instant
    ///   at tick resolution (Eastern last valid pre-gap tick).
    /// </summary>
    /// <remarks>
    ///   Added for the RunBefore spring-forward hang / VZ-148. Existing <c>ToTimeSpan()</c> oracles hide the
    ///   historical 99 ns Noda <see cref="Duration.Epsilon"/> drift; Instant equality was the Phase 1 red oracle and
    ///   is green after tick-align (<c>Duration.FromTicks(1)</c> / one BCL tick before gap start).
    /// </remarks>
    [Fact]
    public void TryGetLocalDayTimeFireInstantForDate_SpringGap_RunBefore_InstantEqualsBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        LocalDate date = new(2025, 3, 9);
        LocalTime target = new(2, 30, 0);
        DateOnly calendarDate = new(date.Year, date.Month, date.Day);
        TimeOnly targetBcl = LocalTimeToTimeOnly(target);
        Instant expected = ExpectedEasternSpringGapRunBeforeInstant();

        DayTimeBclLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(calendarDate, targetBcl, tz,
            SkippedTimeBehavior.RunBefore, DuplicateTimeBehavior.RunLast, out DateTimeOffset bclFire)
            .Should().BeTrue();
        DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(date, target, zone,
            SkippedTimeBehavior.RunBefore, DuplicateTimeBehavior.RunLast, out Instant nodaFire)
            .Should().BeTrue();

        Instant bclInstant = Instant.FromDateTimeOffset(bclFire);
        bclInstant.Should().Be(expected);
        // Default Instant display can hide sub-second drift; because-clause surfaces Epsilon vs one-tick (VZ-148).
        nodaFire.Should().Be(bclInstant,
            "noda-bcl delta ns={0}", (nodaFire - bclInstant).ToInt64Nanoseconds());
        nodaFire.ToUnixTimeTicks().Should().Be(bclInstant.ToUnixTimeTicks());
    }

    /// <summary>
    ///   Verifies spring-gap GetDelay absolute next-fire Instant for <see cref="SkippedTimeBehavior.Skip"/> matches
    ///   the BCL helper without relying on <see cref="Duration.ToTimeSpan"/> truncation.
    /// </summary>
    /// <remarks>
    ///   Instant equality companion for VZ-148 / RunBefore spring-forward hang helper contract (Skip stays green).
    /// </remarks>
    [Fact]
    public void GetDelayUntilNextLocalDayTime_SpringGap_Skip_NextFireInstantEqualsBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        Instant now = Instant.FromUtc(2025, 3, 9, 6, 0, 0);
        LocalTime target = new(2, 30, 0);
        DateTimeOffset nowDto = new(now.ToDateTimeUtc(), TimeSpan.Zero);

        TimeSpan bclDelay = DayTimeBclLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(nowDto, tz,
            LocalTimeToTimeOnly(target), SkippedTimeBehavior.Skip, DuplicateTimeBehavior.RunLast);
        Duration nodaDelay = DayTimeNodaLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(now, zone, target,
            SkippedTimeBehavior.Skip, DuplicateTimeBehavior.RunLast);

        Instant nodaNext = now + nodaDelay;
        Instant bclNext = Instant.FromDateTimeOffset(nowDto + bclDelay);
        nodaNext.Should().Be(bclNext);
        nodaNext.ToUnixTimeTicks().Should().Be(bclNext.ToUnixTimeTicks());
    }

    /// <summary>
    ///   Verifies spring-gap GetDelay absolute next-fire Instant for <see cref="SkippedTimeBehavior.RunAfter"/>
    ///   matches the BCL helper without relying on <see cref="Duration.ToTimeSpan"/> truncation.
    /// </summary>
    /// <remarks>
    ///   Instant equality companion for VZ-148 / RunBefore spring-forward hang helper contract (RunAfter stays green).
    /// </remarks>
    [Fact]
    public void GetDelayUntilNextLocalDayTime_SpringGap_RunAfter_NextFireInstantEqualsBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        Instant now = Instant.FromUtc(2025, 3, 9, 6, 0, 0);
        LocalTime target = new(2, 30, 0);
        DateTimeOffset nowDto = new(now.ToDateTimeUtc(), TimeSpan.Zero);

        TimeSpan bclDelay = DayTimeBclLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(nowDto, tz,
            LocalTimeToTimeOnly(target), SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunLast);
        Duration nodaDelay = DayTimeNodaLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(now, zone, target,
            SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunLast);

        Instant nodaNext = now + nodaDelay;
        Instant bclNext = Instant.FromDateTimeOffset(nowDto + bclDelay);
        nodaNext.Should().Be(bclNext);
        nodaNext.ToUnixTimeTicks().Should().Be(bclNext.ToUnixTimeTicks());
    }

    /// <summary>
    ///   Verifies spring-gap GetDelay absolute next-fire Instant for <see cref="SkippedTimeBehavior.RunBefore"/>
    ///   matches the BCL helper at tick resolution (Eastern <c>06:59:59.9999999Z</c>).
    /// </summary>
    /// <remarks>
    ///   Added for the RunBefore spring-forward hang / VZ-148. Historical TDD red on unfixed Noda
    ///   <see cref="Duration.Epsilon"/> (1 ns) RunBefore (<c>ToTimeSpan()</c> oracles cannot see that drift); green
    ///   after tick-align to one BCL tick before gap start.
    /// </remarks>
    [Fact]
    public void GetDelayUntilNextLocalDayTime_SpringGap_RunBefore_NextFireInstantEqualsBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        Instant now = Instant.FromUtc(2025, 3, 9, 6, 0, 0);
        LocalTime target = new(2, 30, 0);
        DateTimeOffset nowDto = new(now.ToDateTimeUtc(), TimeSpan.Zero);
        Instant expected = ExpectedEasternSpringGapRunBeforeInstant();

        TimeSpan bclDelay = DayTimeBclLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(nowDto, tz,
            LocalTimeToTimeOnly(target), SkippedTimeBehavior.RunBefore, DuplicateTimeBehavior.RunLast);
        Duration nodaDelay = DayTimeNodaLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(now, zone, target,
            SkippedTimeBehavior.RunBefore, DuplicateTimeBehavior.RunLast);

        Instant nodaNext = now + nodaDelay;
        Instant bclNext = Instant.FromDateTimeOffset(nowDto + bclDelay);
        bclNext.Should().Be(expected);
        // Default Instant display can hide sub-second drift; because-clause surfaces Epsilon vs one-tick (VZ-148).
        nodaNext.Should().Be(bclNext,
            "noda-bcl delta ns={0}", (nodaNext - bclNext).ToInt64Nanoseconds());
        nodaNext.ToUnixTimeTicks().Should().Be(bclNext.ToUnixTimeTicks());
    }

    /// <summary>
    ///   Verifies that after truncating a spring-gap <see cref="SkippedTimeBehavior.RunBefore"/> fire Instant to a
    ///   BCL tick (via <see cref="Instant.ToDateTimeUtc"/>), recomputed next-due makes measurable tick progress.
    /// </summary>
    /// <remarks>
    ///   Models the Noda <c>PrimeTestClock</c> virtual day-time recompute path that hung for RunBefore across a
    ///   spring-forward gap (VZ-148): historical Epsilon fire was gap start minus 1 ns; truncation yielded gap start
    ///   minus one tick; recompute returned a 99 ns delay that truncated back to the same due tick (no progress).
    ///   After tick-align (<c>Duration.FromTicks(1)</c>), delay rolls to the next calendar day.
    /// </remarks>
    [Fact]
    public void GetDelayUntilNextLocalDayTime_SpringGap_RunBefore_TruncatedFireTick_NextDueStrictlyAfterNow ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        LocalDate date = new(2025, 3, 9);
        LocalTime target = new(2, 30, 0);

        DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(date, target, zone,
            SkippedTimeBehavior.RunBefore, DuplicateTimeBehavior.RunLast, out Instant nodaFire)
            .Should().BeTrue();

        Instant scheduleNow = TruncateToBclTick(nodaFire);
        Duration delay = DayTimeNodaLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(scheduleNow, zone, target,
            SkippedTimeBehavior.RunBefore, DuplicateTimeBehavior.RunLast);
        Instant nextDueTruncated = TruncateToBclTick(scheduleNow + delay);

        nextDueTruncated.Should().BeGreaterThan(scheduleNow,
            "truncated next-due must advance past scheduleNow; delay ns={0}, scheduleNow ticks={1}, nextDue ticks={2}",
            delay.ToInt64Nanoseconds(), scheduleNow.ToUnixTimeTicks(), nextDueTruncated.ToUnixTimeTicks());
    }

    /// <summary>
    ///   Verifies ambiguous fall-back instants for <see cref="DuplicateTimeBehavior.RunFirst"/> and
    ///   <see cref="DuplicateTimeBehavior.RunLast"/> match the BCL helper.
    /// </summary>
    [Fact]
    public void TryGetLocalDayTimeFireInstantForDate_FallBack_Ambiguous_MatchesBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        LocalDate date = new(2025, 11, 2);
        LocalTime target = new(1, 30, 0);
        TimeOnly targetBcl = LocalTimeToTimeOnly(target);
        DateOnly calendarDate = new(date.Year, date.Month, date.Day);
        DayTimeBclLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(calendarDate,
            targetBcl, tz, SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunFirst, out DateTimeOffset bclFirst)
            .Should().BeTrue();
        DayTimeBclLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(calendarDate,
            targetBcl, tz, SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunLast, out DateTimeOffset bclLast)
            .Should().BeTrue();
        DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(date, target, zone,
            SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunFirst, out Instant nodaFirst).Should().BeTrue();
        DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(date, target, zone,
            SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunLast, out Instant nodaLast).Should().BeTrue();
        nodaFirst.Should().Be(Instant.FromDateTimeOffset(bclFirst));
        nodaLast.Should().Be(Instant.FromDateTimeOffset(bclLast));
    }

    /// <summary>
    ///   Verifies that ambiguous fall-back handling preserves expected ordering:
    ///   <see cref="DuplicateTimeBehavior.RunFirst"/> resolves to an earlier instant than
    ///   <see cref="DuplicateTimeBehavior.RunLast"/>.
    /// </summary>
    [Fact]
    public void TryGetLocalDayTimeFireInstantForDate_FallBack_RunFirstIsEarlierThanRunLast ()
    {
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(CreateUsEasternStyleZone());
        LocalDate date = new(2025, 11, 2);
        LocalTime target = new(1, 30, 0);

        DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(date, target, zone,
            SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunFirst, out Instant first).Should().BeTrue();
        DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(date, target, zone,
            SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunLast, out Instant last).Should().BeTrue();

        first.Should().BeLessThan(last);
    }

    /// <summary>
    ///   Verifies that a spring-forward gap wall time with <see cref="SkippedTimeBehavior.Skip"/> yields no fire
    ///   instant for that calendar date (covers gap resolution returning <c>false</c>).
    /// </summary>
    [Fact]
    public void TryGetLocalDayTimeFireInstantForDate_SpringGap_Skip_ReturnsFalse ()
    {
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(CreateUsEasternStyleZone());
        LocalDate date = new(2025, 3, 9);
        LocalTime target = new(2, 30, 0);
        bool resolved = DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(date, target, zone,
            SkippedTimeBehavior.Skip, DuplicateTimeBehavior.RunLast, out Instant _);
        resolved.Should().BeFalse();
    }

    /// <summary>
    ///   Verifies that an out-of-range <see cref="DuplicateTimeBehavior"/> value throws
    ///   <see cref="ArgumentOutOfRangeException"/> for an ambiguous fall-back mapping.
    /// </summary>
    [Fact]
    public void TryGetLocalDayTimeFireInstantForDate_FallBack_InvalidDuplicateBehavior_ThrowsArgumentOutOfRange ()
    {
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(CreateUsEasternStyleZone());
        LocalDate date = new(2025, 11, 2);
        LocalTime target = new(1, 30, 0);
        DuplicateTimeBehavior invalid = (DuplicateTimeBehavior)int.MaxValue;
        Action act = () => DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(date, target, zone,
            SkippedTimeBehavior.RunAfter, invalid, out Instant _);
        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("duplicateTimeBehavior");
    }

    /// <summary>
    ///   Verifies that an out-of-range <see cref="SkippedTimeBehavior"/> value throws
    ///   <see cref="ArgumentOutOfRangeException"/> when resolving a spring-forward gap mapping.
    /// </summary>
    [Fact]
    public void TryGetLocalDayTimeFireInstantForDate_SpringGap_InvalidSkippedBehavior_ThrowsArgumentOutOfRange ()
    {
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(CreateUsEasternStyleZone());
        LocalDate date = new(2025, 3, 9);
        LocalTime target = new(2, 30, 0);
        SkippedTimeBehavior invalid = (SkippedTimeBehavior)int.MaxValue;
        Action act = () => DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(date, target, zone,
            invalid, DuplicateTimeBehavior.RunLast, out Instant _);
        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("skippedTimeBehavior");
    }

    /// <summary>
    ///   Verifies that a null <see cref="DateTimeZone"/> throws <see cref="ArgumentNullException"/>.
    /// </summary>
    [Fact]
    public void TryGetLocalDayTimeFireInstantForDate_NullZone_ThrowsArgumentNull ()
    {
        Action act = () => DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(new LocalDate(2025, 1, 1),
            LocalTime.Midnight, null!, SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunLast, out Instant _);
        act.Should().Throw<ArgumentNullException>().WithParameterName("zone");
    }

    /// <summary>
    ///   Verifies <see cref="DayTimeNodaLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime"/> throws
    ///   <see cref="ArgumentNullException"/> when <c>zone</c> is null.
    /// </summary>
    [Fact]
    public void GetDelayUntilNextLocalDayTime_NullZone_ThrowsArgumentNullException ()
    {
        Action act = () => DayTimeNodaLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(
            Instant.FromUtc(2025, 1, 1, 12, 0, 0), null!, new LocalTime(8, 0, 0),
            SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunLast);
        act.Should().Throw<ArgumentNullException>().WithParameterName("zone");
    }

    /// <summary>
    ///   Verifies that when <c>scheduleNow</c> equals today&apos;s resolved fire instant, delay rolls forward to the
    ///   next calendar day occurrence (not <see cref="Duration.Zero"/>).
    /// </summary>
    [Fact]
    public void GetDelayUntilNextLocalDayTime_ScheduleNowEqualsFireInstant_RollsForwardToNextDay ()
    {
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(CreateUsEasternStyleZone());
        LocalTime target = new(8, 0, 0);
        LocalDate date = new(2025, 6, 1);
        DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(date, target, zone,
            SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunLast, out Instant fireInstant).Should().BeTrue();
        Duration delay = DayTimeNodaLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(fireInstant, zone, target,
            SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunLast);
        DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(date.PlusDays(1), target, zone,
            SkippedTimeBehavior.RunAfter, DuplicateTimeBehavior.RunLast, out Instant expectedNext).Should().BeTrue();
        delay.Should().Be(expectedNext - fireInstant);
        delay.Should().NotBe(Duration.Zero);
        delay.Should().Be(Duration.FromDays(1));
        (fireInstant + delay).Should().Be(expectedNext);
    }

    /// <summary>
    ///   Verifies spring-gap <see cref="SkippedTimeBehavior.Skip"/> leaves <c>fireInstant</c> at default when
    ///   unresolved for that calendar date.
    /// </summary>
    [Fact]
    public void TryGetLocalDayTimeFireInstantForDate_SpringGap_Skip_ReturnsFalseWithDefaultInstant ()
    {
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(CreateUsEasternStyleZone());
        LocalDate date = new(2025, 3, 9);
        LocalTime target = new(2, 30, 0);
        bool resolved = DayTimeNodaLocalWallTimeScheduling.TryGetLocalDayTimeFireInstantForDate(date, target, zone,
            SkippedTimeBehavior.Skip, DuplicateTimeBehavior.RunLast, out Instant fireInstant);
        resolved.Should().BeFalse();
        fireInstant.Should().Be(default);
    }

    /// <summary>
    ///   Creates <see cref="DayTimeTimerOptions"/> with <see cref="ConcurrentTriggerProcessing.RunConcurrently"/>
    ///   and the given skipped/duplicate policies.
    /// </summary>
    /// <param name="skippedTimeBehavior">Skipped spring-gap policy.</param>
    /// <param name="duplicateTimeBehavior">Ambiguous local-time policy.</param>
    /// <returns>Options for Noda <see cref="IPrimeClock"/> local <c>RegisterTimeOfDay</c> overloads.</returns>
    private static DayTimeTimerOptions CreateLocalDayTimeTimerOptions (SkippedTimeBehavior skippedTimeBehavior,
        DuplicateTimeBehavior duplicateTimeBehavior) =>
        new()
        {
            ConcurrentTriggerProcessing = ConcurrentTriggerProcessing.RunConcurrently,
            SkippedTimeBehavior = skippedTimeBehavior,
            DuplicateTimeBehavior = duplicateTimeBehavior
        };

    /// <summary>
    ///   Verifies <see cref="ClockDayTimeTimerRegistration"/> applies <see cref="SkippedTimeBehavior.RunAfter"/> for
    ///   local day-time scheduling by matching <see cref="IClockDayTimeTimer.TimeUntilNextCallback"/> to the BCL
    ///   scheduling oracle (same zone via <see cref="BclDateTimeZone"/>).
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_LocalSpringGap_SkippedRunAfter_TimeUntilNextMatchesBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        Instant utcNow = Instant.FromUtc(2025, 3, 9, 6, 0, 0);
        IPrimeClock clock = new PrimeClock(new FakeClock(utcNow), zone);
        LocalTime target = new(2, 30, 0);
        DayTimeTimerOptions options = CreateLocalDayTimeTimerOptions(SkippedTimeBehavior.RunAfter,
            DuplicateTimeBehavior.RunLast);
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(target, () => { },
            TestContext.Current.CancellationToken, options);
        TimeSpan expected = DayTimeBclLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(clock.LocalNowDateTimeOffset, tz,
            LocalTimeToTimeOnly(target), options.SkippedTimeBehavior, options.DuplicateTimeBehavior);
        timer.TimeUntilNextCallback.Should().Be((long)expected.TotalMilliseconds);
    }

    /// <summary>
    ///   Verifies <see cref="ClockDayTimeTimerRegistration"/> applies <see cref="SkippedTimeBehavior.RunBefore"/> for
    ///   local day-time scheduling by matching <see cref="IClockDayTimeTimer.TimeUntilNextCallback"/> to the BCL
    ///   oracle.
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_LocalSpringGap_SkippedRunBefore_TimeUntilNextMatchesBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        Instant utcNow = Instant.FromUtc(2025, 3, 9, 6, 0, 0);
        IPrimeClock clock = new PrimeClock(new FakeClock(utcNow), zone);
        LocalTime target = new(2, 30, 0);
        DayTimeTimerOptions options = CreateLocalDayTimeTimerOptions(SkippedTimeBehavior.RunBefore,
            DuplicateTimeBehavior.RunLast);
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(target, () => { },
            TestContext.Current.CancellationToken, options);
        TimeSpan expected = DayTimeBclLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(clock.LocalNowDateTimeOffset, tz,
            LocalTimeToTimeOnly(target), options.SkippedTimeBehavior, options.DuplicateTimeBehavior);
        timer.TimeUntilNextCallback.Should().Be((long)expected.TotalMilliseconds);
    }

    /// <summary>
    ///   Verifies <see cref="ClockDayTimeTimerRegistration"/> applies <see cref="SkippedTimeBehavior.Skip"/> for local
    ///   day-time scheduling by matching <see cref="IClockDayTimeTimer.TimeUntilNextCallback"/> to the BCL oracle.
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_LocalSpringGap_SkippedSkip_TimeUntilNextMatchesBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        Instant utcNow = Instant.FromUtc(2025, 3, 9, 6, 0, 0);
        IPrimeClock clock = new PrimeClock(new FakeClock(utcNow), zone);
        LocalTime target = new(2, 30, 0);
        DayTimeTimerOptions options = CreateLocalDayTimeTimerOptions(SkippedTimeBehavior.Skip,
            DuplicateTimeBehavior.RunLast);
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(target, () => { },
            TestContext.Current.CancellationToken, options);
        TimeSpan expected = DayTimeBclLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(clock.LocalNowDateTimeOffset, tz,
            LocalTimeToTimeOnly(target), options.SkippedTimeBehavior, options.DuplicateTimeBehavior);
        timer.TimeUntilNextCallback.Should().Be((long)expected.TotalMilliseconds);
    }

    /// <summary>
    ///   Verifies <see cref="DuplicateTimeBehavior.RunFirst"/> for an ambiguous fall-back wall time by matching
    ///   <see cref="IClockDayTimeTimer.TimeUntilNextCallback"/> to the BCL oracle.
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_LocalFallBack_DuplicateRunFirst_TimeUntilNextMatchesBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        Instant utcNow = Instant.FromUtc(2025, 11, 2, 4, 0, 0);
        IPrimeClock clock = new PrimeClock(new FakeClock(utcNow), zone);
        LocalTime target = new(1, 30, 0);
        DayTimeTimerOptions options = CreateLocalDayTimeTimerOptions(SkippedTimeBehavior.RunAfter,
            DuplicateTimeBehavior.RunFirst);
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(target, () => { },
            TestContext.Current.CancellationToken, options);
        TimeSpan expected = DayTimeBclLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(clock.LocalNowDateTimeOffset, tz,
            LocalTimeToTimeOnly(target), options.SkippedTimeBehavior, options.DuplicateTimeBehavior);
        timer.TimeUntilNextCallback.Should().Be((long)expected.TotalMilliseconds);
    }

    /// <summary>
    ///   Verifies <see cref="DuplicateTimeBehavior.RunLast"/> for an ambiguous fall-back wall time by matching
    ///   <see cref="IClockDayTimeTimer.TimeUntilNextCallback"/> to the BCL oracle.
    /// </summary>
    [Fact]
    public void RegisterTimeOfDay_LocalFallBack_DuplicateRunLast_TimeUntilNextMatchesBclOracle ()
    {
        TimeZoneInfo tz = CreateUsEasternStyleZone();
        DateTimeZone zone = BclDateTimeZone.FromTimeZoneInfo(tz);
        Instant utcNow = Instant.FromUtc(2025, 11, 2, 4, 0, 0);
        IPrimeClock clock = new PrimeClock(new FakeClock(utcNow), zone);
        LocalTime target = new(1, 30, 0);
        DayTimeTimerOptions options = CreateLocalDayTimeTimerOptions(SkippedTimeBehavior.RunAfter,
            DuplicateTimeBehavior.RunLast);
        using IClockDayTimeTimer timer = clock.RegisterTimeOfDay(target, () => { },
            TestContext.Current.CancellationToken, options);
        TimeSpan expected = DayTimeBclLocalWallTimeScheduling.GetDelayUntilNextLocalDayTime(clock.LocalNowDateTimeOffset, tz,
            LocalTimeToTimeOnly(target), options.SkippedTimeBehavior, options.DuplicateTimeBehavior);
        timer.TimeUntilNextCallback.Should().Be((long)expected.TotalMilliseconds);
    }
}

#endif
