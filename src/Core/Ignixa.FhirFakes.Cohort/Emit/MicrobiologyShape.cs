// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-run constants of the microbiology kinds: one profile per kind, which also tells apart the observation kinds,
/// the identifier systems of specimens (accession numbers) and of the three observation kinds, and the specimen type code
/// system. The code systems the observations write (LOINC, SNOMED CT, HL7 observation interpretation) live in their emitter.
/// </summary>
internal sealed record MicrobiologyShape(
    string SpecimenProfile,
    string TestProfile,
    string OrganismProfile,
    string SusceptibilityProfile,
    string SpecimenIdentifierSystem,
    string SpecimenTypeSystem,
    string ObservationIdentifierSystem);
