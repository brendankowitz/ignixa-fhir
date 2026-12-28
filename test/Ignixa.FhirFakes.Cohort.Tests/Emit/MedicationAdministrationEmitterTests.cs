// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Text;
using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Emit;

public class MedicationAdministrationEmitterTests
{
    private const string Profile = "http://example.org/fhir/StructureDefinition/medication-administration";
    private const string IdentifierSystem = "http://example.org/fhir/identifier/medication-administration";
    private const string Category = "\"category\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/medication-admin-category\",\"code\":\"inpatient\"}]}";

    private static readonly DosageTemplate SingleDose = new(1000, "mg", "26643006", "421521009", "Q6H", dosesPerDay: 4, infusionMinutes: null, rate: null, rateUnit: null);

    private static readonly DosageTemplate Infusion = new(0.5, "g", "47625008", "422145002", "Q8H", dosesPerDay: 3, infusionMinutes: 30, rate: 1.25, rateUnit: "g/h");

    private static readonly MedicationAdministrationValues[] Rows =
    [
        new(
            "0193a000-0000-8000-8000-000000000001",
            "fixture-patient-01-01",
            new MedicationConcept("161", "acetaminophen", System: null),
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000bb",
            1_700_000_000,
            EffectiveEnd: null,
            "0193a000-0000-8000-8000-0000000000ee",
            Dosage: SingleDose),
        new("admin-\"2\"", "admin \"2\"\\\tµ", new MedicationConcept("med\\2\tµ", "x\ty", "http://example.org/fhir/CodeSystem/drug"), "0193a000-0000-8000-8000-0000000000aa", "enc\n\u0001\u007f", 1_720_000_000, 1_720_003_600, RequestId: null, Dosage: Infusion),
        new("admin-3", "fixture-patient-01-03", new MedicationConcept(Code: null, "piperacillin / tazobactam", System: null), "0193a000-0000-8000-8000-0000000000aa", "enc-3", 1_704_067_200, 1_704_067_200, "rx-3"),
    ];

    [Fact]
    public void GivenRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(EmitterGoldens.Path("golden-medication-administration.ndjson"), Emit(icu: false));

    [Fact]
    public void GivenIcuRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(EmitterGoldens.Path("golden-icu-medication-administration.ndjson"), Emit(icu: true));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GivenOutput_WhenParsed_ThenPinnedKeyOrderWithDateTimeOrPeriodOptionalRequestAndDosage(bool icu)
    {
        // Act
        List<string[]> keys = [.. EmitterGoldens.Lines(Emit(icu)).Select(EmitterGoldens.KeysOf)];

        // Assert
        string[] head = ["resourceType", "id", "meta", "identifier", "status", .. icu ? new[] { "category" } : [], "medicationCodeableConcept", "subject", "context"];
        keys.Count.ShouldBe(Rows.Length);
        keys[0].ShouldBe([.. head, "effectiveDateTime", "request", "dosage"]);
        keys[1].ShouldBe([.. head, "effectivePeriod", "dosage"]);
        keys[2].ShouldBe([.. head, "effectivePeriod", "request"]);
    }

    [Fact]
    public void GivenEscapedStrings_WhenParsed_ThenRoundTripExactly()
    {
        // Act
        List<JsonElement> roots = [.. EmitterGoldens.Lines(Emit(icu: true)).Select(EmitterGoldens.ParseRoot)];

        // Assert
        for (int i = 0; i < Rows.Length; i++)
        {
            roots[i].GetProperty("id").GetString().ShouldBe(Rows[i].Id);
            roots[i].GetProperty("identifier")[0].GetProperty("system").GetString().ShouldBe(IdentifierSystem);
            roots[i].GetProperty("identifier")[0].GetProperty("value").GetString().ShouldBe(Rows[i].IdentifierValue);
            roots[i].GetProperty("context").GetProperty("reference").GetString().ShouldBe($"Encounter/{Rows[i].EncounterId}");
        }

        JsonElement coding = roots[1].GetProperty("medicationCodeableConcept").GetProperty("coding")[0];
        coding.GetProperty("code").GetString().ShouldBe(Rows[1].Medication.Code);
        coding.GetProperty("display").GetString().ShouldBe(Rows[1].Medication.Display);
    }

    [Fact]
    public void GivenDateTimeRow_WhenEmitted_ThenCompactObjectWithoutTrailingNewline()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new MedicationAdministrationEmitter(Profile, IdentifierSystem, icu: false).Write(in Rows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"MedicationAdministration\",\"id\":\"0193a000-0000-8000-8000-000000000001\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/medication-administration\"]}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/medication-administration\",\"value\":\"fixture-patient-01-01\"}]," +
            "\"status\":\"completed\"," +
            "\"medicationCodeableConcept\":{\"coding\":[{\"system\":\"http://www.nlm.nih.gov/research/umls/rxnorm\",\"code\":\"161\"}]}," +
            "\"subject\":{\"reference\":\"Patient/0193a000-0000-8000-8000-0000000000aa\"}," +
            "\"context\":{\"reference\":\"Encounter/0193a000-0000-8000-8000-0000000000bb\"}," +
            "\"effectiveDateTime\":\"2023-11-14T17:13:20-05:00\"," +
            "\"request\":{\"reference\":\"MedicationRequest/0193a000-0000-8000-8000-0000000000ee\"}," +
            "\"dosage\":" + Encoding.UTF8.GetString(SingleDose.AdministrationDosage) + "}");
    }

    [Fact]
    public void GivenIcuInfusion_WhenEmitted_ThenInpatientCategoryDisplayedCodingPeriodAndRatedDosage()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();
        MedicationAdministrationValues row = Rows[1] with { EncounterId = "enc-2", Medication = new MedicationConcept("161", "acetaminophen", System: null) };

        // Act
        new MedicationAdministrationEmitter(Profile, IdentifierSystem, icu: true).Write(in row, output);

        // Assert
        string json = Encoding.UTF8.GetString(output.WrittenSpan);
        json.ShouldContain(
            "\"status\":\"completed\"," + Category + "," +
            "\"medicationCodeableConcept\":{\"coding\":[{\"system\":\"http://www.nlm.nih.gov/research/umls/rxnorm\",\"code\":\"161\",\"display\":\"acetaminophen\"}]},");
        json.ShouldEndWith(
            "\"context\":{\"reference\":\"Encounter/enc-2\"}," +
            "\"effectivePeriod\":{\"start\":\"2024-07-03T05:46:40-04:00\",\"end\":\"2024-07-03T06:46:40-04:00\"}," +
            "\"dosage\":" + Encoding.UTF8.GetString(Infusion.IcuAdministrationDosage) + "}");
    }

    [Fact]
    public void GivenPeriodEndingBeforeStart_WhenEmitted_ThenThrowsAndWritesNothing()
    {
        // Arrange
        MedicationAdministrationValues row = Rows[1] with { EffectiveEnd = Rows[1].EffectiveStart - 1 };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new MedicationAdministrationEmitter(Profile, IdentifierSystem, icu: false).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain("EffectiveEnd");
        output.WrittenCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("Medication")]
    [InlineData("PatientId")]
    [InlineData("EncounterId")]
    [InlineData("RequestId")]
    public void GivenEmptyString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        MedicationAdministrationValues row = field switch
        {
            "Id" => Rows[0] with { Id = string.Empty },
            "IdentifierValue" => Rows[0] with { IdentifierValue = string.Empty },
            "Medication" => Rows[0] with { Medication = Rows[0].Medication with { Display = string.Empty } },
            "PatientId" => Rows[0] with { PatientId = string.Empty },
            "EncounterId" => Rows[0] with { EncounterId = string.Empty },
            "RequestId" => Rows[0] with { RequestId = string.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var output = new ArrayBufferWriter<byte>();

        // Act
        Should.Throw<ArgumentException>(() => new MedicationAdministrationEmitter(Profile, IdentifierSystem, icu: true).Write(in row, output));

        // Assert
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenExactSizeBuffer_WhenEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange: the worst rows escape every character to six bytes, in every effective, request, code and dosage form.
        string worst = new('\u0001', 16);
        var worstDosage = new DosageTemplate(1e-7, worst, worst, worst, worst, dosesPerDay: 24, infusionMinutes: 1440, rate: 1e6, rateUnit: worst);
        var coded = new MedicationConcept(worst, worst, worst);
        var uncoded = new MedicationConcept(Code: null, worst, System: null);
        MedicationAdministrationValues[] rows =
        [
            .. Rows,
            new(worst, worst, coded, worst, worst, 1_700_000_000, EffectiveEnd: null, worst, Dosage: worstDosage),
            new(worst, worst, coded, worst, worst, 1_700_000_000, 1_800_000_000, worst, Dosage: worstDosage),
            new(worst, worst, coded, worst, worst, 1_700_000_000, 1_800_000_000, worst, Dosage: worstDosage, DoseGiven: new ScaledDecimal(long.MinValue, 18)),
            new(worst, worst, uncoded, worst, worst, 1_700_000_000, EffectiveEnd: null, RequestId: null),
            new(worst, worst, uncoded, worst, worst, 1_700_000_000, 1_800_000_000, RequestId: null),
        ];

        // Act / Assert
        foreach (bool icu in new[] { false, true })
        {
            EmitterGoldens.AssertExactSize(rows, (in MedicationAdministrationValues row, IBufferWriter<byte> output) => new MedicationAdministrationEmitter(Profile, IdentifierSystem, icu).Write(in row, output));
        }
    }

    private static byte[] Emit(bool icu) =>
        EmitterGoldens.Ndjson(Rows, (in MedicationAdministrationValues row, IBufferWriter<byte> output) => new MedicationAdministrationEmitter(Profile, IdentifierSystem, icu).Write(in row, output));
}
