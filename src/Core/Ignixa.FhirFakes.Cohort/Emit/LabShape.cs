// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-run constants of lab specimens and lab observations: canonicals that are the same for
/// every row. HL7 terminology systems (observation category, interpretation) are fixed in the
/// emitters and are not part of the shape.
/// </summary>
internal sealed record LabShape(
    string SpecimenProfile,
    string SpecimenIdentifierSystem,
    string SpecimenTypeSystem,
    string ObservationProfile,
    string ObservationIdentifierSystem,
    string ObservationCodeSystem);
