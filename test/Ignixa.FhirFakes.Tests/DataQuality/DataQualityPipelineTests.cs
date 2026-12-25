// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.DataQuality;
using Ignixa.FhirFakes.EdgeCases;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Serialization.TestSupport;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Tests.DataQuality;

public class DataQualityPipelineTests
{
    private const int Seed = 4242;

    private static readonly IFhirSchemaProvider Schema = new R4CoreSchemaProvider();

    private static readonly Uri LocalSystem = new("http://hospital.example/codes");

    private const string Observation = """
        {
          "resourceType": "Observation",
          "id": "obs-1",
          "status": "final",
          "code": {
            "coding": [ { "system": "http://loinc.org", "code": "2345-7", "display": "Glucose" } ],
            "text": "Glucose in blood"
          },
          "effectiveDateTime": "2024-03-05T08:30:00Z",
          "valueQuantity": { "value": 7.1, "unit": "mmol/L", "system": "http://unitsofmeasure.org", "code": "mmol/L" }
        }
        """;

    [Fact]
    public void GivenUnitVariantForced_WhenApplied_ThenUnitIsAVariantAndCodeKept()
    {
        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.UnitVariant);

        // Assert
        MutationRecord record = SingleRecord(manifest, FaultKind.UnitVariant, "data-quality.unitVariant", "Observation.valueQuantity.unit");
        record.Before.ShouldBe("mmol/L");
        record.After.ShouldBeOneOf("MMOL/L", "mmol/l");
        resource["valueQuantity"]!["unit"]!.GetValue<string>().ShouldBe(record.After);
        resource["valueQuantity"]!["code"]!.GetValue<string>().ShouldBe("mmol/L");
    }

    [Fact]
    public void GivenMissingUnitForced_WhenApplied_ThenQuantityKeepsOnlyItsValue()
    {
        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.MissingUnit);

        // Assert
        MutationRecord record = SingleRecord(manifest, FaultKind.MissingUnit, "data-quality.missingUnit", "Observation.valueQuantity");
        record.Before.ShouldBe("mmol/L");
        record.After.ShouldBeNull();
        resource["valueQuantity"]!.ToJsonString().ShouldBe("""{"value":7.1}""");
    }

    [Fact]
    public void GivenSentinelValueForced_WhenApplied_ThenValueIs999999()
    {
        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.SentinelValue);

        // Assert
        MutationRecord record = SingleRecord(manifest, FaultKind.SentinelValue, "data-quality.sentinelValue", "Observation.valueQuantity.value");
        record.Before.ShouldBe("7.1");
        record.After.ShouldBe("999999");
        resource["valueQuantity"]!["value"]!.ToJsonString().ShouldBe("999999");
    }

    [Fact]
    public void GivenFloatNoiseForced_WhenApplied_ThenValueIsTheNextDoubleUp()
    {
        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.FloatNoise);

        // Assert
        MutationRecord record = SingleRecord(manifest, FaultKind.FloatNoise, "data-quality.floatNoise", "Observation.valueQuantity.value");
        record.Before.ShouldBe("7.1");
        record.After.ShouldBe("7.1000000000000005");
        resource["valueQuantity"]!["value"]!.ToJsonString().ShouldBe("7.1000000000000005");
    }

    [Fact]
    public void GivenReducedDatePrecisionForced_WhenApplied_ThenDateTimeIsItsDate()
    {
        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.ReducedDatePrecision);

        // Assert
        MutationRecord record = SingleRecord(manifest, FaultKind.ReducedDatePrecision, "data-quality.reducedDatePrecision", "Observation.effectiveDateTime");
        record.Before.ShouldBe("2024-03-05T08:30:00Z");
        record.After.ShouldBe("2024-03-05");
        resource["effectiveDateTime"]!.GetValue<string>().ShouldBe("2024-03-05");
    }

    [Fact]
    public void GivenTrailingWhitespaceForced_WhenApplied_ThenOneDisplayOrTextGainsASpace()
    {
        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.TrailingWhitespace);

        // Assert
        MutationRecord record = manifest.Mutations.ShouldHaveSingleItem();
        record.Fault.ShouldBe(FaultKind.TrailingWhitespace);
        record.Category.ShouldBe("data-quality.trailingWhitespace");
        record.Path.ShouldBeOneOf("Observation.code.coding[0].display", "Observation.code.text");
        record.After.ShouldBe(record.Before + " ");
        string?[] texts = [resource["code"]!["coding"]![0]!["display"]!.GetValue<string>(), resource["code"]!["text"]!.GetValue<string>()];
        texts.ShouldContain(record.After);
    }

    [Fact]
    public void GivenPlaceholderTextForced_WhenApplied_ThenTextIsUnderscores()
    {
        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.PlaceholderText);

        // Assert
        MutationRecord record = SingleRecord(manifest, FaultKind.PlaceholderText, "data-quality.placeholderText", "Observation.code.text");
        record.Before.ShouldBe("Glucose in blood");
        record.After.ShouldBe("___");
        resource["code"]!["text"]!.GetValue<string>().ShouldBe("___");
    }

    [Fact]
    public void GivenFreeTextCodeForced_WhenApplied_ThenConceptKeepsOnlyItsText()
    {
        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.FreeTextCode);

        // Assert
        MutationRecord record = SingleRecord(manifest, FaultKind.FreeTextCode, "data-quality.freeTextCode", "Observation.code");
        record.After.ShouldBe("Glucose in blood");
        resource["code"]!.ToJsonString().ShouldBe("""{"text":"Glucose in blood"}""");
    }

    [Fact]
    public void GivenFreeTextCodeForcedOnConceptWithoutText_WhenApplied_ThenTextIsFirstDisplay()
    {
        // Arrange
        const string Json = """
            {
              "resourceType": "Observation",
              "id": "obs-1",
              "status": "final",
              "code": { "coding": [ { "system": "http://loinc.org", "code": "2345-7", "display": "Glucose" } ] }
            }
            """;

        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.FreeTextCode, Json);

        // Assert
        manifest.Mutations.ShouldHaveSingleItem().After.ShouldBe("Glucose");
        resource["code"]!.ToJsonString().ShouldBe("""{"text":"Glucose"}""");
    }

    [Fact]
    public void GivenCodeSystemFallbackForced_WhenApplied_ThenCodingSystemIsLocal()
    {
        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.CodeSystemFallback);

        // Assert
        MutationRecord record = SingleRecord(manifest, FaultKind.CodeSystemFallback, "data-quality.codeSystemFallback", "Observation.code.coding[0].system");
        record.Before.ShouldBe("http://loinc.org");
        record.After.ShouldBe("http://hospital.example/codes");
        resource["code"]!["coding"]![0]!["system"]!.GetValue<string>().ShouldBe("http://hospital.example/codes");
        resource["valueQuantity"]!["system"]!.GetValue<string>().ShouldBe("http://unitsofmeasure.org");
    }

    [Fact]
    public void GivenTaggedResourceWithNoOtherCoding_WhenCodeSystemFallbackForced_ThenMetaUntouched()
    {
        // Arrange
        const string tagged = """
            {"resourceType":"Observation","id":"tagged","meta":{"tag":[{"system":"http://ignixa.io/fhir/CodeSystem/test-isolation","code":"run-1"}]},"status":"final","code":{"text":"Glucose"}}
            """;

        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.CodeSystemFallback, tagged);

        // Assert
        manifest.Mutations.ShouldBeEmpty();
        resource["meta"]!["tag"]![0]!["system"]!.GetValue<string>().ShouldBe("http://ignixa.io/fhir/CodeSystem/test-isolation");
    }

    [Fact]
    public void GivenContainedResourceWithSecurityLabel_WhenCodeSystemFallbackForced_ThenNestedMetaUntouched()
    {
        // Arrange
        const string container = """
            {"resourceType":"Observation","id":"outer","contained":[{"resourceType":"Patient","id":"p1","meta":{"security":[{"system":"http://terminology.hl7.org/CodeSystem/v3-Confidentiality","code":"R"}]}}],"status":"final","code":{"text":"Glucose"}}
            """;

        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.CodeSystemFallback, container);

        // Assert
        manifest.Mutations.ShouldBeEmpty();
        resource["contained"]![0]!["meta"]!["security"]![0]!["system"]!.GetValue<string>()
            .ShouldBe("http://terminology.hl7.org/CodeSystem/v3-Confidentiality");
    }

    [Fact]
    public void GivenCorrectedStatusForced_WhenApplied_ThenFinalBecomesCorrected()
    {
        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.CorrectedStatus);

        // Assert
        MutationRecord record = SingleRecord(manifest, FaultKind.CorrectedStatus, "data-quality.correctedStatus", "Observation.status");
        record.Before.ShouldBe("final");
        record.After.ShouldBe("corrected");
        resource["status"]!.GetValue<string>().ShouldBe("corrected");
    }

    [Fact]
    public void GivenCorrectedStatusForcedOnPatient_WhenApplied_ThenNothingChanges()
    {
        // Arrange
        const string Patient = """{"resourceType":"Patient","id":"p-1","active":true}""";

        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.CorrectedStatus, Patient);

        // Assert
        manifest.Mutations.ShouldBeEmpty();
        resource.ToJsonString().ShouldBe(JsonNode.Parse(Patient)!.ToJsonString());
    }

    [Fact]
    public void GivenEverySupportedFaultAtRateZero_WhenApplied_ThenNothingChanges()
    {
        // Arrange
        var pipeline = new DataQualityPipeline(Seed, Schema, DataQualityPipeline.SupportedFaults.ToDictionary(fault => fault, _ => 0.0), localCodeSystem: LocalSystem);
        ResourceJsonNode resource = ResourceJsonNode.Parse(Observation);

        // Act
        MutationManifest manifest = pipeline.Apply(resource);

        // Assert
        manifest.Mutations.ShouldBeEmpty();
        resource.MutableNode().ToJsonString().ShouldBe(JsonNode.Parse(Observation)!.ToJsonString());
    }

    [Fact]
    public void GivenRatedFaultsAtScaleZero_WhenApplied_ThenNothingChanges()
    {
        // Arrange
        var pipeline = new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.UnitVariant] = 1 }, scale: 0);
        ResourceJsonNode resource = ResourceJsonNode.Parse(Observation);

        // Act / Assert
        pipeline.Apply(resource).Mutations.ShouldBeEmpty();
    }

    [Fact]
    public void GivenSameSeed_WhenAppliedTwice_ThenIdenticalOutputAndManifests()
    {
        // Arrange
        Dictionary<FaultKind, double> rates = DataQualityPipeline.SupportedFaults.ToDictionary(fault => fault, _ => 0.3);

        // Act
        (string[] firstJson, string[] firstManifests) = Run(new DataQualityPipeline(Seed, Schema, rates, localCodeSystem: LocalSystem), 200);
        (string[] secondJson, string[] secondManifests) = Run(new DataQualityPipeline(Seed, Schema, Reversed(rates), localCodeSystem: LocalSystem), 200);

        // Assert
        secondJson.ShouldBe(firstJson);
        secondManifests.ShouldBe(firstManifests);
        firstManifests.ShouldContain(manifest => manifest.Contains("data-quality.", StringComparison.Ordinal));
    }

    [Fact]
    public void GivenOtherSeed_WhenApplied_ThenOutputDiffers()
    {
        // Arrange
        Dictionary<FaultKind, double> rates = new() { [FaultKind.UnitVariant] = 0.5 };

        // Act
        (string[] first, _) = Run(new DataQualityPipeline(Seed, Schema, rates), 200);
        (string[] second, _) = Run(new DataQualityPipeline(Seed + 1, Schema, rates), 200);

        // Assert
        first.ShouldNotBe(second);
    }

    [Fact]
    public void GivenAnotherFaultsRateChanged_WhenApplied_ThenResourcesHitByAFaultUnchanged()
    {
        // Arrange
        var low = new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.UnitVariant] = 0.3, [FaultKind.CorrectedStatus] = 0.1 });
        var high = new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.UnitVariant] = 0.3, [FaultKind.CorrectedStatus] = 0.9 });

        // Act
        string[] hitLow = HitBy(low, FaultKind.UnitVariant, 500);
        string[] hitHigh = HitBy(high, FaultKind.UnitVariant, 500);

        // Assert
        hitHigh.ShouldBe(hitLow);
        hitLow.Length.ShouldBeInRange(100, 200);
        HitBy(high, FaultKind.CorrectedStatus, 500).Length.ShouldBeGreaterThan(HitBy(low, FaultKind.CorrectedStatus, 500).Length);
    }

    [Fact]
    public void GivenCompetingFaultsOnOneValue_WhenForced_ThenTheLowerFaultWins()
    {
        // Arrange
        var pipeline = new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.FloatNoise] = 1, [FaultKind.SentinelValue] = 1 });
        ResourceJsonNode resource = ResourceJsonNode.Parse(Observation);

        // Act
        MutationManifest manifest = pipeline.Apply(resource);

        // Assert
        manifest.Mutations.ShouldHaveSingleItem().Fault.ShouldBe(FaultKind.SentinelValue);
        resource.MutableNode()["valueQuantity"]!["value"]!.ToJsonString().ShouldBe("999999");
    }

    [Fact]
    public void GivenFaultsOverlappingInBothDirections_WhenForced_ThenEarlierChangesWinAndUnrelatedFaultsApply()
    {
        // Arrange: MissingUnit's quantity contains UnitVariant's unit; CodeSystemFallback's system lies within FreeTextCode's concept.
        FaultKind[] faults = [FaultKind.UnitVariant, FaultKind.MissingUnit, FaultKind.FreeTextCode, FaultKind.CodeSystemFallback, FaultKind.CorrectedStatus];
        var pipeline = new DataQualityPipeline(Seed, Schema, faults.ToDictionary(fault => fault, _ => 1.0), localCodeSystem: LocalSystem);
        ResourceJsonNode resource = ResourceJsonNode.Parse(Observation);

        // Act
        MutationManifest manifest = pipeline.Apply(resource);

        // Assert
        manifest.Mutations.Select(record => record.Fault).ShouldBe([FaultKind.UnitVariant, FaultKind.FreeTextCode, FaultKind.CorrectedStatus]);
        JsonObject json = resource.MutableNode();
        json["valueQuantity"]!["unit"]!.GetValue<string>().ShouldBeOneOf("MMOL/L", "mmol/l");
        json["valueQuantity"]!["code"]!.GetValue<string>().ShouldBe("mmol/L");
        json["code"]!.ToJsonString().ShouldBe("""{"text":"Glucose in blood"}""");
        json["status"]!.GetValue<string>().ShouldBe("corrected");
    }

    [Fact]
    public void GivenElementTreeMaterializedThenValueQuantityRemoved_WhenMissingUnitForced_ThenNoRecordForTheRemovedQuantity()
    {
        // Arrange
        var pipeline = new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.MissingUnit] = 1 });
        ResourceJsonNode resource = ResourceJsonNode.Parse(Observation);
        resource.ToElement(Schema).Children("valueQuantity").ShouldHaveSingleItem();
        resource.MutableNode().Remove("valueQuantity");

        // Act
        MutationManifest manifest = pipeline.Apply(resource);

        // Assert
        manifest.Mutations.ShouldNotContain(record => record.Path == "Observation.valueQuantity");
        manifest.Mutations.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(FhirVersion.R5)]
    [InlineData(FhirVersion.Stu3)]
    public void GivenResourceTaggedWithAnotherFhirVersion_WhenApplied_ThenThrows(FhirVersion version)
    {
        // Arrange
        var pipeline = new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.CorrectedStatus] = 1 });
        var resource = new ResourceJsonNode(JsonNode.Parse(Observation)!.AsObject(), version);

        // Act / Assert
        Should.Throw<ArgumentException>(() => pipeline.Apply(resource)).Message.ShouldContain(version.ToString());
        resource.MutableNode()["status"]!.GetValue<string>().ShouldBe("final");
    }

    [Theory]
    [InlineData(FhirVersion.R4)]
    [InlineData(FhirVersion.Unspecified)]
    public void GivenResourceTaggedWithSchemaOrUnspecifiedVersion_WhenApplied_ThenFaultsApply(FhirVersion version)
    {
        // Arrange
        var pipeline = new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.CorrectedStatus] = 1 });
        var resource = new ResourceJsonNode(JsonNode.Parse(Observation)!.AsObject(), version);

        // Act / Assert
        pipeline.Apply(resource).Mutations.ShouldHaveSingleItem().Fault.ShouldBe(FaultKind.CorrectedStatus);
    }

    [Theory]
    [InlineData("2025-01-02Totally-invalid")]
    [InlineData("2025-01-02T10:00")]
    [InlineData("T")]
    public void GivenDateTimeNotInFhirLexicalForm_WhenReducedDatePrecisionForcedWithAnEarlierFault_ThenDateTimeUntouchedAndEarlierFaultRecorded(string dateTime)
    {
        // Arrange
        string json = Observation.Replace("2024-03-05T08:30:00Z", dateTime, StringComparison.Ordinal);
        var pipeline = new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.MissingUnit] = 1, [FaultKind.ReducedDatePrecision] = 1 });
        ResourceJsonNode resource = ResourceJsonNode.Parse(json);

        // Act
        MutationManifest manifest = pipeline.Apply(resource);

        // Assert
        manifest.Mutations.ShouldHaveSingleItem().Fault.ShouldBe(FaultKind.MissingUnit);
        resource.MutableNode()["effectiveDateTime"]!.GetValue<string>().ShouldBe(dateTime);
        resource.MutableNode()["valueQuantity"]!.ToJsonString().ShouldBe("""{"value":7.1}""");
    }

    [Theory]
    [InlineData("2024-03-05T08:30:00+14:00")]
    [InlineData("2024-03-05T23:59:60.123-05:30")]
    public void GivenDateTimeWithOffsetOrFraction_WhenReducedDatePrecisionForced_ThenReducedToItsDate(string dateTime)
    {
        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.ReducedDatePrecision, Observation.Replace("2024-03-05T08:30:00Z", dateTime, StringComparison.Ordinal));

        // Assert
        manifest.Mutations.ShouldHaveSingleItem().After.ShouldBe("2024-03-05");
        resource["effectiveDateTime"]!.GetValue<string>().ShouldBe("2024-03-05");
    }

    [Theory]
    [InlineData("2025-02-29T10:00:00Z")]
    [InlineData("2024-04-31T10:00:00Z")]
    public void GivenDateTimeOnAnImpossibleCalendarDate_WhenReducedDatePrecisionForcedWithAnEarlierFault_ThenDateTimeUntouchedAndEarlierFaultRecorded(string dateTime)
    {
        // Arrange
        string json = Observation.Replace("2024-03-05T08:30:00Z", dateTime, StringComparison.Ordinal);
        var pipeline = new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.MissingUnit] = 1, [FaultKind.ReducedDatePrecision] = 1 });
        ResourceJsonNode resource = ResourceJsonNode.Parse(json);

        // Act
        MutationManifest manifest = pipeline.Apply(resource);

        // Assert
        manifest.Mutations.ShouldHaveSingleItem().Fault.ShouldBe(FaultKind.MissingUnit);
        resource.MutableNode()["effectiveDateTime"]!.GetValue<string>().ShouldBe(dateTime);
    }

    [Fact]
    public void GivenDateTimeOnALeapDay_WhenReducedDatePrecisionForced_ThenReducedToItsDate()
    {
        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.ReducedDatePrecision, Observation.Replace("2024-03-05T08:30:00Z", "2024-02-29T10:00:00Z", StringComparison.Ordinal));

        // Assert
        manifest.Mutations.ShouldHaveSingleItem().After.ShouldBe("2024-02-29");
        resource["effectiveDateTime"]!.GetValue<string>().ShouldBe("2024-02-29");
    }

    [Fact]
    public void GivenDecimalWhoseNoiseOverflows_WhenFloatNoiseForced_ThenNothingChanges()
    {
        // Arrange
        string json = Observation.Replace("\"value\": 7.1", "\"value\": 1.7976931348623157E+308", StringComparison.Ordinal);

        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.FloatNoise, json);

        // Assert
        manifest.Mutations.ShouldBeEmpty();
        resource["valueQuantity"]!["value"]!.ToJsonString().ShouldBe("1.7976931348623157E+308");
    }

    [Fact]
    public void GivenQuantityWithoutNumericValue_WhenMissingUnitForced_ThenNothingChanges()
    {
        // Arrange
        string json = Observation.Replace("\"value\": 7.1, ", string.Empty, StringComparison.Ordinal);

        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.MissingUnit, json);

        // Assert
        manifest.Mutations.ShouldBeEmpty();
        resource["valueQuantity"]!["unit"]!.GetValue<string>().ShouldBe("mmol/L");
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"code\": \"\", ")]
    [InlineData("\"code\": \" \\t\", ")]
    public void GivenCodingWithoutCode_WhenCodeSystemFallbackForced_ThenNothingChanges(string code)
    {
        // Arrange
        string json = Observation.Replace("\"code\": \"2345-7\", ", code, StringComparison.Ordinal);

        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.CodeSystemFallback, json);

        // Assert
        manifest.Mutations.ShouldBeEmpty();
        resource["code"]!["coding"]![0]!["system"]!.GetValue<string>().ShouldBe("http://loinc.org");
    }

    [Fact]
    public void GivenNonStringResourceType_WhenApplied_ThenThrowsArgumentException()
    {
        // Arrange
        var pipeline = new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.CorrectedStatus] = 1 });
        var resource = new ResourceJsonNode(new JsonObject { ["resourceType"] = 42, ["id"] = "x", ["status"] = "final" });

        // Act / Assert
        Should.Throw<ArgumentException>(() => pipeline.Apply(resource)).Message.ShouldContain("42");
    }

    [Theory]
    [InlineData(FaultKind.ImplausibleValue)]
    [InlineData(FaultKind.DroppedOptionalLink)]
    [InlineData(FaultKind.ExactDuplicate)]
    [InlineData(FaultKind.DuplicateIdentifier)]
    [InlineData(FaultKind.BoilerplateNarrative)]
    public void GivenFaultNotApplicableToOneResource_WhenConstructed_ThenThrows(FaultKind fault) =>
        Should.Throw<ArgumentException>(() => new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [fault] = 0.1 }))
            .Message.ShouldContain(fault.ToString());

    [Theory]
    [InlineData(15)]
    [InlineData(999)]
    [InlineData(-1)]
    public void GivenUndefinedFaultKind_WhenConstructed_ThenThrowsArgumentOutOfRangeNamingItUnknown(int value)
    {
        // Act
        var exception = Should.Throw<ArgumentOutOfRangeException>(
            () => new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [(FaultKind)value] = 0.1 }));

        // Assert
        exception.ParamName.ShouldBe("rates");
        exception.ActualValue.ShouldBe((FaultKind)value);
        exception.Message.ShouldContain("Unknown data-quality fault");
        exception.Message.ShouldNotContain("cohort engine");
    }

    [Fact]
    public void GivenRatesThatCanBeEnumeratedOnce_WhenConstructed_ThenFaultsApply()
    {
        // Arrange
        var rates = new SingleEnumerationRates(new Dictionary<FaultKind, double> { [FaultKind.CorrectedStatus] = 1, [FaultKind.UnitVariant] = 0 });
        var pipeline = new DataQualityPipeline(Seed, Schema, rates);
        ResourceJsonNode resource = ResourceJsonNode.Parse(Observation);

        // Act
        MutationManifest manifest = pipeline.Apply(resource);

        // Assert
        rates.Enumerations.ShouldBe(1);
        manifest.Mutations.ShouldHaveSingleItem().Fault.ShouldBe(FaultKind.CorrectedStatus);
    }

    [Fact]
    public void GivenCodeSystemFallbackRatedAtScaleZero_WhenConstructedWithoutLocalSystem_ThenSucceeds() =>
        Should.NotThrow(() => new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.CodeSystemFallback] = 0.5 }, scale: 0));

    [Theory]
    [InlineData("""{"resourceType":"Observation","id":42,"status":"final"}""", "42")]
    [InlineData("""{"resourceType":"Observation","id":{"value":"x"},"status":"final"}""", "{\"value\":\"x\"}")]
    [InlineData("""{"resourceType":"Observation","id":"","status":"final"}""", "\"\"")]
    public void GivenIdThatIsNotANonEmptyString_WhenApplied_ThenThrowsArgumentExceptionNamingIt(string json, string shown)
    {
        // Arrange
        var pipeline = new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.CorrectedStatus] = 1 });
        ResourceJsonNode resource = ResourceJsonNode.Parse(json);

        // Act
        var exception = Should.Throw<ArgumentException>(() => pipeline.Apply(resource));

        // Assert
        exception.ShouldBeOfType<ArgumentException>();
        exception.ParamName.ShouldBe("resource");
        exception.Message.ShouldContain(shown);
        resource.MutableNode()["status"]!.GetValue<string>().ShouldBe("final");
    }

    [Fact]
    public void GivenEveryFaultKind_WhenClassified_ThenSupportedOrRejected()
    {
        // Act
        FaultKind[] rejected =
        [
            .. Enum.GetValues<FaultKind>().Where(fault =>
                Record.Exception(() => new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [fault] = 0.1 }, localCodeSystem: LocalSystem)) is ArgumentException),
        ];

        // Assert
        rejected.ShouldBe([FaultKind.ImplausibleValue, FaultKind.DroppedOptionalLink, FaultKind.ExactDuplicate, FaultKind.DuplicateIdentifier, FaultKind.BoilerplateNarrative]);
        DataQualityPipeline.SupportedFaults.ShouldBe(Enum.GetValues<FaultKind>().Except(rejected));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    [InlineData(double.NaN)]
    public void GivenRateOutsideUnitInterval_WhenConstructed_ThenThrows(double rate) =>
        Should.Throw<ArgumentOutOfRangeException>(() => new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.MissingUnit] = rate }));

    [Theory]
    [InlineData(-1)]
    [InlineData(double.PositiveInfinity)]
    public void GivenInvalidScale_WhenConstructed_ThenThrows(double scale) =>
        Should.Throw<ArgumentOutOfRangeException>(() => new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double>(), scale));

    [Fact]
    public void GivenCodeSystemFallbackRatedWithoutLocalSystem_WhenConstructed_ThenThrows()
    {
        // Arrange
        var rates = new Dictionary<FaultKind, double> { [FaultKind.CodeSystemFallback] = 0.1 };

        // Act / Assert
        Should.Throw<ArgumentException>(() => new DataQualityPipeline(Seed, Schema, rates)).ParamName.ShouldBe("localCodeSystem");
        Should.Throw<ArgumentException>(() => new DataQualityPipeline(Seed, Schema, rates, localCodeSystem: new Uri("codes", UriKind.Relative)));
    }

    [Fact]
    public void GivenResourceWithoutId_WhenApplied_ThenThrows()
    {
        // Arrange
        var pipeline = new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.UnitVariant] = 1 });

        // Act / Assert
        Should.Throw<ArgumentException>(() => pipeline.Apply(ResourceJsonNode.Parse("""{"resourceType":"Observation","status":"final"}""")));
    }

    [Theory]
    [InlineData("NotAResource")]
    [InlineData("observation")]
    [InlineData("no-such/Observation")]
    public void GivenResourceTypeUnknownToSchema_WhenApplied_ThenThrows(string resourceType)
    {
        // Arrange
        var pipeline = new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [FaultKind.CorrectedStatus] = 1 });
        var resource = ResourceJsonNode.Parse($$"""{"resourceType":"{{resourceType}}","id":"x","status":"final"}""");

        // Act / Assert
        Should.Throw<ArgumentException>(() => pipeline.Apply(resource)).Message.ShouldContain(resourceType);
    }

    [Fact]
    public void GivenAppliedFault_WhenManifestSerialized_ThenFaultIsNamedByCategoryOnly()
    {
        // Arrange
        (_, MutationManifest manifest) = Force(FaultKind.CorrectedStatus);

        // Act
        string json = manifest.ToJson();

        // Assert
        json.ShouldContain("\"category\": \"data-quality.correctedStatus\"");
        json.ShouldNotContain("fault", Case.Insensitive);
    }

    [Theory]
    [InlineData(FaultKind.CodeSystemFallback)]
    [InlineData(FaultKind.FreeTextCode)]
    public void GivenConditionWithRequiredBoundStatuses_WhenCodingFaultForced_ThenOnlyTheConditionCodeChanges(FaultKind fault)
    {
        for (int i = 0; i < 30; i++)
        {
            // Arrange
            JsonObject original = Condition($"condition-{i}", "\"abatementDateTime\": \"2024-03-05\",");

            // Act
            (JsonObject resource, MutationManifest manifest) = Force(fault, original.ToJsonString());

            // Assert
            manifest.Mutations.ShouldHaveSingleItem().Path.ShouldStartWith("Condition.code");
            resource["clinicalStatus"]!.ToJsonString().ShouldBe(original["clinicalStatus"]!.ToJsonString());
            resource["verificationStatus"]!.ToJsonString().ShouldBe(original["verificationStatus"]!.ToJsonString());
        }
    }

    [Theory]
    [InlineData("Age", "{ \"value\": 52, \"unit\": \"years\", \"system\": \"http://unitsofmeasure.org\", \"code\": \"a\" }")]
    [InlineData("Count", "{ \"value\": 3, \"system\": \"http://unitsofmeasure.org\", \"code\": \"1\" }")]
    [InlineData("Distance", "{ \"value\": 12, \"unit\": \"km\", \"system\": \"http://unitsofmeasure.org\", \"code\": \"km\" }")]
    public void GivenQuantityTypeWhoseInvariantNeedsAUnit_WhenMissingUnitForced_ThenNothingChanges(string type, string quantity)
    {
        // Arrange
        JsonObject original = Condition("condition-1", $$"""
            "extension": [ { "url": "http://example.org/measure", "value{{type}}": {{quantity}} } ],
            """);

        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.MissingUnit, original.ToJsonString());

        // Assert
        manifest.Mutations.ShouldBeEmpty();
        resource.ToJsonString().ShouldBe(original.ToJsonString());
    }

    [Fact]
    public void GivenOnsetAge_WhenMissingUnitForced_ThenNothingChanges()
    {
        // Arrange
        JsonObject original = Condition("condition-1", """
            "onsetAge": { "value": 52, "unit": "years", "system": "http://unitsofmeasure.org", "code": "a" },
            """);

        // Act
        (JsonObject resource, MutationManifest manifest) = Force(FaultKind.MissingUnit, original.ToJsonString());

        // Assert
        manifest.Mutations.ShouldBeEmpty();
        resource.ToJsonString().ShouldBe(original.ToJsonString());
    }

    [Fact]
    public void GivenDuration_WhenMissingUnitForced_ThenTheUnitIsDropped()
    {
        // Arrange
        JsonObject original = Condition("condition-1", """
            "extension": [ { "url": "http://example.org/measure", "valueDuration": { "value": 2, "unit": "h", "system": "http://unitsofmeasure.org", "code": "h" } } ],
            """);

        // Act
        (JsonObject resource, _) = Force(FaultKind.MissingUnit, original.ToJsonString());

        // Assert
        resource["extension"]![0]!["valueDuration"]!.ToJsonString().ShouldBe("""{"value":2}""");
    }

    [Theory]
    [InlineData(FaultKind.UnitVariant)]
    [InlineData(FaultKind.MissingUnit)]
    [InlineData(FaultKind.SentinelValue)]
    [InlineData(FaultKind.FloatNoise)]
    public void GivenRange_WhenQuantityFaultForced_ThenItsBoundsStayComparable(FaultKind fault)
    {
        // Arrange
        JsonObject original = Condition("condition-1", """
            "onsetRange": {
              "low": { "value": 5, "unit": "mg/dL", "system": "http://unitsofmeasure.org", "code": "mg/dL" },
              "high": { "value": 5, "unit": "mg/dL", "system": "http://unitsofmeasure.org", "code": "mg/dL" }
            },
            """);

        // Act
        (JsonObject resource, MutationManifest manifest) = Force(fault, original.ToJsonString());

        // Assert
        manifest.Mutations.ShouldBeEmpty();
        resource.ToJsonString().ShouldBe(original.ToJsonString());
    }

    [Theory]
    [InlineData("\"start\": \"2024-03-05T08:30:00Z\", \"end\": \"2024-03-05T09:30:00Z\"", false)]
    [InlineData("\"start\": \"2024-03-05T08:30:00Z\"", true)]
    public void GivenPeriod_WhenReducedDatePrecisionForced_ThenOnlyAnOpenPeriodChanges(string bounds, bool changes)
    {
        // Arrange
        JsonObject original = Condition("condition-1", $$""" "onsetPeriod": { {{bounds}} }, """);

        // Act
        (_, MutationManifest manifest) = Force(FaultKind.ReducedDatePrecision, original.ToJsonString());

        // Assert
        manifest.Mutations.Select(record => record.Path).ShouldBe(changes ? ["Condition.onsetPeriod.start"] : []);
    }

    [Theory]
    [InlineData("""{"extension":[{"url":"http://example.org/count","valueCount":{"value":3,"system":"http://unitsofmeasure.org","code":"1"}}]}""", false)]
    [InlineData("""{"prediction":[{"probabilityDecimal":100}]}""", false)]
    [InlineData("""{"prediction":[{"probabilityDecimal":99.5}]}""", true)]
    public void GivenDecimalWithAnInvariant_WhenFloatNoiseForced_ThenItChangesOnlyWhenTheInvariantHolds(string elements, bool changes)
    {
        // Arrange
        JsonObject risk = JsonNode.Parse(elements)!.AsObject();
        risk["resourceType"] = "RiskAssessment";
        risk["id"] = "risk-1";
        risk["status"] = "final";
        risk["subject"] = new JsonObject { ["reference"] = "Patient/p1" };

        // Act
        (_, MutationManifest manifest) = Force(FaultKind.FloatNoise, risk.ToJsonString());

        // Assert
        manifest.Mutations.Count.ShouldBe(changes ? 1 : 0);
    }

    private static JsonObject Condition(string id, string elements) => JsonNode.Parse($$"""
        {
          "resourceType": "Condition",
          "id": "{{id}}",
          {{elements}}
          "clinicalStatus": { "coding": [ { "system": "http://terminology.hl7.org/CodeSystem/condition-clinical", "code": "resolved", "display": "Resolved" } ] },
          "verificationStatus": { "coding": [ { "system": "http://terminology.hl7.org/CodeSystem/condition-ver-status", "code": "confirmed", "display": "Confirmed" } ] },
          "code": { "coding": [ { "system": "http://snomed.info/sct", "code": "195967001", "display": "Asthma" } ], "text": "Asthma" },
          "subject": { "reference": "Patient/p1" }
        }
        """)!.AsObject();

    private static (JsonObject Resource, MutationManifest Manifest) Force(FaultKind fault, string json = Observation)
    {
        var pipeline = new DataQualityPipeline(Seed, Schema, new Dictionary<FaultKind, double> { [fault] = 1 }, localCodeSystem: LocalSystem);
        ResourceJsonNode resource = ResourceJsonNode.Parse(json);
        MutationManifest manifest = pipeline.Apply(resource);
        return (resource.MutableNode(), manifest);
    }

    private static MutationRecord SingleRecord(MutationManifest manifest, FaultKind fault, string category, string path)
    {
        MutationRecord record = manifest.Mutations.ShouldHaveSingleItem();
        record.Fault.ShouldBe(fault);
        record.Category.ShouldBe(category);
        record.Path.ShouldBe(path);
        return record;
    }

    private static (string[] Json, string[] Manifests) Run(DataQualityPipeline pipeline, int count)
    {
        var json = new string[count];
        var manifests = new string[count];
        for (int i = 0; i < count; i++)
        {
            ResourceJsonNode resource = ResourceJsonNode.Parse(Observation.Replace("obs-1", $"obs-{i}", StringComparison.Ordinal));
            manifests[i] = pipeline.Apply(resource).ToJson();
            json[i] = resource.MutableNode().ToJsonString();
        }

        return (json, manifests);
    }

    private static string[] HitBy(DataQualityPipeline pipeline, FaultKind fault, int count) =>
    [
        .. Enumerable.Range(0, count)
            .Select(i => ResourceJsonNode.Parse(Observation.Replace("obs-1", $"obs-{i}", StringComparison.Ordinal)))
            .Select(resource => pipeline.Apply(resource))
            .Where(manifest => manifest.Mutations.Any(record => record.Fault == fault))
            .Select(manifest => manifest.ResourceId),
    ];

    private static Dictionary<FaultKind, double> Reversed(Dictionary<FaultKind, double> rates) =>
        rates.Reverse().ToDictionary(rate => rate.Key, rate => rate.Value);

    // Rates whose second enumeration fails, as a lazily computed or one-shot source would.
    private sealed class SingleEnumerationRates(Dictionary<FaultKind, double> inner) : IReadOnlyDictionary<FaultKind, double>
    {
        public int Enumerations { get; private set; }

        public int Count => inner.Count;

        public IEnumerable<FaultKind> Keys => inner.Keys;

        public IEnumerable<double> Values => inner.Values;

        public double this[FaultKind key] => inner[key];

        public bool ContainsKey(FaultKind key) => inner.ContainsKey(key);

        public bool TryGetValue(FaultKind key, out double value) => inner.TryGetValue(key, out value);

        public IEnumerator<KeyValuePair<FaultKind, double>> GetEnumerator()
        {
            Enumerations++;
            return Enumerations == 1 ? inner.GetEnumerator() : throw new InvalidOperationException("The rates were enumerated twice.");
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
