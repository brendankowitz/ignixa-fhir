// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Providers;

namespace Ignixa.FhirFakes.Cohort.Verification;

/// <summary>
/// The administrations an administered order of a model gets. <c>chains.requestToAdministration.children</c> is what is
/// planned; an order's frequency and its stay's discharge cut it short, so the distribution to expect in a sample is
/// simulated: the engine's own skeletons and <see cref="MedicationsProvider.AdministrationCounts"/> over patients of a fixed
/// seed, which makes it a pure function of the model.
/// </summary>
internal static class SimulatedAdministrations
{
    private const ulong Seed = 0x7665_7269_6679_2121; // "verify!!"

    // Enough patients that the simulation's own error stays well inside the quantiles floor, and a bound on the orders drawn.
    private const int Patients = 5_000;
    private const int MaxAdministeredOrders = 500_000;

    /// <summary>The administrations per administered order under <paramref name="model"/>, or null when it administers none.</summary>
    public static NumericCdf? PerOrder(EffectiveModel model) => Orders(model) is { Count: > 0 } orders
        ? NumericCdf.Of(new DistributionSpec(
            DistributionFactory.MixtureFamily,
            Value: null,
            Knots: null,
            Weights: null,
            [.. orders.Select(entry => new MixtureComponentSpec(
                entry.Value, new DistributionSpec(DistributionFactory.ConstFamily, entry.Key, Knots: null, Weights: null, Components: null)))]))
        : null;

    /// <summary>The mean administrations per administered order under <paramref name="model"/>, 0 when it administers none.</summary>
    public static double MeanPerOrder(EffectiveModel model) =>
        Orders(model) is { Count: > 0 } orders ? orders.Sum(entry => (double)entry.Key * entry.Value) / orders.Values.Sum() : 0;

    // The administered orders by their administrations.
    private static SortedDictionary<int, int> Orders(EffectiveModel model)
    {
        var sampler = new SkeletonSampler(model);
        var provider = new MedicationsProvider(CohortShapes.FromCanonicals(model.Model.Canonicals), model.Model);
        var buffer = new ArrayBufferWriter<byte>();
        SortedDictionary<int, int> orders = [];
        int administered = 0;
        for (int patient = 0; patient < Patients && administered < MaxAdministeredOrders; patient++)
        {
            var context = new PatientContext(Seed, patient, CohortEngine.PatientId(Seed, patient), model, sampler.Sample(Seed, patient), buffer);
            foreach (int count in provider.AdministrationCounts(context))
            {
                orders[count] = orders.GetValueOrDefault(count) + 1;
                administered++;
            }
        }

        return orders;
    }
}
