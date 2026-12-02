// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one finished encounter. <see cref="ClassCode"/> is the v3-ActCode
/// <c>IMP</c>, <c>EMER</c> or <c>ACUTE</c>; <see cref="Profile"/> is the canonical of the encounter's
/// kind. <see cref="PeriodStart"/> and <see cref="PeriodEnd"/> are Unix seconds, written as
/// US-Eastern local dateTimes, with the end not before the start. <see cref="IdentifierAssignerId"/> is the
/// Organization that assigned the identifier. The optional codings are in the
/// matching <see cref="EncounterShape"/> systems; <see cref="Locations"/> is the location history in
/// order (at least one entry when set); <see cref="ServiceProviderId"/> is an Organization and
/// <see cref="PartOfId"/> the Encounter this one is part of. Every nullable value is omitted from the
/// output when null.
/// </summary>
internal readonly record struct EncounterValues(
    string Id,
    string IdentifierValue,
    string? IdentifierAssignerId,
    string ClassCode,
    string Profile,
    string PatientId,
    long PeriodStart,
    long PeriodEnd,
    CodedValue? Type,
    CodedValue? ServiceType,
    CodedValue? Priority,
    CodedValue? AdmitSource,
    CodedValue? DischargeDisposition,
    IReadOnlyList<EncounterLocation>? Locations,
    string? ServiceProviderId,
    string? PartOfId);
