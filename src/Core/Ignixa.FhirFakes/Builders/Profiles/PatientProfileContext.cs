// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Builders.Profiles;

/// <summary>
/// What a profile sees when it adds its own elements to a built patient (see
/// <see cref="IPatientProfile.ApplyElements"/>). Created by the patient builder.
/// </summary>
/// <remarks>
/// Use it only during <see cref="IPatientProfile.ApplyElements"/>: its randomizer belongs to the builder, so keeping it
/// and drawing later would shift the builder's subsequent values, and it is not safe to share across threads.
/// </remarks>
public sealed class PatientProfileContext
{
    internal PatientProfileContext(IReadOnlyDictionary<string, object> attributes, Bogus.Randomizer randomizer, DateTimeOffset now)
    {
        Attributes = attributes;
        Randomizer = randomizer;
        Now = now;
    }

    /// <summary>The profile attributes sampled or set on the builder.</summary>
    public IReadOnlyDictionary<string, object> Attributes { get; }

    /// <summary>
    /// The builder's randomizer, seeded when the builder is seeded. Profiles draw from it last, after every other value
    /// of the patient, so their draws never shift those values.
    /// </summary>
    public Bogus.Randomizer Randomizer { get; }

    /// <summary>The builder's current time, from its clock.</summary>
    public DateTimeOffset Now { get; }
}
