// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// Fault rates and the overall messiness dial. The fault catalogue is closed: a model can rate only the faults
/// <see cref="FaultCatalogue"/> lists, each only on the resource kinds it applies to.
/// </summary>
public sealed record MessinessSection
{
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> _faults =
        ModelCollections.EmptyMap<IReadOnlyDictionary<string, double>>();

    /// <summary>Multiplies every fault rate, with probabilities clamped at 1; between 0 and 1,000, default 1; 0 is a clean run.</summary>
    public double Scale { get; init; } = 1;

    /// <summary>
    /// Rates in [0, 1] keyed by <see cref="FaultEntry.Name"/>, then by the <see cref="ResourceKindInfo.Name"/> of a kind in
    /// the fault's <see cref="FaultEntry.AppliesTo"/>. A fault is never injected into a kind it does not rate.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Faults { get => _faults; init => _faults = Freeze(value); }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Freeze(IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> faults)
    {
        ArgumentNullException.ThrowIfNull(faults);
        return ModelCollections.SortedMap(faults.ToDictionary(pair => pair.Key, pair => ModelCollections.SortedMap(pair.Value), StringComparer.Ordinal));
    }
}
