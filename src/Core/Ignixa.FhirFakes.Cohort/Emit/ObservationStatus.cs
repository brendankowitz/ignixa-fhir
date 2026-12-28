// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>The FHIR R4 <c>Observation.status</c> codes the engine writes; also an index into an emitter's status segments.</summary>
internal enum ObservationStatus
{
    /// <summary>A complete result: <c>final</c>.</summary>
    Final,

    /// <summary>A result changed after it was final: <c>corrected</c>.</summary>
    Corrected,

    /// <summary>A measurement that was not performed: <c>cancelled</c>.</summary>
    Cancelled,
}
