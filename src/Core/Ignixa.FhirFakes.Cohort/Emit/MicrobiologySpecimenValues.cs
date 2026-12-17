// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one microbiology specimen. <see cref="TypeCode"/> is a code of the HL7 v2 specimen type table
/// (<c>v2-0487</c>); <see cref="CollectedEpoch"/> is Unix seconds, written as a US-Eastern local dateTime.
/// </summary>
internal readonly record struct MicrobiologySpecimenValues(
    string Id,
    string IdentifierValue,
    string TypeCode,
    string TypeDisplay,
    string PatientId,
    long CollectedEpoch);
