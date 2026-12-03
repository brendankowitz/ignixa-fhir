// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Messiness;

/// <summary>
/// Receives every fault injected into generated output, as it is injected: the ground truth behind manifest fault counts
/// and per-resource explanations.
/// </summary>
public interface IFaultLedger
{
    /// <summary>Records that <paramref name="fault"/> was injected into the resource of <paramref name="kind"/> with id <paramref name="resourceId"/>.</summary>
    void Record(ResourceKind kind, string resourceId, FaultKind fault);
}
