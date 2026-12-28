// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// When the ward doses of one order are given: dose <c>k</c> is due <c>k</c> intervals of 24 h / doses per day after the
/// order and given at most <see cref="MaxDelaySeconds"/> (and a quarter interval) late, so doses never change order, until
/// the discharge. An order without a frequency has no schedule: its doses are given at any time before the discharge.
/// </summary>
/// <param name="Ordered">When the order was authored, in Unix seconds.</param>
/// <param name="Discharge">When the stay, and with it the order, ends; not before <paramref name="Ordered"/>.</param>
/// <param name="DosesPerDay">The doses a day of the order's frequency, or null for an order without one.</param>
internal readonly record struct DoseSchedule(long Ordered, long Discharge, int? DosesPerDay)
{
    /// <summary>The most seconds after it is due a dose is given.</summary>
    public const long MaxDelaySeconds = 3600;

    /// <summary>The doses given of <paramref name="planned"/> (at least 1): those due by the discharge, always the first.</summary>
    public int Count(int planned) =>
        DosesPerDay is { } perDay ? (int)Math.Min(planned, 1 + ((Discharge - Ordered) / Interval(perDay))) : planned;

    /// <summary>When dose <paramref name="k"/> (below <see cref="Count"/>) is given, for draw <paramref name="u"/>.</summary>
    public long GivenAt(int k, double u)
    {
        if (DosesPerDay is not { } perDay)
        {
            return StayVolume.Within(Ordered, Discharge, u);
        }

        long interval = Interval(perDay);
        long due = Ordered + (k * interval);
        return StayVolume.Within(due, Math.Min(due + Math.Min(MaxDelaySeconds, interval / 4), Discharge), u);
    }

    private static long Interval(int dosesPerDay) => CivilCalendar.SecondsPerDay / dosesPerDay;
}
