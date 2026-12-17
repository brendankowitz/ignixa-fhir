// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Primitives;

/// <summary>
/// Addresses one random draw. Draws are stateless: the same key always yields the same value, so a
/// patient's output never depends on which other patients, providers or draws ran before it.
/// </summary>
/// <param name="Seed">The run seed.</param>
/// <param name="Patient">The patient index, or a facility index for reference data.</param>
/// <param name="Provider">The drawing provider, one of <see cref="ProviderIds"/>.</param>
/// <param name="Scope">Provider-chosen scope within the patient, e.g. an encounter ordinal or a hashed name.</param>
/// <param name="Slot">The draw ordinal within the scope.</param>
internal readonly record struct RngKey(ulong Seed, long Patient, int Provider, ulong Scope, ulong Slot);
