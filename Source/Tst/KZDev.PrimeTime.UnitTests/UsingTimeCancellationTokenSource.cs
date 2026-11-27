// Copyright (c) Kevin Zehrer
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Diagnostics.CodeAnalysis;

using AwesomeAssertions;

using KZDev.PrimeTime.Tests;

using NodaTime;

namespace KZDev.PrimeTime.UnitTests;

//################################################################################
/// <summary>
///   Unit tests for <see cref="TimeCancellationTokenSource"/> dispose and cancel surfaces
///   (T-06 mutation-kill survivors). Constructed via <see cref="IPrimeClock"/> Duration factory members.
/// </summary>
[ExcludeFromCodeCoverage]
public sealed class UsingTimeCancellationTokenSource : UnitTestBase
{
    #region Constructors/Finalizers

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Initializes a new instance of the <see cref="UsingTimeCancellationTokenSource"/> class.
    /// </summary>
    /// <param name="xUnitTestOutputHelper">
    ///   The xUnit test output helper that can be used to output test messages.
    /// </param>
    public UsingTimeCancellationTokenSource (ITestOutputHelper xUnitTestOutputHelper)
        : base(xUnitTestOutputHelper)
    {
    }
    //----------------------------------------------------------------------------

    #endregion Constructors/Finalizers

    #region Tests

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that <see cref="TimeCancellationTokenSource.Token"/> throws
    ///   <see cref="ObjectDisposedException"/> after dispose.
    /// </summary>
    [Fact]
    public void Disposed_TokenGetter_ThrowsObjectDisposedException ()
    {
        IPrimeClock clock = new PrimeClock();
        TimeCancellationTokenSource timeCts = clock.GetTimeCancellationToken(Duration.FromHours(1));
        timeCts.Dispose();
        Func<CancellationToken> act = () => timeCts.Token;
        act.Should().ThrowExactly<ObjectDisposedException>().
            Which.ObjectName.Should().Be(nameof(TimeCancellationTokenSource));
    }
    //----------------------------------------------------------------------------

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that <see cref="TimeCancellationTokenSource.IsCancellationRequested"/> throws
    ///   <see cref="ObjectDisposedException"/> after dispose.
    /// </summary>
    [Fact]
    public void Disposed_IsCancellationRequested_ThrowsObjectDisposedException ()
    {
        IPrimeClock clock = new PrimeClock();
        TimeCancellationTokenSource timeCts = clock.GetTimeCancellationToken(Duration.FromHours(1));
        timeCts.Dispose();
        Func<bool> act = () => timeCts.IsCancellationRequested;
        act.Should().ThrowExactly<ObjectDisposedException>().
            Which.ObjectName.Should().Be(nameof(TimeCancellationTokenSource));
    }
    //----------------------------------------------------------------------------

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that <see cref="TimeCancellationTokenSource.Cancel()"/> throws
    ///   <see cref="ObjectDisposedException"/> after dispose and does not forward cancel to the
    ///   primary source (pre-captured token stays uncancelled).
    /// </summary>
    [Fact]
    public void Disposed_Cancel_ThrowsObjectDisposedException ()
    {
        IPrimeClock clock = new PrimeClock();
        TimeCancellationTokenSource timeCts = clock.GetTimeCancellationToken(Duration.FromHours(1));
        CancellationToken tokenBeforeDispose = timeCts.Token;
        timeCts.Dispose();
        Action act = timeCts.Cancel;
        act.Should().ThrowExactly<ObjectDisposedException>().
            Which.ObjectName.Should().Be(nameof(TimeCancellationTokenSource));
        tokenBeforeDispose.IsCancellationRequested.Should().BeFalse(
            "Cancel after Dispose must throw before forwarding to the primary source");
    }
    //----------------------------------------------------------------------------

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that <see cref="TimeCancellationTokenSource.Cancel(bool)"/> throws
    ///   <see cref="ObjectDisposedException"/> identifying the wrapper after dispose and does not
    ///   forward cancel to the primary source.
    /// </summary>
    [Fact]
    public void Disposed_CancelBool_ThrowsObjectDisposedException ()
    {
        IPrimeClock clock = new PrimeClock();
        TimeCancellationTokenSource timeCts = clock.GetTimeCancellationToken(Duration.FromHours(1));
        CancellationToken tokenBeforeDispose = timeCts.Token;
        timeCts.Dispose();
        Action act = () => timeCts.Cancel(throwOnFirstException: false);
        act.Should().ThrowExactly<ObjectDisposedException>().
            Which.ObjectName.Should().Be(nameof(TimeCancellationTokenSource));
        tokenBeforeDispose.IsCancellationRequested.Should().BeFalse(
            "Cancel(bool) after Dispose must throw before forwarding to the primary source");
    }
    //----------------------------------------------------------------------------

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that <see cref="TimeCancellationTokenSource.Cancel(bool)"/> before dispose
    ///   forwards to the primary source and cancels the token.
    /// </summary>
    [Fact]
    public void CancelBool_BeforeDispose_ForwardsAndCancels ()
    {
        IPrimeClock clock = new PrimeClock();
        using TimeCancellationTokenSource timeCts = clock.GetTimeCancellationToken(Duration.FromHours(1));
        timeCts.IsCancellationRequested.Should().BeFalse();
        timeCts.Cancel(throwOnFirstException: false);
        timeCts.IsCancellationRequested.Should().BeTrue();
        timeCts.Token.IsCancellationRequested.Should().BeTrue();
    }
    //----------------------------------------------------------------------------

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that calling <see cref="TimeCancellationTokenSource.Dispose"/> twice does not throw
    ///   and the instance remains disposed afterward.
    /// </summary>
    [Fact]
    public void Dispose_CalledTwice_IsIdempotent ()
    {
        IPrimeClock clock = new PrimeClock();
        TimeCancellationTokenSource timeCts = clock.GetTimeCancellationToken(Duration.FromHours(1));
        timeCts.Dispose();
        Action secondDispose = timeCts.Dispose;
        secondDispose.Should().NotThrow();
        Func<CancellationToken> tokenAfter = () => timeCts.Token;
        tokenAfter.Should().ThrowExactly<ObjectDisposedException>().
            Which.ObjectName.Should().Be(nameof(TimeCancellationTokenSource));
    }
    //----------------------------------------------------------------------------

    //----------------------------------------------------------------------------
    /// <summary>
    ///   Verifies that disposing a linked time cancellation wrapper tears down the primary and
    ///   additional sources so Token and Cancel are unusable afterward.
    /// </summary>
    [Fact]
    public void Dispose_DisposesAdditionalLinkedSources ()
    {
        IPrimeClock clock = new PrimeClock();
        using CancellationTokenSource userCts = new();
        TimeCancellationTokenSource linkedSource =
            clock.LinkTimeCancellationToken(Duration.FromHours(1), userCts.Token);
        linkedSource.Token.IsCancellationRequested.Should().BeFalse();
        linkedSource.Dispose();
        Func<CancellationToken> tokenAfter = () => linkedSource.Token;
        tokenAfter.Should().ThrowExactly<ObjectDisposedException>().
            Which.ObjectName.Should().Be(nameof(TimeCancellationTokenSource));
        Action cancelAfter = () => linkedSource.Cancel(throwOnFirstException: false);
        cancelAfter.Should().ThrowExactly<ObjectDisposedException>().
            Which.ObjectName.Should().Be(nameof(TimeCancellationTokenSource));
        Func<bool> isCancelledAfter = () => linkedSource.IsCancellationRequested;
        isCancelledAfter.Should().ThrowExactly<ObjectDisposedException>().
            Which.ObjectName.Should().Be(nameof(TimeCancellationTokenSource));
    }
    //----------------------------------------------------------------------------

    #endregion Tests
}
//################################################################################
