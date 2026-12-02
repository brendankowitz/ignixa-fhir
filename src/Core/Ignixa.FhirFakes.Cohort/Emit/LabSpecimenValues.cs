// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one lab specimen. <see cref="TypeCode"/> is a code in
/// <see cref="LabShape.SpecimenTypeSystem"/>; <see cref="CollectedEpoch"/> is Unix seconds, written
/// as a US-Eastern local dateTime at <see cref="CollectedPrecision"/>.
/// </summary>
internal readonly record struct LabSpecimenValues(
    string Id,
    string IdentifierValue,
    string TypeCode,
    string TypeDisplay,
    string PatientId,
    long CollectedEpoch,
    TimePrecision CollectedPrecision = TimePrecision.Second);
