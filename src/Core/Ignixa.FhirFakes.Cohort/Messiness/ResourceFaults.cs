// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Messiness;

/// <summary>
/// The fault decisions of one resource as it is emitted (see <see cref="PatientContext.Faults"/>). <see cref="Inject"/>
/// both decides a fault and records it, so a provider calls it only once it knows the fault would change the resource,
/// and the ledger holds exactly the faults the output shows. A fault that adds a resource after this one is decided by
/// <see cref="Adds"/> and recorded on the added resource by <see cref="Copy"/>. The default value injects nothing.
/// </summary>
internal readonly struct ResourceFaults
{
    // Null when nothing can be injected into the resource: messiness is off or the kind is unrated.
    private readonly MessinessContext? _messiness;
    private readonly IFaultLedger? _ledger;
    private readonly ResourceKind _kind;
    private readonly ulong _resourceKey;
    private readonly string? _resourceId;

    public ResourceFaults(MessinessContext messiness, IFaultLedger? ledger, ResourceKind kind, ulong resourceKey, string resourceId)
    {
        _messiness = messiness;
        _ledger = ledger;
        _kind = kind;
        _resourceKey = resourceKey;
        _resourceId = resourceId;
    }

    /// <summary>
    /// Decides <paramref name="fault"/> for this resource and, when injected, records it to the ledger (if one is attached).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="fault"/> does not apply to the resource's kind.</exception>
    public bool Inject(FaultKind fault)
    {
        if (_messiness is null || !_messiness.Decide(_kind, _resourceKey, fault))
        {
            return false;
        }

        _ledger?.Record(_kind, _resourceId!, fault);
        return true;
    }

    /// <summary>
    /// Decides <paramref name="fault"/>, one that adds a resource after this one (<see cref="FaultKind.ExactDuplicate"/>,
    /// <see cref="FaultKind.DuplicateIdentifier"/>), without recording it: the added resource records it through
    /// <see cref="Copy"/>, so it is counted only if that resource is written.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="fault"/> does not apply to the resource's kind.</exception>
    public bool Adds(FaultKind fault) => _messiness is not null && _messiness.Decide(_kind, _resourceKey, fault);

    /// <summary>
    /// The faults of the resource that <paramref name="fault"/> adds after this one, under <paramref name="copyId"/>: the
    /// same decisions (same resource key), so a copy written through it repeats every fault of this resource, recorded under
    /// its own id, after <paramref name="fault"/> itself.
    /// </summary>
    /// <exception cref="InvalidOperationException">Nothing can be injected into this resource.</exception>
    public ResourceFaults Copy(FaultKind fault, string copyId)
    {
        if (_messiness is null)
        {
            throw new InvalidOperationException("No fault can be injected into this resource, so none can add a copy of it.");
        }

        _ledger?.Record(_kind, copyId, fault);
        return new ResourceFaults(_messiness, _ledger, _kind, _resourceKey, copyId);
    }

    /// <summary>A uniform in [0, 1) for an injected <paramref name="fault"/> to draw from; see <see cref="MessinessContext.Draw"/>.</summary>
    /// <exception cref="InvalidOperationException">Nothing can be injected into this resource.</exception>
    public double Draw(FaultKind fault) =>
        _messiness is null
            ? throw new InvalidOperationException("No fault can be injected into this resource, so none has a value to draw.")
            : _messiness.Draw(_resourceKey, fault);

    /// <summary>Chooses one of <paramref name="count"/> forms of an injected <paramref name="fault"/>; see <see cref="MessinessContext.Choose"/>.</summary>
    /// <exception cref="InvalidOperationException">Nothing can be injected into this resource.</exception>
    public int Choose(FaultKind fault, int count) =>
        _messiness is null
            ? throw new InvalidOperationException("No fault can be injected into this resource, so none has a form to choose.")
            : _messiness.Choose(_resourceKey, fault, count);
}
