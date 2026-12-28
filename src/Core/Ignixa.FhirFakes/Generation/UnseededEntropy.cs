// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;
using Bogus;

namespace Ignixa.FhirFakes.Generation;

/// <summary>
/// The library's only source of intentionally unseeded entropy. Standalone builders, the parameterless NPI and tax-id
/// helpers of <c>OrganizationState</c> and <c>PractitionerState</c>, and the unseeded
/// <see cref="SchemaBasedFhirResourceFaker"/> use it so independent builds never collide; everything reachable from
/// a seeded run (scenarios, populations, lifecycles, workflows) must use <see cref="GenerationEntropy"/> instead.
/// <c>NondeterminismGuardTests</c> fails if any other file uses an unseeded API.
/// </summary>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Random is used for test data generation only")]
internal static class UnseededEntropy
{
    /// <summary>
    /// Returns a fresh random resource id.
    /// </summary>
    public static string NewId() => Guid.NewGuid().ToString();

    /// <summary>
    /// Returns a fresh random seed.
    /// </summary>
    public static int NewSeed() => Random.Shared.Next();

    /// <summary>
    /// Creates a randomly seeded <see cref="Faker"/> whose relative date helpers are anchored to <paramref name="clock"/>.
    /// </summary>
    public static Faker CreateFaker(TimeProvider clock) => GenerationEntropy.CreateFaker(NewSeed(), clock);
}
