// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Cli.Running;

/// <summary>
/// Keeps the faults recorded while generating one patient, in record order, so they can travel with the patient's
/// resources to whoever writes them (a shard's committer, which counts them and appends them to the ledger in patient
/// order) or be searched for one resource (<c>explain</c>). Not thread-safe; one per patient.
/// </summary>
internal sealed class FaultRecorder : IFaultLedger
{
    private readonly List<(ResourceKind Kind, string ResourceId, FaultKind Fault)> _records = [];

    /// <summary>Every fault recorded so far, in record order.</summary>
    public IReadOnlyList<(ResourceKind Kind, string ResourceId, FaultKind Fault)> Records => _records;

    /// <inheritdoc />
    public void Record(ResourceKind kind, string resourceId, FaultKind fault) => _records.Add((kind, resourceId, fault));
}
