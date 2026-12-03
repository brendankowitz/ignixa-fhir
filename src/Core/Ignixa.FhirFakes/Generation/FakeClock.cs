// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Generation;

/// <summary>
/// The default clock for generated data. Every timestamp the library produces (for example <c>meta.lastUpdated</c>,
/// ages and scenario start dates) is computed from a <see cref="TimeProvider"/> that defaults to
/// <see cref="Reference"/>, so output does not depend on when it is generated. Pass <see cref="TimeProvider.System"/>
/// to opt back into wall-clock time.
/// </summary>
public static class FakeClock
{
    /// <summary>
    /// The fixed reference instant, 2025-01-01T00:00:00Z.
    /// </summary>
    public static readonly DateTimeOffset ReferenceTime = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// A clock frozen at <see cref="ReferenceTime"/>.
    /// </summary>
    public static TimeProvider Reference { get; } = new FixedTimeProvider(ReferenceTime);

    /// <summary>
    /// Returns a clock frozen at <paramref name="instant"/>, whose local time zone is UTC.
    /// </summary>
    public static TimeProvider At(DateTimeOffset instant) => new FixedTimeProvider(instant.ToUniversalTime());

    private sealed class FixedTimeProvider(DateTimeOffset instant) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => instant;
    }
}
