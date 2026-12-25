// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirFakes.Builders;
using Ignixa.FhirFakes.DataQuality;
using Ignixa.FhirFakes.EdgeCases;
using Ignixa.FhirFakes.Lifecycle;
using Ignixa.FhirFakes.Population;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Serialization.TestSupport;
using Ignixa.Specification.Generated;
using Ignixa.Validation;
using Ignixa.Validation.Abstractions;
using Ignixa.Validation.Schema;
using Ignixa.Validation.Services;
using Shouldly;
using Xunit.Abstractions;

namespace Ignixa.FhirFakes.Tests.DataQuality;

/// <summary>
/// Data-quality faults make a resource messy, not invalid: every fault must leave a valid resource valid against the base
/// specification, invariants and required bindings included.
/// </summary>
public class DataQualityValidityTests(ITestOutputHelper output)
{
    private const int CityPatients = 3;
    private const int PopulationSize = 3;
    private const int PipelineSeeds = 6;

    private static readonly R4CoreSchemaProvider Schema = new();

    private static readonly CachedValidationSchemaResolver Schemas = new(new StructureDefinitionSchemaResolver(Schema));

    private static readonly ValidationSettings FullDepth = new()
    {
        Depth = ValidationDepth.Full,
        TerminologyService = new InMemoryTerminologyService(Schema.ValueSetProvider),
    };

    private static readonly Lazy<IReadOnlyList<string>> GeneratedResources = new(GenerateValidResources);

    public static TheoryData<FaultKind> SupportedFaults() => new(DataQualityPipeline.SupportedFaults);

    [Theory]
    [MemberData(nameof(SupportedFaults))]
    public void GivenValidGeneratedResources_WhenFaultForced_ThenTheyStayValidAtFullDepth(FaultKind fault)
    {
        // Arrange
        DataQualityPipeline[] pipelines =
        [
            .. Enumerable.Range(0, PipelineSeeds).Select(seed => new DataQualityPipeline(
                seed, Schema, new Dictionary<FaultKind, double> { [fault] = 1 }, localCodeSystem: new Uri("http://hospital.example/codes"))),
        ];

        // Act
        int applied = 0;
        var errors = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string json in GeneratedResources.Value)
        {
            foreach (DataQualityPipeline pipeline in pipelines)
            {
                ResourceJsonNode resource = ResourceJsonNode.Parse(json);
                MutationManifest manifest = pipeline.Apply(resource);
                if (manifest.Mutations.Count == 0)
                {
                    break;
                }

                applied++;
                errors.UnionWith(Errors(resource).Select(error => $"{manifest.Mutations[0].Path}: {error}"));
            }
        }

        // Assert
        output.WriteLine($"{fault} applied {applied} times over {GeneratedResources.Value.Count} resources.");
        applied.ShouldBeGreaterThan(0);
        errors.ShouldBeEmpty();
    }

    private static List<string> GenerateValidResources()
    {
        // Built-in scenarios only: other tests register test assemblies with the catalog.
        IEnumerable<ResourceJsonNode> scenarioResources = ScenarioCatalog.GetAll()
            .Where(scenario => scenario.Method.DeclaringType!.Assembly == typeof(ScenarioCatalog).Assembly)
            .SelectMany(scenario => ScenarioCatalog.Invoke(scenario, Schema).AllResources);
        IEnumerable<ResourceJsonNode> cityPatients = Enumerable.Range(0, CityPatients)
            .Select(seed => PatientBuilderFactory.Create(Schema, seed).FromCity(KnownCities.LosAngeles).WithName().Build());

        IEnumerable<ResourceJsonNode> lifecycles = new Func<IFhirSchemaProvider, ScenarioContext>[]
        {
            LifecycleExampleScenarios.GetHealthyChildLifecycle,
            LifecycleExampleScenarios.GetTypicalAdultLifecycle,
            LifecycleExampleScenarios.GetMetabolicSyndromeLifecycle,
            LifecycleExampleScenarios.GetPediatricAsthmaLifecycle,
            LifecycleExampleScenarios.GetElderlyMultiMorbidityLifecycle,
        }.SelectMany(simulate => simulate(Schema).AllResources);
        IEnumerable<ResourceJsonNode> population = new PopulationGenerator(Schema).Generate("Texas", PopulationSize)
            .SelectMany(patient => patient.AllResources);

        List<ResourceJsonNode> all = [.. scenarioResources, .. lifecycles, .. population, .. cityPatients];
        all.SelectMany(resource => Errors(resource).Select(error => $"{resource.ResourceType}: {error}")).Distinct().ShouldBeEmpty();

        // One resource of each shape (its type and the elements it has), so rare elements such as an abatement are covered.
        IEnumerable<ResourceJsonNode> resources =
            all.DistinctBy(resource => $"{resource.ResourceType}:{string.Join(',', resource.MutableNode().Select(element => element.Key))}");
        return [.. resources.Select(resource => resource.SerializeToString())];
    }

    private static IEnumerable<string> Errors(ResourceJsonNode resource) =>
        Schemas.GetSchema($"http://hl7.org/fhir/StructureDefinition/{resource.ResourceType}").ShouldNotBeNull()
            .Validate(resource.ToElement(Schema), FullDepth)
            .Issues
            .Where(issue => issue.Severity is IssueSeverity.Error or IssueSeverity.Fatal)
            .Select(issue => $"@{issue.Path}: {issue.Message}");
}
