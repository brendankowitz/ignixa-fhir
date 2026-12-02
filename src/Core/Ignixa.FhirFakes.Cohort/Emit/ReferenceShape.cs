// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-run constants of the facility-scoped reference kinds: canonicals that are the same for every row.
/// Code systems fixed by their specifications (organization-type, v3-RoleCode, location-physical-type, RxNorm)
/// live in the emitters.
/// </summary>
internal sealed record ReferenceShape(
    string OrganizationProfile,
    string OrganizationIdentifierSystem,
    string LocationProfile,
    string LocationIdentifierSystem,
    string MedicationProfile,
    string CompoundMedicationProfile,
    string MedicationIdentifierSystem);
