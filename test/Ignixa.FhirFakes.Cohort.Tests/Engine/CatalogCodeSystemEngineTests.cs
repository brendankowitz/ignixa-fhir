// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.DataQuality;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

/// <summary>
/// Every emitter that writes a catalog code writes the code in its entry's <c>system</c>, and in the catalog's standard
/// system when the entry names none; a code-system fallback still writes the run's local code system, and a system changes
/// nothing but the codings it labels.
/// </summary>
public class CatalogCodeSystemEngineTests
{
    private const ulong Seed = 42;
    private const int Patients = 40;
    private const string SystemPrefix = "http://example.org/fhir/CodeSystem/local-";

    // Each catalog's standard system, which the engine writes for an entry without a system.
    private static readonly Dictionary<string, string> Standard = new(StringComparer.Ordinal)
    {
        ["lab"] = "http://loinc.org",
        ["chart"] = "http://loinc.org",
        ["output"] = "http://loinc.org",
        ["edTriage"] = "http://loinc.org",
        ["edVitalSigns"] = "http://loinc.org",
        ["microTest"] = "http://loinc.org",
        ["antibiotic"] = "http://loinc.org",
        ["diagnosis"] = "http://hl7.org/fhir/sid/icd-10-cm",
        ["procedure"] = "http://www.cms.gov/Medicare/Coding/ICD10",
        ["edProcedure"] = "http://snomed.info/sct",
        ["icuProcedure"] = "http://snomed.info/sct",
        ["datetimeEvent"] = "http://snomed.info/sct",
        ["organism"] = "http://snomed.info/sct",
        ["homeMedication"] = "http://www.nlm.nih.gov/research/umls/rxnorm",
        ["drug"] = "http://www.nlm.nih.gov/research/umls/rxnorm",
    };

    // The kinds writing a catalog code: the catalog and the CodeableConcepts holding the code.
    // A text result's code is the engine's authored LOINC item, not a catalog entry, so it is left out.
    private static readonly (ResourceKind Kind, string Catalog, Func<JsonObject, IEnumerable<JsonNode?>> Concepts)[] Coded =
    [
        (ResourceKind.LabObservation, "lab", resource => [resource["code"]]),
        (ResourceKind.IcuChartObservation, "chart", CatalogCode),
        (ResourceKind.IcuOutputObservation, "output", resource => [resource["code"]]),
        (ResourceKind.EdObservation, "edTriage", CatalogCode),
        (ResourceKind.EdVitalSignsObservation, "edVitalSigns", resource => [resource["code"]]),
        (ResourceKind.IcuProcedureDatetimeObservation, "datetimeEvent", resource => [resource["code"]]),
        (ResourceKind.HospitalCondition, "diagnosis", resource => [resource["code"]]),
        (ResourceKind.EdCondition, "diagnosis", resource => [resource["code"]]),
        (ResourceKind.HospitalProcedure, "procedure", resource => [resource["code"]]),
        (ResourceKind.EdProcedure, "edProcedure", resource => [resource["code"]]),
        (ResourceKind.IcuProcedure, "icuProcedure", resource => [resource["code"]]),
        (ResourceKind.EdMedicationStatement, "homeMedication", resource => [resource["medicationCodeableConcept"]]),
        (ResourceKind.MicrobiologyTestObservation, "microTest", resource => [resource["code"]]),
        (ResourceKind.MicrobiologyOrganismObservation, "organism", resource => [resource["valueCodeableConcept"]]),
        (ResourceKind.MicrobiologySusceptibilityObservation, "antibiotic", resource => [resource["code"]]),
        (ResourceKind.MedicationCatalogEntry, "drug", resource => [resource["code"]]),
        (ResourceKind.MedicationRequest, "drug", DrugConcept),
        (ResourceKind.HospitalMedicationDispense, "drug", DrugConcept),
        (ResourceKind.EdMedicationDispense, "drug", DrugConcept),
        (ResourceKind.HospitalMedicationAdministration, "drug", DrugConcept),
        (ResourceKind.IcuMedicationAdministration, "drug", DrugConcept),
    ];

    private static IEnumerable<JsonNode?> CatalogCode(JsonObject resource) => resource.ContainsKey("valueString") ? [] : [resource["code"]];

    [Fact]
    public void GivenASystemOnEveryCatalogEntry_WhenGenerated_ThenEveryCatalogCodingIsInItsEntrysSystemOrTheLocalFallback()
    {
        // Arrange: every catalog's entries in a system of their own, over every fault.
        EffectiveModel model = EngineRuns.FaultPatched(SystemsPatch(EngineRuns.FaultGoldenModel));
        string local = model.Model.Canonicals[CohortShapes.LocalCodeSystemKey];

        // Act
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, Patients);

        // Assert
        foreach ((ResourceKind kind, string catalog, Func<JsonObject, IEnumerable<JsonNode?>> concepts) in Coded)
        {
            bool fallsBack = FaultCatalogue.Get(FaultKind.CodeSystemFallback).AppliesTo.Contains(kind);
            string?[] systems = [.. EngineRuns.Parse(writer, kind).SelectMany(concepts).Select(concept => (string?)concept!["coding"]?[0]?["system"])];
            systems.ShouldContain(SystemPrefix + catalog, $"{kind} writes no code in its entry's system");
            systems.Where(system => system is not null)
                .ShouldAllBe(system => system == SystemPrefix + catalog || (fallsBack && system == local), $"{kind}");
        }
    }

    [Fact]
    public void GivenASystemOnEveryCatalogEntry_WhenGenerated_ThenOnlyTheCodingSystemsDifferFromARunWithoutThem()
    {
        // Arrange
        EffectiveModel standard = EngineRuns.FaultGoldenModel;
        EffectiveModel withSystems = EngineRuns.FaultPatched(SystemsPatch(standard));

        // Act
        string expected = EngineRuns.Render(EngineRuns.GenerateRun(standard, Seed, 0, Patients));
        string actual = EngineRuns.Render(EngineRuns.GenerateRun(withSystems, Seed, 0, Patients));

        // Assert: mapping each catalog's system back to its standard one gives the run without systems, byte for byte.
        actual.ShouldNotBe(expected);
        foreach ((string catalog, string system) in Standard)
        {
            actual = actual.Replace($"\"system\":\"{SystemPrefix}{catalog}\"", $"\"system\":\"{system}\"", StringComparison.Ordinal);
        }

        actual.ShouldBe(expected);
    }

    [Fact]
    public void GivenEveryCodeKeyedCatalog_WhenItsStandardSystemIsRead_ThenItIsTheOneTheEngineWritesForAnEntryWithoutOne()
    {
        // Arrange
        string[] catalogs = [.. EngineRuns.GoldenModel.Model.Items.CodeSystems().Select(catalog => catalog.Name)];

        // Act / Assert: the learner names a learned entry's system only when it is not this one.
        catalogs.ShouldBe(Standard.Keys, ignoreOrder: true);
        catalogs.ShouldAllBe(catalog => CatalogSystems.StandardOf(catalog) == Standard[catalog]);
    }

    // An order, dispense or administration coding a drug inline; a compound's code is its own, not a drug entry's.
    private static IEnumerable<JsonNode?> DrugConcept(JsonObject resource) =>
        resource["medicationCodeableConcept"] is { } concept && EngineRuns.GoldenModel.Model.Items.Drug.ContainsKey((string)concept["coding"]![0]!["code"]!)
            ? [concept]
            : [];

    // A patch naming a system of its catalog's own on every entry of every code-keyed catalog of the model.
    private static string SystemsPatch(EffectiveModel model)
    {
        var items = new JsonObject();
        foreach ((string catalog, JsonNode? entries) in model.Merged["items"]!.AsObject())
        {
            if (!Standard.ContainsKey(catalog))
            {
                continue;
            }

            var patch = new JsonObject();
            foreach ((string code, _) in entries!.AsObject())
            {
                patch[code] = new JsonObject { ["system"] = SystemPrefix + catalog };
            }

            items[catalog] = patch;
        }

        Standard.Keys.ShouldBe(items.Select(entry => entry.Key), ignoreOrder: true);
        return new JsonObject { ["items"] = items }.ToJsonString();
    }
}
