// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Primitives;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Primitives;

/// <summary>
/// Known-answer vectors recorded from the first implementation and frozen: generated ids and draws
/// derive from these functions, so a change here changes output bytes and needs an engine version bump.
/// </summary>
public class PrimitivesKnownAnswerTests
{
    [Fact]
    public void GivenAcuteCareSeed42_WhenHash64_ThenFrozenValue() => StableHash.Hash64("acute-care"u8, 42).ShouldBe(0x16F4DB34D4C2FA72UL);

    [Fact]
    public void GivenEmptyInputSeedZero_WhenHash128_ThenFrozenValue() =>
        StableHash.Hash128([], 0).ShouldBe(new UInt128(0x15EE0A8302DD8983UL, 0x72A629D52F9D2661UL));

    [Fact]
    public void GivenPatientZeroKeyP_WhenDerive_ThenFrozenId() => DeterministicIds.Derive(42, ResourceKind.Patient, 0, "p").ShouldBe("e969a3b0-e8c4-8a41-aae6-043831f8d0ee");

    [Fact]
    public void GivenFixedKey_WhenNextUInt64_ThenFrozenValue() => CounterRng.NextUInt64(new RngKey(42, 7, 5, 1, 2)).ShouldBe(0x9946BD9C30C1A5EBUL);

    [Fact]
    public void GivenLocationWard_WhenDeriveReference_ThenFrozenId() =>
        DeterministicIds.DeriveReference(42, ResourceKind.Location, 0, "ward-1").ShouldBe("7657c0fd-0bee-8c6d-b017-ec417979f776");
}
