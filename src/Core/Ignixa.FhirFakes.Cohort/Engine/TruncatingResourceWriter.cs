// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// Forwards the first <c>quota[kind]</c> resources of each kind to a target writer and drops the rest, so a patient
/// regenerated through it keeps a per-kind prefix of its resources. As the patient's ledger, it forwards the faults of
/// the resource last written only if it kept that resource: <see cref="PatientContext.Commit"/> records a resource's
/// faults right after writing it. Not thread-safe.
/// </summary>
internal sealed class TruncatingResourceWriter : IResourceWriter, IFaultLedger
{
    // Every kind above the encounters may be truncated; the Patient and its encounters are the skeleton every other
    // patient resource hangs from, and the reference kinds are facility-scoped.
    private const ResourceKind LastSkeletonKind = ResourceKind.IcuEncounter;

    // Kinds that reference each other in both directions, so no per-kind prefix of one is safe without the others whole: a
    // culture lists its organisms and an organism its susceptibilities as hasMember (the only references to a kind of
    // higher value), and each child names its parent as derivedFrom. A group is kept whole or dropped whole.
    private static readonly ResourceKind[][] InterlinkedGroups =
    [
        [ResourceKind.MicrobiologyTestObservation, ResourceKind.MicrobiologyOrganismObservation, ResourceKind.MicrobiologySusceptibilityObservation],
    ];

    private readonly IResourceWriter _target;
    private readonly IFaultLedger? _ledger;
    private readonly long[] _remaining;

    // Whether the resource last written was kept, so its faults are forwarded.
    private bool _lastKept;

    private TruncatingResourceWriter(IResourceWriter target, IFaultLedger? ledger, long[] quotas, long dropped)
    {
        _target = target;
        _ledger = ledger;
        _remaining = quotas;
        Dropped = dropped;
    }

    /// <summary>How many resources the writer drops when the patient it was planned for is regenerated through it.</summary>
    public long Dropped { get; }

    /// <summary>
    /// Plans the truncation of a patient whose uncapped output had <paramref name="counts"/> to at most
    /// <paramref name="cap"/> resources: kinds above <see cref="ResourceKind.IcuEncounter"/>, in descending kind order,
    /// lose their trailing resources until the patient fits, so every kind before the last one touched is emptied. A kind
    /// references kinds of lower value only, apart from the microbiology results, whose <c>hasMember</c> and
    /// <c>derivedFrom</c> link cultures, organisms and susceptibilities both ways: when any of the three loses a resource,
    /// all three are emptied. So a kept resource never references a dropped one, and the patient may keep fewer than the cap.
    /// </summary>
    /// <param name="counts">The patient's uncapped resource counts per kind.</param>
    /// <param name="cap">The cap, at least 1.</param>
    /// <param name="target">Receives the kept resources.</param>
    /// <param name="ledger">Receives the faults of the kept resources; null records none.</param>
    public static TruncatingResourceWriter ForCap(NullResourceWriter counts, long cap, IResourceWriter target, IFaultLedger? ledger)
    {
        long[] quotas = new long[ResourceKinds.All.Count];
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            quotas[(int)info.Kind] = counts.Resources(info.Kind);
        }

        long excess = counts.TotalResources - cap;
        long dropped = 0;
        for (int kind = quotas.Length - 1; kind > (int)LastSkeletonKind && dropped < excess; kind--)
        {
            long drop = Math.Min(quotas[kind], excess - dropped);
            quotas[kind] -= drop;
            dropped += drop;
        }

        foreach (ResourceKind[] group in InterlinkedGroups)
        {
            if (group.Any(kind => quotas[(int)kind] < counts.Resources(kind)))
            {
                foreach (ResourceKind kind in group)
                {
                    dropped += quotas[(int)kind];
                    quotas[(int)kind] = 0;
                }
            }
        }

        return new TruncatingResourceWriter(target, ledger, quotas, dropped);
    }

    /// <inheritdoc />
    public void Write(ResourceKind kind, ReadOnlySpan<byte> resourceJson)
    {
        _lastKept = _remaining[(int)kind] > 0;
        if (_lastKept)
        {
            _remaining[(int)kind]--;
            _target.Write(kind, resourceJson);
        }
    }

    /// <summary>Forwards a fault of the resource last written to the ledger if that resource was kept.</summary>
    public void Record(ResourceKind kind, string resourceId, FaultKind fault)
    {
        if (_lastKept)
        {
            _ledger?.Record(kind, resourceId, fault);
        }
    }
}
