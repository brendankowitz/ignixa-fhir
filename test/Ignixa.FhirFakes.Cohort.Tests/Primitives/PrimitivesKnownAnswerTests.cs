// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Primitives;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Primitives;

/// <summary>
/// Known-answer id vectors recorded from the first implementation and frozen: a change here changes output bytes and
/// needs an engine version bump. The hash and draw vectors they rest on are pinned in Ignixa.FhirFakes.Tests.
/// </summary>
public class PrimitivesKnownAnswerTests
{
    [Fact]
    public void GivenPatientZeroKeyP_WhenDerive_ThenFrozenId() => ResourceIds.Derive(42, ResourceKind.Patient, 0, "p").ShouldBe("e969a3b0-e8c4-8a41-aae6-043831f8d0ee");

    [Fact]
    public void GivenLocationWard_WhenDeriveReference_ThenFrozenId() =>
        ResourceIds.DeriveReference(42, ResourceKind.Location, 0, "ward-1").ShouldBe("7657c0fd-0bee-8c6d-b017-ec417979f776");
}
