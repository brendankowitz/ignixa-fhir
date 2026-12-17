// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-run constants of the microbiology kinds: one profile per kind, which also tells apart the observation kinds,
/// and the identifier systems of specimens (accession numbers) and of the three observation kinds. The code systems they
/// write (HL7 v2 specimen types, LOINC, SNOMED CT, HL7 observation interpretation) live in the emitters.
/// </summary>
internal sealed record MicrobiologyShape(
    string SpecimenProfile,
    string TestProfile,
    string OrganismProfile,
    string SusceptibilityProfile,
    string SpecimenIdentifierSystem,
    string ObservationIdentifierSystem);
