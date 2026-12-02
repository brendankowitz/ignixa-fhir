// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.RegularExpressions;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Primitives;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Primitives;

public class ResourceIdsTests
{
    private const string UuidV8Pattern = "^[0-9a-f]{8}-[0-9a-f]{4}-8[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$";

    [Fact]
    public void GivenId_WhenDerived_ThenUuidV8() => ResourceIds.Derive(42, ResourceKind.Patient, 0, "p").ShouldMatch(UuidV8Pattern);

    [Fact]
    public void GivenReferenceId_WhenDerived_ThenUuidV8() =>
        ResourceIds.DeriveReference(42, ResourceKind.Location, 0, "ward-1").ShouldMatch(UuidV8Pattern);

    [Fact]
    public void GivenManyIds_WhenDerived_ThenAllUuidV8AndDistinct()
    {
        // Act
        string[] ids = [.. Enumerable.Range(0, 5_000).Select(i => ResourceIds.Derive(7, ResourceKind.LabObservation, i % 50, $"lab-{i}"))];

        // Assert
        ids.ShouldAllBe(id => Regex.IsMatch(id, UuidV8Pattern));
        ids.Distinct().Count().ShouldBe(ids.Length);
    }

    [Fact]
    public void GivenSameInputs_WhenDerivedTwice_ThenEqual() =>
        ResourceIds.Derive(42, ResourceKind.Patient, 3, "p").ShouldBe(ResourceIds.Derive(42, ResourceKind.Patient, 3, "p"));

    [Fact]
    public void GivenSameLocalKey_WhenDifferentKinds_ThenDifferentIds() =>
        ResourceIds.Derive(42, ResourceKind.Patient, 0, "x").ShouldNotBe(ResourceIds.Derive(42, ResourceKind.HospitalEncounter, 0, "x"));

    [Fact]
    public void GivenSameInputs_WhenDeriveVersusDeriveReference_ThenDifferentIds() =>
        ResourceIds.Derive(42, ResourceKind.Patient, 0, "x").ShouldNotBe(ResourceIds.DeriveReference(42, ResourceKind.Patient, 0, "x"));

    [Fact]
    public void GivenDifferentSeedPatientOrKey_WhenDerived_ThenDifferentIds()
    {
        // Arrange
        string baseline = ResourceIds.Derive(42, ResourceKind.Patient, 0, "x");

        // Act & Assert
        ResourceIds.Derive(43, ResourceKind.Patient, 0, "x").ShouldNotBe(baseline);
        ResourceIds.Derive(42, ResourceKind.Patient, 1, "x").ShouldNotBe(baseline);
        ResourceIds.Derive(42, ResourceKind.Patient, 0, "y").ShouldNotBe(baseline);
    }
}
