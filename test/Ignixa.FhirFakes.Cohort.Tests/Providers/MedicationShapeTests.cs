// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Providers;

/// <summary>
/// The element shapes of the medication kinds in a default-model run: which elements each kind carries, how the forms
/// of a kind relate (an order references the catalog or codes its drug inline; an ICU infusion has a period and a rate),
/// and the authored shares the optional elements are written at.
/// </summary>
public class MedicationShapeTests
{
    private const ulong Seed = 42;
    private const int Patients = 100;

    // Only the medication groups (and the encounters they hang on): the other groups are independent and cost memory.
    private const string MedicationsOnly = """
        {"volumes":{"lab":null,"chart":null,"diagnosis":null,"edDiagnosis":null,"procedure":null,"edProcedure":null,
          "procedureEvent":null,"microbiology":null,"output":null,"datetimeEvent":null,"edTriage":null,"edVitalSigns":null}}
        """;

    private static readonly Lazy<EffectiveModel> Model = new(() => ModelLoader.Load(
    [
        new ModelLayer("default", ModelLoader.LoadDefault().Merged),
        new ModelLayer("medications-only", (JsonObject)JsonNode.Parse(MedicationsOnly)!),
    ]));

    // Orders and their hospital dispenses only, over enough patients to pin a rare element's rate.
    private static readonly Lazy<InMemoryResourceWriter> OrdersAndDispenses = new(() => EngineRuns.Generate(
        ModelLoader.Load(
        [
            new ModelLayer("default", ModelLoader.LoadDefault().Merged),
            new ModelLayer("medications-only", (JsonObject)JsonNode.Parse(MedicationsOnly)!),
            new ModelLayer(
                "orders-and-dispenses",
                (JsonObject)JsonNode.Parse("""{"volumes":{"edMedication":null,"edMedicationStatement":null,"icuMedication":null},"chains":{"requestToAdministration":{"share":0}}}""")!),
        ]),
        Seed,
        0,
        600));

    private static readonly Lazy<InMemoryResourceWriter> Run = new(() =>
    {
        InMemoryResourceWriter writer = EngineRuns.Generate(Model.Value, Seed, 0, Patients);
        CohortEngine.Create(Model.Value, new EngineOptions(Seed)).GenerateReference(0, writer);
        return writer;
    });

    public static TheoryData<ResourceKind, string[]> Shapes() => new()
    {
        { ResourceKind.MedicationCatalogEntry, ["code.coding[].code", "code.coding[].system", "status"] },
        { ResourceKind.CompoundMedication, ["ingredient[].itemReference.reference", "status", "text.div", "text.status"] },
        {
            ResourceKind.MedicationRequest,
            [
                "authoredOn", "dispenseRequest.validityPeriod.end", "dispenseRequest.validityPeriod.start",
                .. Dosage("dosageInstruction[]", "text", "route", "timingCode", "timingRepeat", "doseAndRate", "maxDose"),
                "encounter.reference", "intent", "medicationCodeableConcept.coding[].code", "medicationCodeableConcept.coding[].system",
                "medicationReference.reference", "status", "subject.reference",
            ]
        },
        {
            ResourceKind.HospitalMedicationDispense,
            [
                "authorizingPrescription[].reference", "context.reference",
                .. Dosage("dosageInstruction[]", "route", "timingCode", "timingRepeat", "maxDose"),
                "medicationCodeableConcept.coding[].code", "medicationCodeableConcept.coding[].system", "status", "subject.reference", "whenHandedOver",
            ]
        },
        {
            ResourceKind.EdMedicationDispense,
            [
                "context.reference", "medicationCodeableConcept.coding[].code", "medicationCodeableConcept.coding[].system",
                "medicationCodeableConcept.text", "status", "subject.reference", "whenHandedOver",
            ]
        },
        {
            ResourceKind.EdMedicationStatement,
            [
                "context.reference", "dateAsserted", "medicationCodeableConcept.coding[].code", "medicationCodeableConcept.coding[].display",
                "medicationCodeableConcept.coding[].system", "medicationCodeableConcept.text", "status", "subject.reference",
            ]
        },
        {
            ResourceKind.HospitalMedicationAdministration,
            [
                "context.reference", .. Dosage("dosage", "text", "method", "dose"), "effectiveDateTime",
                "medicationCodeableConcept.coding[].code", "medicationCodeableConcept.coding[].system", "request.reference", "status", "subject.reference",
            ]
        },
        {
            ResourceKind.IcuMedicationAdministration,
            [
                "category.coding[].code", "category.coding[].system", "context.reference", .. Dosage("dosage", "method", "dose", "rate"),
                "effectiveDateTime", "effectivePeriod.end", "effectivePeriod.start", "medicationCodeableConcept.coding[].code",
                "medicationCodeableConcept.coding[].display", "medicationCodeableConcept.coding[].system", "status", "subject.reference",
            ]
        },
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void GivenADefaultModelRun_WhenAMedicationKindIsReducedToItsElements_ThenItCarriesExactlyTheCorpusShapedElements(ResourceKind kind, string[] expected)
    {
        // Act
        SortedSet<string> elements = new(StringComparer.Ordinal);
        foreach (JsonObject resource in EngineRuns.Parse(Run.Value, kind))
        {
            Walk(resource, string.Empty, elements);
        }

        // Assert: identity elements are common to every kind and pinned elsewhere.
        elements.RemoveWhere(path => path is "resourceType" or "id" || path.StartsWith("meta.", StringComparison.Ordinal) || path.StartsWith("identifier[].", StringComparison.Ordinal));
        elements.ShouldBe(expected.Order(StringComparer.Ordinal), ignoreOrder: false);
    }

    [Fact]
    public void GivenOrders_WhenGenerated_ThenAnInlineCodedOrderCarriesNoDosageAndACatalogOrderAlwaysItsTextAndRoute()
    {
        // Act
        List<JsonObject> requests = [.. EngineRuns.Parse(Run.Value, ResourceKind.MedicationRequest)];

        // Assert
        requests.ShouldContain(r => r["medicationCodeableConcept"] != null);
        foreach (JsonObject request in requests)
        {
            (request["medicationReference"] is null).ShouldBe(request["medicationCodeableConcept"] is not null);
            if (request["medicationCodeableConcept"] is not null)
            {
                request["dosageInstruction"].ShouldBeNull();
                request["dispenseRequest"].ShouldBeNull();
                continue;
            }

            JsonNode instruction = request["dosageInstruction"]!.AsArray().Single()!;
            instruction["text"].ShouldNotBeNull();
            instruction["route"].ShouldNotBeNull();
            if (request["dispenseRequest"] is { } dispenseRequest)
            {
                // A date-only authoredOn (ReducedDatePrecision) is the validity's start day.
                ((string)dispenseRequest["validityPeriod"]!["start"]!).ShouldStartWith((string)request["authoredOn"]!);
                Instant(dispenseRequest["validityPeriod"]!["end"]).ShouldBeGreaterThanOrEqualTo(Instant(dispenseRequest["validityPeriod"]!["start"]));
            }
        }
    }

    [Fact]
    public void GivenIcuAdministrations_WhenGenerated_ThenAnInfusionHasAPeriodAndARateAndASingleDoseAnInstantWithout()
    {
        // Act
        List<JsonObject> administrations = [.. EngineRuns.Parse(Run.Value, ResourceKind.IcuMedicationAdministration)];

        // Assert
        administrations.ShouldContain(a => a["effectivePeriod"] != null);
        administrations.ShouldContain(a => a["effectiveDateTime"] != null);
        foreach (JsonObject administration in administrations)
        {
            (administration["effectivePeriod"] is null).ShouldBe(administration["effectiveDateTime"] is not null);
            (administration["dosage"]!["rateQuantity"] is not null).ShouldBe(administration["effectivePeriod"] is not null);
            ((string)administration["category"]!["coding"]![0]!["code"]!).ShouldBe("inpatient");
        }
    }

    [Fact]
    public void GivenDosedAdministrations_WhenGenerated_ThenTheirDoseIsTheirDrugsAuthoredDoseOrTheInfusedPartOfIt()
    {
        // Arrange
        Dictionary<string, DosingSpec> dosing = DosingByCode(Model.Value.Model.Items);

        // Act
        List<JsonObject> administrations =
            [.. EngineRuns.Parse(Run.Value, ResourceKind.HospitalMedicationAdministration), .. EngineRuns.Parse(Run.Value, ResourceKind.IcuMedicationAdministration)];

        // Assert
        administrations.ShouldContain(a => a["dosage"] != null);
        foreach (JsonObject administration in administrations.Where(a => a["dosage"] != null))
        {
            DosingSpec expected = dosing[(string)administration["medicationCodeableConcept"]!["coding"]![0]!["code"]!];
            JsonNode dose = administration["dosage"]!["dose"]!;
            double value = dose["value"]!.GetValue<double>();
            if (administration["effectivePeriod"] is null)
            {
                value.ShouldBe(expected.Dose);
            }
            else
            {
                value.ShouldBeInRange(0, expected.Dose);
            }

            ((string)dose["code"]!).ShouldBe(expected.Unit);
            ((string)administration["dosage"]!["method"]!["coding"]![0]!["code"]!).ShouldBe(expected.Method);
        }
    }

    [Theory]
    [InlineData("coded", 0.05)]
    [InlineData("dispenseRequest", 0.75)]
    [InlineData("doseAndRate", 0.85)]
    [InlineData("timingCode", 0.5)]
    public void GivenOrders_WhenGenerated_ThenEachOptionalFormIsWrittenAtItsAuthoredShare(string form, double share)
    {
        // Act
        List<JsonObject> requests = [.. EngineRuns.Parse(Run.Value, ResourceKind.MedicationRequest)];
        double observed = requests.Count(request => form switch
        {
            "coded" => request["medicationCodeableConcept"] != null,
            "dispenseRequest" => request["dispenseRequest"] != null,
            "doseAndRate" => request["dosageInstruction"]?[0]?["doseAndRate"] != null,
            "timingCode" => request["dosageInstruction"]?[0]?["timing"]?["code"] != null,
            _ => throw new ArgumentOutOfRangeException(nameof(form)),
        }) / (double)requests.Count;

        // Assert
        requests.Count.ShouldBeGreaterThan(5_000);
        observed.ShouldBe(share, 0.02);
    }

    [Fact]
    public void GivenAdministrations_WhenGenerated_ThenNineteenInTwentyCarryTheirDosage()
    {
        // Act
        List<JsonObject> administrations = [.. EngineRuns.Parse(Run.Value, ResourceKind.HospitalMedicationAdministration)];

        // Assert
        administrations.Count.ShouldBeGreaterThan(5_000);
        (administrations.Count(a => a["dosage"] != null) / (double)administrations.Count).ShouldBe(0.95, 0.02);
    }

    [Theory]
    [InlineData(ResourceKind.MedicationRequest)]
    [InlineData(ResourceKind.HospitalMedicationDispense)]
    public void GivenOrdersAndHospitalDispenses_WhenGenerated_ThenTheMaximumDoseIsWrittenAtOneAuthoredRate(ResourceKind kind)
    {
        // Arrange: one authored (illustrative) rate for both kinds, over the resources that carry a dosage instruction
        // (an order's share is of all orders; a coded order or a pick without dosing writes none). A larger run of orders
        // and dispenses only, so four standard errors stay well under the gap to any other rate.
        const double AuthoredRate = 0.005;
        List<JsonObject> resources = [.. EngineRuns.Parse(OrdersAndDispenses.Value, kind)];
        double denominator = kind == ResourceKind.MedicationRequest
            ? resources.Count
            : resources.Count(r => r["dosageInstruction"] != null);

        // Act
        int withMaxDose = resources.Count(r => r["dosageInstruction"]?[0]?["maxDosePerPeriod"] != null);

        // Assert: within four standard errors of the binomial count.
        denominator.ShouldBeGreaterThan(5_000);
        double tolerance = 4 * Math.Sqrt(AuthoredRate * (1 - AuthoredRate) / denominator);
        (withMaxDose / denominator).ShouldBe(AuthoredRate, tolerance, $"{withMaxDose} of {denominator}");
    }

    [Fact]
    public void GivenChildrenOfAnOrder_WhenGenerated_ThenTheyCodeTheOrdersMedication()
    {
        // Arrange
        Dictionary<string, string> codeByMedication = MedicationCodes(Model.Value.Model.Items, facility: 0);
        Dictionary<string, string> codeByRequest = EngineRuns.Parse(Run.Value, ResourceKind.MedicationRequest).ToDictionary(
            r => $"MedicationRequest/{r["id"]}",
            r => r["medicationReference"] is { } reference ? codeByMedication[(string)reference["reference"]!] : CodeOf(r));

        // Act / Assert
        foreach ((ResourceKind kind, string path) in new[] { (ResourceKind.HospitalMedicationDispense, "authorizingPrescription"), (ResourceKind.HospitalMedicationAdministration, "request") })
        {
            List<JsonObject> children = [.. EngineRuns.Parse(Run.Value, kind)];
            children.ShouldNotBeEmpty();
            children.ShouldAllBe(child => CodeOf(child) == codeByRequest[RequestOf(child, path)]);
        }
    }

    [Fact]
    public void GivenAModelWithoutDosingOrCompoundCodes_WhenGenerated_ThenNoDosageIsWrittenAndACompoundIsCodedAsText()
    {
        // Arrange
        string undosed = string.Join(",", ModelLoader.LoadDefault().Model.Items.Drug.Keys.Select(code => $"\"{code}\":{{\"dosing\":null}}"));
        string uncoded = string.Join(",", ModelLoader.LoadDefault().Model.Items.Compound.Keys.Select(name => $"\"{name}\":{{\"code\":null,\"dosing\":null}}"));
        EffectiveModel model = ModelLoader.Load(
        [
            new ModelLayer("medications", Model.Value.Merged),
            ModelLoader.ReadLayer("undosed", System.Text.Encoding.UTF8.GetBytes("{\"items\":{\"drug\":{" + undosed + "},\"compound\":{" + uncoded + "}}}")),
        ]);

        // Act
        InMemoryResourceWriter output = EngineRuns.Generate(model, Seed, 0, 10);

        // Assert
        List<JsonObject> resources = [.. EngineRuns.MedicationKinds.SelectMany(kind => EngineRuns.Parse(output, kind))];
        resources.ShouldAllBe(r => r["dosage"] == null && r["dosageInstruction"] == null);
        resources.ShouldContain(r => r["medicationCodeableConcept"] != null && r["medicationCodeableConcept"]!["coding"] == null);
        EngineRuns.Parse(output, ResourceKind.IcuMedicationAdministration).ShouldAllBe(a => a["effectivePeriod"] == null);
    }

    private static IEnumerable<string> Dosage(string root, params string[] parts)
    {
        foreach (string part in parts)
        {
            string[] paths = part switch
            {
                "text" => ["text"],
                "route" => ["route.coding[].code", "route.coding[].system"],
                "method" => ["method.coding[].code", "method.coding[].system"],
                "timingCode" => ["timing.code.coding[].code", "timing.code.coding[].system"],
                "timingRepeat" => ["timing.repeat.duration", "timing.repeat.durationUnit"],
                "doseAndRate" => [.. Quantity("doseAndRate[].doseQuantity")],
                "dose" => [.. Quantity("dose")],
                "rate" => [.. Quantity("rateQuantity")],
                "maxDose" => ["maxDosePerPeriod.denominator.system", "maxDosePerPeriod.denominator.unit", "maxDosePerPeriod.denominator.value", "maxDosePerPeriod.numerator.value"],
                _ => throw new ArgumentOutOfRangeException(nameof(parts)),
            };
            foreach (string path in paths)
            {
                yield return $"{root}.{path}";
            }
        }
    }

    private static string[] Quantity(string path) => [$"{path}.code", $"{path}.system", $"{path}.unit", $"{path}.value"];

    private static void Walk(JsonNode? node, string path, SortedSet<string> paths)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach ((string name, JsonNode? value) in obj)
                {
                    Walk(value, path.Length == 0 ? name : $"{path}.{name}", paths);
                }

                break;
            case JsonArray array:
                foreach (JsonNode? item in array)
                {
                    Walk(item, $"{path}[]", paths);
                }

                break;
            default:
                paths.Add(path);
                break;
        }
    }

    private static Dictionary<string, DosingSpec> DosingByCode(ItemsSection items)
    {
        Dictionary<string, DosingSpec> dosing = new(StringComparer.Ordinal);
        foreach ((string code, DrugSpec drug) in items.Drug.Where(entry => entry.Value.Dosing != null))
        {
            dosing.Add(code, drug.Dosing!);
        }

        foreach (CompoundSpec compound in items.Compound.Values)
        {
            dosing.Add(compound.Code!, compound.Dosing!);
        }

        return dosing;
    }

    // The code each of a facility's Medications stands for: a drug's own, or its compound's.
    private static Dictionary<string, string> MedicationCodes(ItemsSection items, long facility)
    {
        Dictionary<string, string> codes = new(StringComparer.Ordinal);
        foreach (string code in items.Drug.Keys)
        {
            codes.Add($"Medication/{ReferenceProvider.MedicationId(Seed, facility, code)}", code);
        }

        foreach (CompoundSpec compound in items.Compound.Values)
        {
            codes.Add($"Medication/{ReferenceProvider.CompoundMedicationId(Seed, facility, compound.Ingredients)}", compound.Code!);
        }

        return codes;
    }

    private static string CodeOf(JsonObject resource) => (string)resource["medicationCodeableConcept"]!["coding"]![0]!["code"]!;

    private static string RequestOf(JsonObject child, string path) => child[path] switch
    {
        JsonArray array => (string)array[0]!["reference"]!,
        JsonNode node => (string)node["reference"]!,
        null => throw new InvalidOperationException($"{child["id"]} has no {path}."),
    };

    private static DateTimeOffset Instant(JsonNode? node) => DateTimeOffset.Parse((string)node!, CultureInfo.InvariantCulture);
}
