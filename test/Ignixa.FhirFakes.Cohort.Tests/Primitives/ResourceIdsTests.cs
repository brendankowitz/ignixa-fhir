// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Primitives;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Primitives;

/// <summary>
/// The cohort's id domains. The id format, distinctness and input sensitivity belong to
/// <c>DeterministicIds</c> and are tested in Ignixa.FhirFakes.Tests.
/// </summary>
public class ResourceIdsTests
{
    [Fact]
    public void GivenSameLocalKey_WhenDifferentKinds_ThenDifferentIds() =>
        ResourceIds.Derive(42, ResourceKind.Patient, 0, "x").ShouldNotBe(ResourceIds.Derive(42, ResourceKind.HospitalEncounter, 0, "x"));

    [Fact]
    public void GivenSameInputs_WhenDeriveVersusDeriveReference_ThenDifferentIds() =>
        ResourceIds.Derive(42, ResourceKind.Patient, 0, "x").ShouldNotBe(ResourceIds.DeriveReference(42, ResourceKind.Patient, 0, "x"));
}