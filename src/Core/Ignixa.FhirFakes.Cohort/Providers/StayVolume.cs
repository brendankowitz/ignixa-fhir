// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// A <see cref="VolumeGroup"/> ready to sample: how many events a stay has, and when each happens. The LOS bin a
/// count is drawn from follows the group's <see cref="VolumeScope"/>. Rounding is IEEE half away from zero, identical on
/// every machine.
/// </summary>
internal sealed class StayVolume
{
    private readonly Dictionary<string, IDistribution> _counts;
    private readonly double _density;
    private readonly VolumeScope _scope;
    private readonly LosBinner _binner;

    private StayVolume(Dictionary<string, IDistribution> counts, double density, VolumeScope scope, LosBinner binner)
    {
        _counts = counts;
        _density = density;
        _scope = scope;
        _binner = binner;
    }

    /// <summary>Builds the volume of <paramref name="definition"/>'s group in a validated model, or <see langword="null"/> when the group is absent.</summary>
    public static StayVolume? Create(CohortModel model, VolumeGroupDefinition definition) => definition.Select(model.Volumes) is not { } group
        ? null
        : new StayVolume(
            group.Counts.ToDictionary(
                bin => bin.Key,
                bin => DistributionFactory.Create(bin.Value, ModelPath.Property($"{definition.Path}.counts", bin.Key)),
                StringComparer.Ordinal),
            group.Density,
            definition.Scope,
            new LosBinner(model.Topology.LosBins));

    /// <summary>
    /// Returns the event count of <paramref name="stay"/>'s encounter of the group's scope for draw <paramref name="u"/>:
    /// the count sampled in the scope's LOS bin times the density, rounded. Event <c>n</c> keeps its own draws whatever
    /// the count, so lowering the density drops trailing events without changing the ones that remain.
    /// </summary>
    /// <exception cref="InvalidOperationException">The scope is <see cref="VolumeScope.IcuStay"/> and the stay has no ICU stay.</exception>
    /// <exception cref="OverflowException">The scaled count exceeds <see cref="int.MaxValue"/>.</exception>
    public int Count(StaySkeleton stay, double u) =>
        checked((int)Math.Round(_counts[Bin(stay)].Sample(u) * _density, MidpointRounding.AwayFromZero));

    /// <summary>Returns the instant at fraction <paramref name="u"/> of [<paramref name="start"/>, <paramref name="end"/>], to the second.</summary>
    public static long Within(long start, long end, double u) =>
        start + (long)Math.Round(u * (end - start), MidpointRounding.AwayFromZero);

    // ED visits are binned by the stay they lead to, like the stay itself; ICU stays by their own duration.
    private string Bin(StaySkeleton stay) => _scope != VolumeScope.IcuStay
        ? stay.LosBin
        : stay.IcuStartEpoch is { } start && stay.IcuEndEpoch is { } end
            ? _binner.Bin((end - start) / (double)CivilCalendar.SecondsPerDay)
            : throw new InvalidOperationException("An ICU-scoped volume needs a stay with an ICU stay.");
}
