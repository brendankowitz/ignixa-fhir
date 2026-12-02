// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one completed procedure. Times are Unix seconds, written as US-Eastern local dateTimes at
/// <see cref="PerformedPrecision"/>: <see cref="PerformedStart"/> alone is written as <c>performedDateTime</c>; with
/// <see cref="PerformedEnd"/> (not before the start) the two are written as <c>performedPeriod</c>. A period is written
/// at one precision, so its start never reads as later than its end. <see cref="Category"/> and <see cref="BodySite"/>, each
/// one SNOMED CT coding, are written as <c>category</c> and <c>bodySite[0]</c> when set. <see cref="System"/> is the code's
/// catalog entry's code system, null for the kind's standard one.
/// </summary>
internal readonly record struct ProcedureValues(
    string Id,
    string IdentifierValue,
    string Code,
    string Display,
    string PatientId,
    string EncounterId,
    long PerformedStart,
    long? PerformedEnd,
    CodeForm CodeForm = CodeForm.Standard,
    TimePrecision PerformedPrecision = TimePrecision.Second,
    string? System = null,
    CodedValue? Category = null,
    CodedValue? BodySite = null);
