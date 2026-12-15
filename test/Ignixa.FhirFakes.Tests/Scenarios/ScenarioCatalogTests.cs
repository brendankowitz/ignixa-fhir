// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Reflection;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.Specification.Generated;
using Shouldly;
using Ignixa.Serialization.TestSupport;

namespace Ignixa.FhirFakes.Tests.Scenarios;

/// <summary>
/// Groups every test class that registers assemblies with <see cref="ScenarioCatalog"/>,
/// <see cref="Ignixa.FhirFakes.Workflow.WorkflowScenarioCatalog"/>, or
/// <see cref="Ignixa.FhirFakes.Scenarios.States.ObservationStateCatalog"/> (each of these catalogs'
/// registered-assemblies set is static/process-lifetime with no unregister), plus every test class
/// that reads one of those catalogs unfiltered by assembly. Without this, xUnit's default concurrent
/// test-class execution could let a registration made by one test class leak into an unfiltered read
/// in another, causing confusing, run-order-dependent failures.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class CatalogRegistrationGroup
{
    public const string Name = "CatalogRegistration";
}

[Collection(CatalogRegistrationGroup.Name)]
public class ScenarioCatalogTests
{
    [Fact]
    public void GivenScenarioCatalog_WhenGettingAll_ThenReturnsKnownScenarios()
    {
        var ids = ScenarioCatalog.GetAll().Select(s => s.Id).ToList();

        ids.ShouldContain("DiabeticPatient");
        ids.ShouldContain("AsthmaticChild");
        ids.ShouldContain("PediatricEarInfection");
    }

    [Fact]
    public void GivenValidScenarioId_WhenFinding_ThenReturnsScenario()
    {
        var scenario = ScenarioCatalog.Find("DiabeticPatient");

        scenario.ShouldNotBeNull();
        scenario!.Id.ShouldBe("DiabeticPatient");
    }

    [Fact]
    public void GivenDifferentCasing_WhenFinding_ThenStillMatches()
    {
        var scenario = ScenarioCatalog.Find("diabeticpatient");

        scenario.ShouldNotBeNull();
    }

    [Fact]
    public void GivenUnknownScenarioId_WhenFinding_ThenReturnsNull()
    {
        var scenario = ScenarioCatalog.Find("NotAScenario");

        scenario.ShouldBeNull();
    }

    [Fact]
    public void GivenUnannotatedScenario_WhenFinding_ThenTitleFallsBackToHumanizedId()
    {
        // GetComprehensiveScreeningVisit is NOT annotated (outside the scope of the 14 screenshot-mapped scenarios).
        // It will fall back to humanized id for Title and null for Category.
        var scenario = ScenarioCatalog.Find("ComprehensiveScreeningVisit")!;

        scenario.Title.ShouldBe("Comprehensive Screening Visit");
        scenario.Category.ShouldBeNull();
    }

    [Fact]
    public void GivenAnnotatedScenario_WhenFindingDiabeticPatient_ThenHasExpectedMetadata()
    {
        var scenario = ScenarioCatalog.Find("DiabeticPatient")!;

        scenario.Category.ShouldBe("Chronic");
        scenario.Title.ShouldBe("Type 2 Diabetes");
        var age = scenario.Parameters.Single(p => p.Name == "age");
        age.Min.ShouldBe(18);
        age.Max.ShouldBe(90);
    }

    [Fact]
    public void GivenValidScenario_WhenInvoking_ThenReturnsContextWithPatient()
    {
        var schemaProvider = new R4CoreSchemaProvider();
        var scenario = ScenarioCatalog.Find("DiabeticPatient")!;

        var context = ScenarioCatalog.Invoke(scenario, schemaProvider);

        context.Patient.ShouldNotBeNull();
        context.AllResources.ShouldNotBeEmpty();
    }

    [Fact]
    public void GivenParameterOverride_WhenInvoking_ThenOverriddenValueChangesGeneratedPatient()
    {
        var schemaProvider = new R4CoreSchemaProvider();
        var scenario = ScenarioCatalog.Find("DiabeticPatient")!;

        var defaultContext = ScenarioCatalog.Invoke(scenario, schemaProvider);
        var overriddenContext = ScenarioCatalog.Invoke(
            scenario, schemaProvider, new Dictionary<string, object?> { ["age"] = 85 });

        var defaultBirthYear = int.Parse(defaultContext.Patient!.MutableNode()["birthDate"]!.ToString()![..4]);
        var overriddenBirthYear = int.Parse(overriddenContext.Patient!.MutableNode()["birthDate"]!.ToString()![..4]);

        overriddenBirthYear.ShouldBeLessThan(defaultBirthYear);
    }

    [Fact]
    public void GivenParameterWithNoOverrideAndNoDefault_WhenInvoking_ThenFallsBackToTypeAppropriateDefault()
    {
        var schemaProvider = new R4CoreSchemaProvider();
        var method = typeof(ScenarioCatalogTests).GetMethod(
            nameof(RequiredParamScenario), BindingFlags.NonPublic | BindingFlags.Static)!;
        var scenario = new DiscoveredScenario
        {
            Id = "RequiredParamScenario",
            Title = "RequiredParamScenario",
            Parameters = [],
            Method = method,
        };

        var context = ScenarioCatalog.Invoke(scenario, schemaProvider);

        context.GetAttribute<int>("requiredValue").ShouldBe(0);
    }

    [Fact]
    public void GivenScenarioMethodThatThrows_WhenInvoking_ThenWrapsInScenarioInvocationException()
    {
        var schemaProvider = new R4CoreSchemaProvider();
        var method = typeof(ScenarioCatalogTests).GetMethod(
            nameof(ThrowingScenario), BindingFlags.NonPublic | BindingFlags.Static)!;
        var scenario = new DiscoveredScenario
        {
            Id = "ThrowingScenario",
            Title = "ThrowingScenario",
            Parameters = [],
            Method = method,
        };

        var exception = Should.Throw<ScenarioInvocationException>(
            () => ScenarioCatalog.Invoke(scenario, schemaProvider));

        exception.InnerException.ShouldBeOfType<InvalidOperationException>();
        exception.InnerException!.Message.ShouldBe("boom");
    }

    [Fact]
    public void GivenParameterOverrideWithDifferentCasing_WhenInvoking_ThenAppliesOverride()
    {
        var schemaProvider = new R4CoreSchemaProvider();
        var method = typeof(ScenarioCatalogTests).GetMethod(
            nameof(RequiredParamScenario), BindingFlags.NonPublic | BindingFlags.Static)!;
        var scenario = new DiscoveredScenario
        {
            Id = "RequiredParamScenario",
            Title = "RequiredParamScenario",
            Parameters = [],
            Method = method,
        };

        var context = ScenarioCatalog.Invoke(
            scenario, schemaProvider, new Dictionary<string, object?> { ["REQUIREDVALUE"] = 42 });

        context.GetAttribute<int>("requiredValue").ShouldBe(42);
    }

    [Fact]
    public void GivenEnumParameterWithNoOverrideAndNoDefault_WhenInvoking_ThenFallsBackToEnumDefault()
    {
        var schemaProvider = new R4CoreSchemaProvider();
        var method = typeof(ScenarioCatalogTests).GetMethod(
            nameof(EnumParamScenario), BindingFlags.NonPublic | BindingFlags.Static)!;
        var scenario = new DiscoveredScenario
        {
            Id = "EnumParamScenario",
            Title = "EnumParamScenario",
            Parameters = [],
            Method = method,
        };

        var context = ScenarioCatalog.Invoke(scenario, schemaProvider);

        context.GetAttribute<Severity>("severity").ShouldBe(Severity.Low);
    }

    [Fact]
    public void GivenAnnotatedScenario_WhenInvoking_ThenStampsClinicalDomain()
    {
        var schemaProvider = new R4CoreSchemaProvider();
        var scenario = ScenarioCatalog.Find("DiabeticPatient")!;

        var context = ScenarioCatalog.Invoke(scenario, schemaProvider);

        context.GetAttribute<ClinicalDomain>(ScenarioCatalog.ClinicalDomainAttributeKey)
            .ShouldBe(ClinicalDomain.Endocrinology);
    }

    [Fact]
    public void GivenUnannotatedScenario_WhenInvoking_ThenDoesNotStampClinicalDomain()
    {
        var schemaProvider = new R4CoreSchemaProvider();
        var scenario = ScenarioCatalog.Find("ComprehensiveScreeningVisit")!;

        var context = ScenarioCatalog.Invoke(scenario, schemaProvider);

        context.HasAttribute(ScenarioCatalog.ClinicalDomainAttributeKey).ShouldBeFalse();
    }

    [Fact]
    public void GivenLongOverrideForIntParameter_WhenInvoking_ThenCoercesToInt()
    {
        var schemaProvider = new R4CoreSchemaProvider();
        var method = typeof(ScenarioCatalogTests).GetMethod(
            nameof(RequiredParamScenario), BindingFlags.NonPublic | BindingFlags.Static)!;
        var scenario = new DiscoveredScenario
        {
            Id = "RequiredParamScenario",
            Title = "RequiredParamScenario",
            Parameters = [],
            Method = method,
        };

        // A compatible numeric type (long here) for an int parameter is a common shape when values
        // arrive from JSON deserialization or another loosely-typed caller -- should coerce, not throw.
        var context = ScenarioCatalog.Invoke(scenario, schemaProvider, new Dictionary<string, object?> { ["requiredValue"] = 42L });

        context.GetAttribute<int>("requiredValue").ShouldBe(42);
    }

    [Fact]
    public void GivenStringOverrideForIntParameter_WhenInvoking_ThenThrowsArgumentException()
    {
        var schemaProvider = new R4CoreSchemaProvider();
        var method = typeof(ScenarioCatalogTests).GetMethod(
            nameof(RequiredParamScenario), BindingFlags.NonPublic | BindingFlags.Static)!;
        var scenario = new DiscoveredScenario
        {
            Id = "RequiredParamScenario",
            Title = "RequiredParamScenario",
            Parameters = [],
            Method = method,
        };

        var exception = Should.Throw<ArgumentException>(
            () => ScenarioCatalog.Invoke(scenario, schemaProvider, new Dictionary<string, object?> { ["requiredValue"] = "notanint" }));

        exception.Message.ShouldContain("RequiredParamScenario");
        exception.Message.ShouldContain("requiredValue");
    }

    [Fact]
    public void GivenNullOverrideForNonNullableIntParameter_WhenInvoking_ThenThrowsArgumentException()
    {
        var schemaProvider = new R4CoreSchemaProvider();
        var method = typeof(ScenarioCatalogTests).GetMethod(
            nameof(RequiredParamScenario), BindingFlags.NonPublic | BindingFlags.Static)!;
        var scenario = new DiscoveredScenario
        {
            Id = "RequiredParamScenario",
            Title = "RequiredParamScenario",
            Parameters = [],
            Method = method,
        };

        var exception = Should.Throw<ArgumentException>(
            () => ScenarioCatalog.Invoke(scenario, schemaProvider, new Dictionary<string, object?> { ["requiredValue"] = null }));

        exception.Message.ShouldContain("RequiredParamScenario");
        exception.Message.ShouldContain("requiredValue");
    }

    private static ScenarioContext RequiredParamScenario(IFhirSchemaProvider schemaProvider, int requiredValue)
    {
        var context = new ScenarioContext();
        context.SetAttribute("requiredValue", requiredValue);
        return context;
    }

    private static ScenarioContext EnumParamScenario(IFhirSchemaProvider schemaProvider, Severity severity)
    {
        var context = new ScenarioContext();
        context.SetAttribute("severity", severity);
        return context;
    }

    private enum Severity
    {
        Low = 0,
        High = 1,
    }

    private static ScenarioContext ThrowingScenario(IFhirSchemaProvider schemaProvider) =>
        throw new InvalidOperationException("boom");

    private static ScenarioContext NullReturningScenario(IFhirSchemaProvider schemaProvider) => null!;

    [Fact]
    public void GivenScenarioMethodThatReturnsNull_WhenInvoking_ThenThrowsScenarioInvocationExceptionNamingTheScenario()
    {
        // Arrange
        var method = typeof(ScenarioCatalogTests).GetMethod(
            nameof(NullReturningScenario), BindingFlags.NonPublic | BindingFlags.Static)!;
        var scenario = new DiscoveredScenario
        {
            Id = "NullReturningScenario",
            Title = "NullReturningScenario",
            Parameters = [],
            Method = method,
        };

        // Act
        var exception = Should.Throw<ScenarioInvocationException>(
            () => ScenarioCatalog.Invoke(scenario, new R4CoreSchemaProvider()));

        // Assert
        exception.Message.ShouldContain("NullReturningScenario");
    }

    [Fact]
    public void GivenAssembliesRegisteredOutOfOrderAndTwice_WhenSnapshotTaken_ThenSeedComesFirstThenRegistrationOrder()
    {
        // Arrange
        Assembly seed = typeof(ScenarioCatalog).Assembly;
        Assembly first = typeof(ScenarioCatalogTests).Assembly;
        Assembly second = typeof(Shouldly.Should).Assembly;
        var registry = new AssemblyRegistry(seed);

        // Act
        registry.Register(first);
        registry.Register(second);
        registry.Register(seed);
        registry.Register(first);

        // Assert
        registry.Snapshot().ShouldBe([seed, first, second]);
    }

    [Fact]
    public void GivenExternalAssemblyRegistered_WhenGettingAll_ThenItsScenariosAreDiscovered()
    {
        ScenarioCatalog.RegisterAssembly(typeof(ScenarioCatalogTests).Assembly);

        var found = ScenarioCatalog.Find("RegisteredTestScenario");

        found.ShouldNotBeNull();
        found.Method.Name.ShouldBe(nameof(Ignixa.FhirFakes.Tests.Scenarios.Predefined.RegisteredTestScenario.GetRegisteredTestScenario));
    }

    [Fact]
    public void GivenExternalAssemblyRegistered_WhenInvokedViaCatalog_ThenItRunsLikeAnyOtherScenario()
    {
        ScenarioCatalog.RegisterAssembly(typeof(ScenarioCatalogTests).Assembly);
        var schemaProvider = new R4CoreSchemaProvider();
        var scenario = ScenarioCatalog.Find("RegisteredTestScenario")!;

        var context = ScenarioCatalog.Invoke(scenario, schemaProvider);

        context.GetAttribute<bool>("registered").ShouldBeTrue();
    }

    [Fact]
    public void GivenAssemblyRegisteredTwice_WhenGettingAll_ThenItsScenarioAppearsOnlyOnce()
    {
        ScenarioCatalog.RegisterAssembly(typeof(ScenarioCatalogTests).Assembly);
        ScenarioCatalog.RegisterAssembly(typeof(ScenarioCatalogTests).Assembly);

        var matches = ScenarioCatalog.GetAll().Count(s => s.Id == "RegisteredTestScenario");

        matches.ShouldBe(1);
    }

    [Fact]
    public void GivenNullAssembly_WhenRegistering_ThenThrowsArgumentNullException()
    {
        Should.Throw<ArgumentNullException>(() => ScenarioCatalog.RegisterAssembly(null!));
    }

    [Fact]
    public void GivenNullId_WhenFinding_ThenThrowsArgumentNullException()
    {
        Should.Throw<ArgumentNullException>(() => ScenarioCatalog.Find(null!));
    }

    [Fact]
    public void GivenTwoFactoriesWhoseIdsDifferOnlyInCase_WhenDiscovered_ThenBothAreDiscoveredInOrder()
    {
        // Arrange
        Assembly assembly = EmitScenarioAssembly(("First", "GetSharedScenario"), ("Second", "sharedscenario"));

        // Act
        var discovered = ScenarioCatalog.Discover([assembly]);

        // Assert
        discovered.Select(s => s.Id).ShouldBe(["SharedScenario", "sharedscenario"]);
    }

    [Fact]
    public void GivenCatalogWithTestAssemblyRegistered_WhenGettingAll_ThenEveryIdIsUnique()
    {
        // Arrange
        ScenarioCatalog.RegisterAssembly(typeof(ScenarioCatalogTests).Assembly);

        // Act
        var ids = ScenarioCatalog.GetAll().Select(s => s.Id).ToList();

        // Assert
        ids.Distinct(StringComparer.OrdinalIgnoreCase).Count().ShouldBe(ids.Count);
    }

    // Kept out of this test assembly: registering a catalog assembly is process-wide and permanent.
    private static Assembly EmitScenarioAssembly(params (string Type, string Method)[] factories)
    {
        var assembly = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("DuplicateScenarios"), System.Reflection.Emit.AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("DuplicateScenarios");
        foreach ((string typeName, string methodName) in factories)
        {
            var type = module.DefineType(
                "Duplicates.Scenarios.Predefined." + typeName,
                TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Abstract | TypeAttributes.Sealed);
            var method = type.DefineMethod(
                methodName, MethodAttributes.Public | MethodAttributes.Static, typeof(ScenarioContext), [typeof(IFhirSchemaProvider)]);
            var il = method.GetILGenerator();
            il.Emit(System.Reflection.Emit.OpCodes.Ldnull);
            il.Emit(System.Reflection.Emit.OpCodes.Ret);
            type.CreateType();
        }

        return assembly;
    }
}
