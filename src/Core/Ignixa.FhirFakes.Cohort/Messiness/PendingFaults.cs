// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Messiness;

/// <summary>
/// The faults injected into the resource being emitted, held until <see cref="PatientContext.Commit"/> has handed the
/// resource to its writer, so a ledger only ever hears of resources that were written. Not thread-safe; one per patient.
/// </summary>
internal sealed class PendingFaults : IFaultLedger
{
    private readonly List<(ResourceKind Kind, string ResourceId, FaultKind Fault)> _records = [];

    /// <inheritdoc />
    public void Record(ResourceKind kind, string resourceId, FaultKind fault) => _records.Add((kind, resourceId, fault));

    /// <summary>Records every pending fault to <paramref name="ledger"/>, in injection order, and forgets them.</summary>
    public void FlushTo(IFaultLedger ledger)
    {
        foreach ((ResourceKind kind, string resourceId, FaultKind fault) in _records)
        {
            ledger.Record(kind, resourceId, fault);
        }

        _records.Clear();
    }
}
