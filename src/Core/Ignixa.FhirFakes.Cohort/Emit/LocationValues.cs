// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one Location. <see cref="TypeCode"/> and <see cref="TypeDisplay"/> are a v3-RoleCode
/// service delivery location type, set together or both null; the physical type is a location-physical-type code
/// with its display. <see cref="PartOfId"/> is the containing Location, null for a top-level one. Every nullable
/// field is omitted from the output when null.
/// </summary>
internal readonly record struct LocationValues(
    string Id,
    string IdentifierValue,
    string Name,
    string? TypeCode,
    string? TypeDisplay,
    string PhysicalTypeCode,
    string PhysicalTypeDisplay,
    string ManagingOrganizationId,
    string? PartOfId);
