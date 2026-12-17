// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Text;
using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Emit;

public class MedicationRequestEmitterTests
{
    private const string Profile = "http://example.org/fhir/StructureDefinition/medication-request";
    private const string IdentifierSystem = "http://example.org/fhir/identifier/medication-request";

    private static readonly DosageTemplate Dosage = new(1000, "mg", "26643006", "421521009", "Q6H", dosesPerDay: 4, infusionMinutes: null, rate: null, rateUnit: null);

    private static readonly MedicationRequestValues[] Rows =
    [
        new(
            "0193a000-0000-8000-8000-000000000001",
            "fixture-patient-01-01",
            "0193a000-0000-8000-8000-0000000000dd",
            default,
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000bb",
            1_700_000_000),
        new("rx-\"2\"", "order \"2\"\\\tµ", "med\\2\tµ", default, "0193a000-0000-8000-8000-0000000000aa", "enc\n\u0001\u007f", 1_720_000_000,
            Dosage: Dosage, DosageParts: RequestDosageParts.Dose, ValidityEnd: 1_720_086_400),
        new("rx-3", "fixture-patient-01-03", MedicationId: null, new MedicationConcept("161", "acetaminophen", System: null), "patient-3", "enc-3", 1_704_067_200),
        new("rx-4", "fixture-patient-01-04", MedicationId: null, new MedicationConcept("x\"1", "x", "http://example.org/fhir/CodeSystem/drug"), "patient-4", "enc-4", 1_704_067_200),
        new("rx-5", "fixture-patient-01-05", MedicationId: null, new MedicationConcept(Code: null, "piperacillin / tazobactam", System: null), "patient-5", "enc-5", 1_704_067_200),
    ];

    [Fact]
    public void GivenRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(EmitterGoldens.Path("golden-medication-request.ndjson"), Emit());

    [Fact]
    public void GivenOutput_WhenParsed_ThenPinnedKeyOrderWithEitherMedicationFormAndOptionalDosage()
    {
        // Act
        List<string[]> keys = [.. EmitterGoldens.Lines(Emit()).Select(EmitterGoldens.KeysOf)];

        // Assert
        string[] head = ["resourceType", "id", "meta", "identifier", "status", "intent"];
        string[] tail = ["subject", "encounter", "authoredOn"];
        keys.Count.ShouldBe(Rows.Length);
        keys[0].ShouldBe([.. head, "medicationReference", .. tail]);
        keys[1].ShouldBe([.. head, "medicationReference", .. tail, "dosageInstruction", "dispenseRequest"]);
        keys.Skip(2).ShouldAllBe(row => row.SequenceEqual(head.Append("medicationCodeableConcept").Concat(tail)));
    }

    [Fact]
    public void GivenEscapedStrings_WhenParsed_ThenRoundTripExactly()
    {
        // Act
        List<JsonElement> roots = [.. EmitterGoldens.Lines(Emit()).Select(EmitterGoldens.ParseRoot)];

        // Assert
        for (int i = 0; i < Rows.Length; i++)
        {
            roots[i].GetProperty("id").GetString().ShouldBe(Rows[i].Id);
            roots[i].GetProperty("identifier")[0].GetProperty("system").GetString().ShouldBe(IdentifierSystem);
            roots[i].GetProperty("identifier")[0].GetProperty("value").GetString().ShouldBe(Rows[i].IdentifierValue);
            roots[i].GetProperty("encounter").GetProperty("reference").GetString().ShouldBe($"Encounter/{Rows[i].EncounterId}");
            if (Rows[i].MedicationId is { } medication)
            {
                roots[i].GetProperty("medicationReference").GetProperty("reference").GetString().ShouldBe($"Medication/{medication}");
            }
        }

        roots[3].GetProperty("medicationCodeableConcept").GetProperty("coding")[0].GetProperty("code").GetString().ShouldBe("x\"1");
    }

    [Fact]
    public void GivenRow_WhenEmitted_ThenCompactObjectWithoutTrailingNewline()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new MedicationRequestEmitter(Profile, IdentifierSystem).Write(in Rows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"MedicationRequest\",\"id\":\"0193a000-0000-8000-8000-000000000001\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/medication-request\"]}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/medication-request\",\"value\":\"fixture-patient-01-01\"}]," +
            "\"status\":\"completed\",\"intent\":\"order\"," +
            "\"medicationReference\":{\"reference\":\"Medication/0193a000-0000-8000-8000-0000000000dd\"}," +
            "\"subject\":{\"reference\":\"Patient/0193a000-0000-8000-8000-0000000000aa\"}," +
            "\"encounter\":{\"reference\":\"Encounter/0193a000-0000-8000-8000-0000000000bb\"}," +
            "\"authoredOn\":\"2023-11-14T17:13:20-05:00\"}");
    }

    [Fact]
    public void GivenDosageAndValidity_WhenEmitted_ThenOneDosageInstructionAndAValidityPeriodFromTheOrder()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();
        MedicationRequestValues row = Rows[1] with { EncounterId = "enc-2" };

        // Act
        new MedicationRequestEmitter(Profile, IdentifierSystem).Write(in row, output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldEndWith(
            "\"authoredOn\":\"2024-07-03T05:46:40-04:00\"," +
            "\"dosageInstruction\":[" + Encoding.UTF8.GetString(Dosage.RequestInstruction(RequestDosageParts.Dose)) + "]," +
            "\"dispenseRequest\":{\"validityPeriod\":{\"start\":\"2024-07-03T05:46:40-04:00\",\"end\":\"2024-07-04T05:46:40-04:00\"}}}");
    }

    [Theory]
    [InlineData(2, "{\"coding\":[{\"system\":\"http://www.nlm.nih.gov/research/umls/rxnorm\",\"code\":\"161\"}]}")]
    [InlineData(3, "{\"coding\":[{\"system\":\"http://example.org/fhir/CodeSystem/drug\",\"code\":\"x\\\"1\"}]}")]
    [InlineData(4, "{\"text\":\"piperacillin / tazobactam\"}")]
    public void GivenAnInlineMedication_WhenEmitted_ThenCodedInItsSystemWithoutDisplayOrAsTextWithoutACode(int row, string expected)
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new MedicationRequestEmitter(Profile, IdentifierSystem).Write(in Rows[row], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldContain("\"intent\":\"order\",\"medicationCodeableConcept\":" + expected + ",\"subject\":");
    }

    [Fact]
    public void GivenValidityEndingBeforeTheOrder_WhenEmitted_ThenThrowsAndWritesNothing()
    {
        // Arrange
        MedicationRequestValues row = Rows[1] with { ValidityEnd = Rows[1].AuthoredOn - 1 };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new MedicationRequestEmitter(Profile, IdentifierSystem).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain("ValidityEnd");
        output.WrittenCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("MedicationId")]
    [InlineData("PatientId")]
    [InlineData("EncounterId")]
    public void GivenEmptyString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        MedicationRequestValues row = field switch
        {
            "Id" => Rows[0] with { Id = string.Empty },
            "IdentifierValue" => Rows[0] with { IdentifierValue = string.Empty },
            "MedicationId" => Rows[0] with { MedicationId = string.Empty },
            "PatientId" => Rows[0] with { PatientId = string.Empty },
            "EncounterId" => Rows[0] with { EncounterId = string.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new MedicationRequestEmitter(Profile, IdentifierSystem).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain(field);
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenExactSizeBuffer_WhenEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange: the worst rows escape every character to six bytes, in each medication form, with every dosage part.
        string worst = new('\u0001', 16);
        var worstDosage = new DosageTemplate(1e-7, worst, worst, worst, worst, dosesPerDay: 24, infusionMinutes: 1440, rate: 1e6, rateUnit: worst);
        MedicationRequestValues[] rows =
        [
            .. Rows,
            new(worst, worst, worst, default, worst, worst, 1_700_000_000, Dosage: worstDosage, DosageParts: RequestDosageParts.TimingCode | RequestDosageParts.Dose | RequestDosageParts.MaxDose, ValidityEnd: 1_800_000_000),
            new(worst, worst, MedicationId: null, new MedicationConcept(worst, worst, worst), worst, worst, 1_700_000_000),
            new(worst, worst, MedicationId: null, new MedicationConcept(Code: null, worst, worst), worst, worst, 1_700_000_000),
        ];

        // Act / Assert
        EmitterGoldens.AssertExactSize(rows, (in MedicationRequestValues row, IBufferWriter<byte> output) => new MedicationRequestEmitter(Profile, IdentifierSystem).Write(in row, output));
    }

    private static byte[] Emit() =>
        EmitterGoldens.Ndjson(Rows, (in MedicationRequestValues row, IBufferWriter<byte> output) => new MedicationRequestEmitter(Profile, IdentifierSystem).Write(in row, output));
}
