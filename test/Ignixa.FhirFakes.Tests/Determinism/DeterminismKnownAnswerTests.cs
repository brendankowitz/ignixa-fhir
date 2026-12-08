// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.Determinism;

/// <summary>
/// Known-answer vectors recorded from the first implementation and frozen: generated ids and draws derive from these
/// functions, so a change here changes generated output and is a breaking change.
/// </summary>
public class DeterminismKnownAnswerTests
{
    [Fact]
    public void GivenAcuteCareSeed42_WhenHash64_ThenFrozenValue() => StableHash.Hash64("acute-care"u8, 42).ShouldBe(0x16F4DB34D4C2FA72UL);

    [Fact]
    public void GivenEmptyInputSeedZero_WhenHash128_ThenFrozenValue() =>
        StableHash.Hash128([], 0).ShouldBe(new UInt128(0x15EE0A8302DD8983UL, 0x72A629D52F9D2661UL));

    [Fact]
    public void GivenFixedKey_WhenNextUInt64_ThenFrozenValue() => KeyedRandom.NextUInt64(new DrawKey(42, 7, 5, 1, 2)).ShouldBe(0x9946BD9C30C1A5EBUL);

    // Deliberately the cohort's patient-domain vector (ResourceIds' PatientDomain tag and ResourceKind.Patient = 4): the
    // cohort's PrimitivesKnownAnswerTests pins the same id through ResourceIds.Derive, so the two stay in step.
    [Fact]
    public void GivenFixedInputs_WhenDerive_ThenFrozenId() =>
        DeterministicIds.Derive(42, 0x636F686F72746964UL, 4, 0, "p").ShouldBe("e969a3b0-e8c4-8a41-aae6-043831f8d0ee");
}
