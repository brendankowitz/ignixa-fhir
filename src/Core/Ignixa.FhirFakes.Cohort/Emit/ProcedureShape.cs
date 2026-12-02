// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-run constants of one procedure kind: its profile, identifier system and procedure code system
/// (ICD-10-PCS for coded hospital procedures, SNOMED CT for ED and ICU procedure events).
/// </summary>
internal sealed record ProcedureShape(string Profile, string IdentifierSystem, string CodeSystem);
