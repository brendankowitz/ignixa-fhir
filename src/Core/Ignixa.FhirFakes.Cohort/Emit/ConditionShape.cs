// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// The per-run constants of one condition kind: its profile, identifier system and diagnosis code system. The
/// condition-category system is fixed in the emitter.
/// </summary>
internal sealed record ConditionShape(string Profile, string IdentifierSystem, string CodeSystem);
