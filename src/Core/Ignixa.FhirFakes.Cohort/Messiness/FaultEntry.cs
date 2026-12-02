// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Messiness;

/// <summary>
/// One catalogued fault: the resource kinds it may be injected into and the observed phenomenon that justifies it.
/// </summary>
/// <param name="Kind">The fault.</param>
/// <param name="AppliesTo">The kinds the fault may be injected into, in ascending order; a model may rate only these.</param>
/// <param name="Evidence">The phenomenon observed in real acute-care data that the fault reproduces.</param>
public sealed record FaultEntry(FaultKind Kind, IReadOnlyList<ResourceKind> AppliesTo, string Evidence)
{
    /// <summary>The fault's name in models and manifests: the exact <see cref="FaultKind"/> member name.</summary>
    public string Name => Kind.ToString();
}
