// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.Specification.Extensions;

namespace Ignixa.Specification.Tests;

public class CoreResourceTypesTests
{
    public static TheoryData<FhirVersion, int, int> ResourceTypeCounts => new()
    {
        { FhirVersion.Stu3, 119, 117 },
        { FhirVersion.R4, 148, 146 },
        { FhirVersion.R4B, 143, 141 },
        { FhirVersion.R5, 160, 158 },
        { FhirVersion.R6, 163, 161 },
    };

    public static TheoryData<FhirVersion> SupportedVersions =>
        new(FhirVersion.Stu3, FhirVersion.R4, FhirVersion.R4B, FhirVersion.R5, FhirVersion.R6);

    [Theory]
    [MemberData(nameof(ResourceTypeCounts))]
    public void GivenVersion_WhenGettingResourceTypes_ThenCountsMatchTheSpecification(FhirVersion version, int known, int concrete)
    {
        CoreResourceTypes.GetKnownResourceTypes(version).Count.ShouldBe(known);
        CoreResourceTypes.GetKnownResourceTypes(version, ignoreCase: true).Count.ShouldBe(known);
        CoreResourceTypes.GetConcreteResourceTypes(version).Count.ShouldBe(concrete);
        CoreResourceTypes.GetConcreteResourceTypes(version, ignoreCase: true).Count.ShouldBe(concrete);
    }

    [Theory]
    [MemberData(nameof(SupportedVersions))]
    public void GivenVersion_WhenComparedWithSchemaTypeTable_ThenEveryKnownNameIsAResourceAndOnlyConcreteOnesAreNotAbstract(FhirVersion version)
    {
        var schema = version.GetSchemaProvider();
        var known = CoreResourceTypes.GetKnownResourceTypes(version);

        foreach (var name in known)
        {
            var info = schema.GetTypeDefinition(name)!.Info;
            info.Name.ShouldBe(name);
            info.IsResource.ShouldBeTrue(name);
            CoreResourceTypes.IsConcreteResourceType(version, name).ShouldBe(!info.IsAbstract, name);
        }
    }

    [Theory]
    [MemberData(nameof(SupportedVersions))]
    public void GivenAbstractResourceType_WhenChecking_ThenItIsKnownButNotConcrete(FhirVersion version)
    {
        foreach (var name in new[] { "Resource", "DomainResource" })
        {
            CoreResourceTypes.IsKnownResourceType(version, name).ShouldBeTrue(name);
            CoreResourceTypes.IsKnownResourceType(version, name.AsSpan()).ShouldBeTrue(name);
            CoreResourceTypes.IsConcreteResourceType(version, name).ShouldBeFalse(name);
            CoreResourceTypes.IsConcreteResourceType(version, name.AsSpan()).ShouldBeFalse(name);
        }
    }

    [Theory]
    [MemberData(nameof(SupportedVersions))]
    public void GivenConcreteResourceType_WhenChecking_ThenItIsKnownAndConcrete(FhirVersion version)
    {
        CoreResourceTypes.IsKnownResourceType(version, "Patient").ShouldBeTrue();
        CoreResourceTypes.IsKnownResourceType(version, "Patient".AsSpan()).ShouldBeTrue();
        CoreResourceTypes.IsConcreteResourceType(version, "Patient").ShouldBeTrue();
        CoreResourceTypes.IsConcreteResourceType(version, "Patient".AsSpan()).ShouldBeTrue();
    }

    [Theory]
    [InlineData("patient")]
    [InlineData("PATIENT")]
    public void GivenDifferentlyCasedName_WhenChecking_ThenOnlyIgnoreCaseMatches(string name)
    {
        CoreResourceTypes.IsKnownResourceType(FhirVersion.R4, name).ShouldBeFalse();
        CoreResourceTypes.IsKnownResourceType(FhirVersion.R4, name.AsSpan()).ShouldBeFalse();
        CoreResourceTypes.IsConcreteResourceType(FhirVersion.R4, name).ShouldBeFalse();
        CoreResourceTypes.IsConcreteResourceType(FhirVersion.R4, name.AsSpan()).ShouldBeFalse();

        CoreResourceTypes.IsKnownResourceType(FhirVersion.R4, name, ignoreCase: true).ShouldBeTrue();
        CoreResourceTypes.IsKnownResourceType(FhirVersion.R4, name.AsSpan(), ignoreCase: true).ShouldBeTrue();
        CoreResourceTypes.IsConcreteResourceType(FhirVersion.R4, name, ignoreCase: true).ShouldBeTrue();
        CoreResourceTypes.IsConcreteResourceType(FhirVersion.R4, name.AsSpan(), ignoreCase: true).ShouldBeTrue();
    }

    [Fact]
    public void GivenIgnoreCaseSet_WhenCheckingContains_ThenComparesCaseInsensitively()
    {
        CoreResourceTypes.GetKnownResourceTypes(FhirVersion.R4, ignoreCase: true).Contains("domainresource").ShouldBeTrue();
        CoreResourceTypes.GetKnownResourceTypes(FhirVersion.R4).Contains("domainresource").ShouldBeFalse();
        CoreResourceTypes.GetConcreteResourceTypes(FhirVersion.R4, ignoreCase: true).Contains("observation").ShouldBeTrue();
        CoreResourceTypes.GetConcreteResourceTypes(FhirVersion.R4).Contains("observation").ShouldBeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Patient ")]
    [InlineData("Patient.name")]
    [InlineData("Patient/123")]
    [InlineData("HumanName")]
    [InlineData("string")]
    [InlineData("Coding")]
    [InlineData("Element")]
    public void GivenNonResourceName_WhenChecking_ThenReturnsFalse(string? name)
    {
        foreach (var ignoreCase in new[] { false, true })
        {
            CoreResourceTypes.IsKnownResourceType(FhirVersion.R5, name, ignoreCase).ShouldBeFalse();
            CoreResourceTypes.IsKnownResourceType(FhirVersion.R5, name.AsSpan(), ignoreCase).ShouldBeFalse();
            CoreResourceTypes.IsConcreteResourceType(FhirVersion.R5, name, ignoreCase).ShouldBeFalse();
            CoreResourceTypes.IsConcreteResourceType(FhirVersion.R5, name.AsSpan(), ignoreCase).ShouldBeFalse();
        }
    }

    [Fact]
    public void GivenResourceAddedInLaterVersion_WhenCheckingEarlierVersion_ThenReturnsFalse()
    {
        CoreResourceTypes.IsKnownResourceType(FhirVersion.R5, "ActorDefinition").ShouldBeTrue();
        CoreResourceTypes.IsKnownResourceType(FhirVersion.R4, "ActorDefinition").ShouldBeFalse();
    }

    [Fact]
    public void GivenUnsupportedVersion_WhenChecking_ThenThrowsNotSupported()
    {
        Should.Throw<NotSupportedException>(() => CoreResourceTypes.IsKnownResourceType(FhirVersion.Unspecified, "Patient"));
        Should.Throw<NotSupportedException>(() => CoreResourceTypes.IsKnownResourceType(FhirVersion.Unspecified, "Patient".AsSpan()));
        Should.Throw<NotSupportedException>(() => CoreResourceTypes.IsConcreteResourceType(FhirVersion.Unspecified, "Patient"));
        Should.Throw<NotSupportedException>(() => CoreResourceTypes.IsConcreteResourceType(FhirVersion.Unspecified, "Patient".AsSpan()));
        Should.Throw<NotSupportedException>(() => CoreResourceTypes.GetKnownResourceTypes(FhirVersion.Unspecified));
        Should.Throw<NotSupportedException>(() => CoreResourceTypes.GetConcreteResourceTypes(FhirVersion.Unspecified));
    }
}
