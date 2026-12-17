// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-run constants of encounters: the identifier system and the code systems of the
/// optional codings, which FHIR binds only by example. The profile varies by encounter kind and is
/// a per-row value; the v3-ActCode class system is fixed in the emitter.
/// </summary>
internal sealed record EncounterShape(
    string IdentifierSystem,
    string TypeSystem,
    string ServiceTypeSystem,
    string PrioritySystem,
    string AdmitSourceSystem,
    string DischargeDispositionSystem);
