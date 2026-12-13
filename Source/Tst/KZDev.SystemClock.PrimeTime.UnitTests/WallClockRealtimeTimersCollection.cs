// Copyright (c) Kevin Zehrer
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Diagnostics.CodeAnalysis;

namespace KZDev.SystemClock.PrimeTime.UnitTests;

/// <summary>
///   Serializes wall-clock interval and day-time timer Facts so they do not contend for the
///   thread pool / timer queue under parallel xUnit collections (GHA flake mitigation).
/// </summary>
[ExcludeFromCodeCoverage]
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WallClockRealtimeTimersCollection
{
    /// <summary>
    ///   Collection name applied to wall-clock realtime timer test classes.
    /// </summary>
    public const string Name = nameof(WallClockRealtimeTimersCollection);
}
