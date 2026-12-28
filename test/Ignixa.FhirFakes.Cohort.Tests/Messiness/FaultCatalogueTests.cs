// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.DataQuality;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Messiness;

public class FaultCatalogueTests
{
    private const string SchemaResource = "Ignixa.FhirFakes.Cohort.Resources.cohort-model.schema.json";

    // The default model without its fault rates, so each test's patch states every rate in force.
    private static readonly Lazy<ModelLayer> DefaultLayer = new(() =>
    {
        JsonObject merged = ModelLoader.LoadDefault().Merged;
        merged["messiness"] = new JsonObject { ["scale"] = 1 };
        return new ModelLayer("default", merged);
    });

    [Fact]
    public void GivenFaultKind_WhenValuesRead_ThenFrozen()
    {
        // Act
        (string Name, int Value)[] values = [.. Enum.GetValues<FaultKind>().Select(kind => (kind.ToString(), (int)kind))];

        // Assert
        values.ShouldBe(
        [
            ("UnitVariant", 0),
            ("MissingUnit", 1),
            ("SentinelValue", 2),
            ("ImplausibleValue", 3),
            ("FloatNoise", 4),
            ("ReducedDatePrecision", 5),
            ("TrailingWhitespace", 6),
            ("PlaceholderText", 7),
            ("FreeTextCode", 8),
            ("CodeSystemFallback", 9),
            ("DroppedOptionalLink", 10),
            ("ExactDuplicate", 11),
            ("DuplicateIdentifier", 12),
            ("CorrectedStatus", 13),
            ("BoilerplateNarrative", 14),
        ]);
    }

    [Fact]
    public void GivenCatalogue_WhenListed_ThenEveryKindHasEvidence()
    {
        // Act
        IReadOnlyList<FaultEntry> all = FaultCatalogue.All;

        // Assert
        all.Select(entry => entry.Kind).ShouldBe(Enum.GetValues<FaultKind>());
        foreach (FaultEntry entry in all)
        {
            entry.Name.ShouldBe(entry.Kind.ToString());
            entry.Evidence.ShouldNotBeNullOrWhiteSpace(entry.Name);
            entry.AppliesTo.ShouldNotBeEmpty(entry.Name);
            entry.AppliesTo.ShouldBe([.. entry.AppliesTo.Distinct().Order()], entry.Name);
            FaultCatalogue.Get(entry.Kind).ShouldBeSameAs(entry);
        }
    }

    [Fact]
    public void GivenCatalogue_WhenAppliesToRead_ThenOnlyPatientScopedKinds() =>
        FaultCatalogue.All.SelectMany(entry => entry.AppliesTo).ShouldAllBe(kind => kind >= ResourceKind.Patient);

    [Fact]
    public void GivenGraphFaults_WhenAppliesToRead_ThenOnlyKindsWithEvidence()
    {
        // Act / Assert: the dropped discharge disposition is a hospital-encounter element; duplicate evidence is in results.
        FaultCatalogue.Get(FaultKind.DroppedOptionalLink).AppliesTo.ShouldBe([ResourceKind.HospitalEncounter]);
        FaultCatalogue.Get(FaultKind.ExactDuplicate).AppliesTo.ShouldNotContain(ResourceKind.HospitalMedicationAdministration);
        FaultCatalogue.Get(FaultKind.ExactDuplicate).AppliesTo.ShouldNotContain(ResourceKind.IcuMedicationAdministration);
    }

    [Fact]
    public void GivenCatalogue_WhenAllReadTwice_ThenSameInstance() => FaultCatalogue.All.ShouldBeSameAs(FaultCatalogue.All);

    [Fact]
    public void GivenCatalogue_WhenCollectionsCastToMutable_ThenReadOnly()
    {
        // Act / Assert
        Should.Throw<NotSupportedException>(() => ((IList<FaultEntry>)FaultCatalogue.All).Add(FaultCatalogue.All[0]));
        Should.Throw<NotSupportedException>(() => ((IList<ResourceKind>)FaultCatalogue.All[0].AppliesTo).Add(ResourceKind.Patient));
    }

    [Fact]
    public void GivenUndefinedFaultKind_WhenGot_ThenThrows() =>
        Should.Throw<ArgumentOutOfRangeException>(() => FaultCatalogue.Get((FaultKind)FaultCatalogue.All.Count));

    [Fact]
    public void GivenUnknownFaultName_WhenLoaded_ThenErrorAtPath() =>
        LoadErrors("""{"messiness":{"faults":{"typo":{"LabObservation":0.1}}}}""").Select(e => e.JsonPath).ShouldBe(["$.messiness.faults.typo"]);

    [Fact]
    public void GivenFaultNameInOtherCase_WhenLoaded_ThenErrorAtPath() =>
        LoadErrors("""{"messiness":{"faults":{"unitVariant":{"LabObservation":0.1}}}}""").Select(e => e.JsonPath).ShouldBe(["$.messiness.faults.unitVariant"]);

    [Fact]
    public void GivenUnknownKindName_WhenLoaded_ThenErrorAtPath() =>
        LoadErrors("""{"messiness":{"faults":{"UnitVariant":{"labObservation":0.1}}}}""").Select(e => e.JsonPath)
            .ShouldBe(["$.messiness.faults.UnitVariant.labObservation"]);

    [Fact]
    public void GivenKindTheFaultDoesNotApplyTo_WhenLoaded_ThenErrorAtPath()
    {
        // Act
        IReadOnlyList<ModelError> errors = LoadErrors("""{"messiness":{"faults":{"UnitVariant":{"Patient":0.1,"LabObservation":0.1}}}}""");

        // Assert
        errors.Select(e => e.JsonPath).ShouldBe(["$.messiness.faults.UnitVariant.Patient"]);
        errors[0].Message.ShouldContain("LabObservation");
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.5)]
    public void GivenRateOutsideUnitInterval_WhenLoaded_ThenErrorAtPath(double rate) =>
        LoadErrors("""{"messiness":{"faults":{"MissingUnit":{"IcuChartObservation":""" + Text(rate) + "}}}}")
            .Select(e => e.JsonPath).ShouldBe(["$.messiness.faults.MissingUnit.IcuChartObservation"]);

    [Theory]
    [InlineData(-1)]
    [InlineData(1000.5)]
    public void GivenScaleOutOfRange_WhenLoaded_ThenErrorAtScale(double scale) =>
        LoadErrors("""{"messiness":{"scale":""" + Text(scale) + "}}").Select(e => e.JsonPath).ShouldBe(["$.messiness.scale"]);

    [Fact]
    public void GivenCataloguedRates_WhenLoaded_ThenMapsOrdinalSortedAndReadOnly()
    {
        // Act
        MessinessSection messiness = Load(
            """{"messiness":{"scale":1000,"faults":{"UnitVariant":{"LabObservation":0,"IcuChartObservation":1},"MissingUnit":{"LabObservation":0.058}}}}""").Model.Messiness;

        // Assert
        messiness.Scale.ShouldBe(1000);
        messiness.Faults.Keys.ShouldBe(["MissingUnit", "UnitVariant"]);
        messiness.Faults["UnitVariant"].Keys.ShouldBe(["IcuChartObservation", "LabObservation"]);
        messiness.Faults["MissingUnit"]["LabObservation"].ShouldBe(0.058);
        Should.Throw<NotSupportedException>(() => ((IDictionary<string, double>)messiness.Faults["UnitVariant"]).Add("EdObservation", 0.1));
    }

    [Fact]
    public void GivenSchema_WhenFaultsRead_ThenEqualCatalogue()
    {
        // Arrange
        JsonObject faults = Schema()["properties"]!["messiness"]!["properties"]!["faults"]!.AsObject();

        // Act
        Dictionary<string, string[]> declared = faults["properties"]!.AsObject()
            .ToDictionary(p => p.Key, p => p.Value!["properties"]!.AsObject().Select(k => k.Key).ToArray());

        // Assert
        faults["additionalProperties"]!.GetValue<bool>().ShouldBeFalse();
        declared.Keys.ShouldBe(FaultCatalogue.All.Select(entry => entry.Name), ignoreOrder: true);
        foreach (FaultEntry entry in FaultCatalogue.All)
        {
            declared[entry.Name].ShouldBe(entry.AppliesTo.Select(kind => ResourceKinds.Get(kind).Name), ignoreOrder: true, entry.Name);
        }
    }

    [Fact]
    public void GivenRatesForEveryApplicableKind_WhenSchemaValidated_ThenValidAndLoads()
    {
        // Arrange
        JsonObject faults = [];
        foreach (FaultEntry entry in FaultCatalogue.All)
        {
            JsonObject rates = [];
            foreach (ResourceKind kind in entry.AppliesTo)
            {
                rates[ResourceKinds.Get(kind).Name] = 0.25;
            }

            faults[entry.Name] = rates;
        }

        JsonObject document = ModelLoader.LoadDefault().Merged;
        document["messiness"] = new JsonObject { ["scale"] = 2.0, ["faults"] = faults };

        // Act
        IReadOnlyList<string> schemaErrors = SchemaSubsetValidator.Validate(Schema(), document);
        EffectiveModel loaded = ModelLoader.Load([new ModelLayer("model", document)]);

        // Assert
        schemaErrors.ShouldBeEmpty();
        loaded.Model.Messiness.Faults.Count.ShouldBe(FaultCatalogue.All.Count);
    }

    [Theory]
    [InlineData("""{"typo":{"LabObservation":0.1}}""")]
    [InlineData("""{"UnitVariant":{"Patient":0.1}}""")]
    [InlineData("""{"UnitVariant":{"LabObservation":1.1}}""")]
    public void GivenFaultOutsideCatalogue_WhenSchemaValidated_ThenInvalid(string faults)
    {
        // Arrange
        JsonObject document = ModelLoader.LoadDefault().Merged;
        document["messiness"] = new JsonObject { ["faults"] = JsonNode.Parse(faults) };

        // Act / Assert
        SchemaSubsetValidator.Validate(Schema(), document).ShouldNotBeEmpty();
    }

    private static string Text(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static EffectiveModel Load(string patch) =>
        ModelLoader.Load([DefaultLayer.Value, ModelLoader.ReadLayer("patch", Encoding.UTF8.GetBytes(patch))]);

    private static IReadOnlyList<ModelError> LoadErrors(string patch) => Should.Throw<ModelValidationException>(() => Load(patch)).Errors;

    private static JsonObject Schema()
    {
        using Stream stream = typeof(CohortInfo).Assembly.GetManifestResourceStream(SchemaResource)
            ?? throw new InvalidOperationException($"Embedded resource {SchemaResource} is missing.");
        return JsonNode.Parse(stream)!.AsObject();
    }
}
