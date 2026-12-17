// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-row values of one facility Organization.
/// </summary>
internal readonly record struct OrganizationValues(
    string Id,
    string IdentifierValue,
    string Name);
