// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-run constants of patients: canonicals that are the same for every row. The US Core
/// race, ethnicity and birth-sex extensions, the OMB code system, v3-MaritalStatus and BCP 47 are fixed by
/// their specifications and live in the emitter.
/// </summary>
internal sealed record PatientShape(
    string Profile,
    string IdentifierSystem);
