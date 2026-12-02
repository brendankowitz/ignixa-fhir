// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Builders.Profiles;

/// <summary>
/// What a profile sees when it adds its own elements to a built patient (see
/// <see cref="IPatientProfile.ApplyElements"/>).
/// </summary>
/// <param name="Attributes">The profile attributes sampled or set on the builder.</param>
/// <param name="Randomizer">The builder's randomizer; seeded when the builder is seeded.</param>
/// <param name="Now">The builder's current time, from its clock.</param>
public sealed record PatientProfileContext(IReadOnlyDictionary<string, object> Attributes, Bogus.Randomizer Randomizer, DateTimeOffset Now);
