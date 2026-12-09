// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Tests.Support;

/// <summary>Keeps every recorded fault, in record order.</summary>
internal sealed class RecordingFaultLedger : IFaultLedger
{
    private readonly List<FaultRecord> _records = [];

    public IReadOnlyList<FaultRecord> Records => _records;

    public void Record(ResourceKind kind, string resourceId, FaultKind fault) => _records.Add(new FaultRecord(kind, resourceId, fault));
}
