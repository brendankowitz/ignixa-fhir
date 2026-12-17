// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one patient. <see cref="FamilyName"/> is the family name of the patient's one official name.
/// <see cref="Gender"/> is an administrative-gender code
/// (<c>male</c>, <c>female</c>, <c>other</c>, <c>unknown</c>). <see cref="BirthDate"/> and
/// <see cref="DeceasedEpoch"/> are Unix seconds: the birth date is written as the US-Eastern local
/// date of that instant, the death as a US-Eastern local dateTime. Race and ethnicity are OMB
/// category codes with their displays, each pair set together or both null. <see cref="BirthSex"/> is a US Core birth
/// sex code (<c>F</c>, <c>M</c>, <c>UNK</c>).
/// <see cref="MaritalStatus"/> is a v3-MaritalStatus coding and <see cref="Language"/> a BCP 47 tag, each with its display.
/// Every nullable field is omitted from the output when null.
/// </summary>
internal readonly record struct PatientValues(
    string Id,
    string IdentifierValue,
    string FamilyName,
    string Gender,
    long BirthDate,
    long? DeceasedEpoch,
    string ManagingOrganizationId,
    string? RaceCode,
    string? RaceDisplay,
    string? EthnicityCode,
    string? EthnicityDisplay,
    string? BirthSex,
    CodedValue? MaritalStatus,
    CodedValue? Language);
