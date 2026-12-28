// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one microbiology observation (a culture, a grown organism or a susceptibility). <see cref="Code"/>
/// is LOINC; <see cref="EffectiveEpoch"/> (when the specimen was collected) and <see cref="IssuedEpoch"/> (when the result was
/// reported) are Unix seconds, written as US-Eastern local times. Exactly one of
/// <see cref="Value"/> (a SNOMED CT coding, written as <c>valueCodeableConcept</c>) and <see cref="Interpretation"/> (an
/// HL7 observation interpretation coding) is set. <see cref="DerivedFromId"/> is the Observation this one derives
/// from, or <see langword="null"/> for a culture; <see cref="MemberIds"/> the Observations grouped under this one as
/// <c>hasMember</c> (a culture's organisms, an organism's susceptibilities), null or empty for none. <see cref="Mic"/>, beside
/// an <see cref="Interpretation"/> only, is the minimum inhibitory concentration written as <c>valueQuantity</c>.
/// <see cref="Corrected"/> writes status <c>corrected</c> instead of <c>final</c>, and <see cref="Narrative"/> adds the
/// boilerplate narrative. <see cref="System"/> is the code's catalog entry's code system, null for LOINC.
/// </summary>
internal readonly record struct MicrobiologyObservationValues(
    string Id,
    string IdentifierValue,
    string Code,
    string Display,
    string PatientId,
    string EncounterId,
    long EffectiveEpoch,
    long IssuedEpoch,
    CodedValue? Value,
    CodedValue? Interpretation,
    string SpecimenId,
    string? DerivedFromId,
    bool Corrected = false,
    bool Narrative = false,
    string? System = null,
    IReadOnlyList<string>? MemberIds = null,
    MicQuantity? Mic = null);
