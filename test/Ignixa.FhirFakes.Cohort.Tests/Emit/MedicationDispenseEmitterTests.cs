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

public class MedicationDispenseEmitterTests
{
    private const string Profile = "http://example.org/fhir/StructureDefinition/medication-dispense";
    private const string IdentifierSystem = "http://example.org/fhir/identifier/medication-dispense";

    private static readonly DosageTemplate Dosage = new(1000, "mg", "26643006", "421521009", "Q6H", dosesPerDay: 4, infusionMinutes: null, rate: null, rateUnit: null);

    private static readonly MedicationDispenseValues[] Rows =
    [
        new(
            "0193a000-0000-8000-8000-000000000001",
            "fixture-patient-01-01",
            new MedicationConcept("161", "acetaminophen", System: null),
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000bb",
            "0193a000-0000-8000-8000-0000000000ee",
            1_700_000_000,
            Dosage: Dosage),
        new("disp-\"2\"", "disp \"2\"\\\tµ", new MedicationConcept("med\\2\tµ", "x", "http://example.org/fhir/CodeSystem/drug"), "0193a000-0000-8000-8000-0000000000aa", "enc\n\u0001\u007f", AuthorizingPrescriptionId: null, 1_720_000_000),
        new("disp-3", "fixture-patient-01-03", new MedicationConcept(Code: null, "piperacillin / tazobactam", System: null), "patient-3", "enc-3", "rx-3", 1_704_067_200, Dosage: Dosage, MaxDose: true),
    ];

    [Fact]
    public void GivenRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(EmitterGoldens.Path("golden-medication-dispense.ndjson"), Emit(medicationText: false));

    [Fact]
    public void GivenOutput_WhenParsed_ThenPinnedKeyOrderWithOptionalPrescriptionAndDosage()
    {
        // Act
        List<string[]> keys = [.. EmitterGoldens.Lines(Emit(medicationText: false)).Select(EmitterGoldens.KeysOf)];

        // Assert
        string[] head = ["resourceType", "id", "meta", "identifier", "status", "medicationCodeableConcept", "subject", "context"];
        keys.Count.ShouldBe(Rows.Length);
        keys[0].ShouldBe([.. head, "authorizingPrescription", "whenHandedOver", "dosageInstruction"]);
        keys[1].ShouldBe([.. head, "whenHandedOver"]);
        keys[2].ShouldBe([.. head, "authorizingPrescription", "whenHandedOver", "dosageInstruction"]);
    }

    [Fact]
    public void GivenEscapedStrings_WhenParsed_ThenRoundTripExactly()
    {
        // Act
        List<JsonElement> roots = [.. EmitterGoldens.Lines(Emit(medicationText: false)).Select(EmitterGoldens.ParseRoot)];

        // Assert
        for (int i = 0; i < Rows.Length; i++)
        {
            roots[i].GetProperty("id").GetString().ShouldBe(Rows[i].Id);
            roots[i].GetProperty("identifier")[0].GetProperty("system").GetString().ShouldBe(IdentifierSystem);
            roots[i].GetProperty("identifier")[0].GetProperty("value").GetString().ShouldBe(Rows[i].IdentifierValue);
            roots[i].GetProperty("context").GetProperty("reference").GetString().ShouldBe($"Encounter/{Rows[i].EncounterId}");
        }

        roots[1].GetProperty("medicationCodeableConcept").GetProperty("coding")[0].GetProperty("code").GetString().ShouldBe(Rows[1].Medication.Code);
    }

    [Fact]
    public void GivenRow_WhenEmitted_ThenCompactObjectWithoutTrailingNewline()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new MedicationDispenseEmitter(Profile, IdentifierSystem, medicationText: false).Write(in Rows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"MedicationDispense\",\"id\":\"0193a000-0000-8000-8000-000000000001\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/medication-dispense\"]}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/medication-dispense\",\"value\":\"fixture-patient-01-01\"}]," +
            "\"status\":\"completed\"," +
            "\"medicationCodeableConcept\":{\"coding\":[{\"system\":\"http://www.nlm.nih.gov/research/umls/rxnorm\",\"code\":\"161\"}]}," +
            "\"subject\":{\"reference\":\"Patient/0193a000-0000-8000-8000-0000000000aa\"}," +
            "\"context\":{\"reference\":\"Encounter/0193a000-0000-8000-8000-0000000000bb\"}," +
            "\"authorizingPrescription\":[{\"reference\":\"MedicationRequest/0193a000-0000-8000-8000-0000000000ee\"}]," +
            "\"whenHandedOver\":\"2023-11-14T17:13:20-05:00\"," +
            "\"dosageInstruction\":[" + Encoding.UTF8.GetString(Dosage.DispenseInstruction(maxDose: false)) + "]}");
    }

    [Fact]
    public void GivenMaxDose_WhenEmitted_ThenTheDispenseInstructionCarriesIt()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new MedicationDispenseEmitter(Profile, IdentifierSystem, medicationText: false).Write(in Rows[2], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldEndWith(
            "\"dosageInstruction\":[" + Encoding.UTF8.GetString(Dosage.DispenseInstruction(maxDose: true)) + "]}");
    }

    [Theory]
    [InlineData(false, 0, "{\"coding\":[{\"system\":\"http://www.nlm.nih.gov/research/umls/rxnorm\",\"code\":\"161\"}]}")]
    [InlineData(true, 0, "{\"coding\":[{\"system\":\"http://www.nlm.nih.gov/research/umls/rxnorm\",\"code\":\"161\"}],\"text\":\"acetaminophen\"}")]
    [InlineData(false, 2, "{\"text\":\"piperacillin / tazobactam\"}")]
    [InlineData(true, 2, "{\"text\":\"piperacillin / tazobactam\"}")]
    public void GivenMedicationTextSetting_WhenEmitted_ThenTheCodingCarriesTheDisplayAsTextOnlyWhenSet(bool medicationText, int row, string expected)
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new MedicationDispenseEmitter(Profile, IdentifierSystem, medicationText).Write(in Rows[row], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldContain("\"status\":\"completed\",\"medicationCodeableConcept\":" + expected + ",\"subject\":");
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("Medication")]
    [InlineData("PatientId")]
    [InlineData("EncounterId")]
    [InlineData("AuthorizingPrescriptionId")]
    public void GivenEmptyString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        MedicationDispenseValues row = field switch
        {
            "Id" => Rows[0] with { Id = string.Empty },
            "IdentifierValue" => Rows[0] with { IdentifierValue = string.Empty },
            "Medication" => Rows[0] with { Medication = Rows[0].Medication with { Code = string.Empty } },
            "PatientId" => Rows[0] with { PatientId = string.Empty },
            "EncounterId" => Rows[0] with { EncounterId = string.Empty },
            "AuthorizingPrescriptionId" => Rows[0] with { AuthorizingPrescriptionId = string.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var output = new ArrayBufferWriter<byte>();

        // Act
        Should.Throw<ArgumentException>(() => new MedicationDispenseEmitter(Profile, IdentifierSystem, medicationText: false).Write(in row, output));

        // Assert
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenExactSizeBuffer_WhenEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange: the worst rows escape every character to six bytes, with and without a prescription, code and dosage.
        string worst = new('\u0001', 16);
        var worstDosage = new DosageTemplate(1e-7, worst, worst, worst, worst, dosesPerDay: 24, infusionMinutes: 1440, rate: 1e6, rateUnit: worst);
        MedicationDispenseValues[] rows =
        [
            .. Rows,
            new(worst, worst, new MedicationConcept(worst, worst, worst), worst, worst, worst, 1_700_000_000, Dosage: worstDosage, MaxDose: true),
            new(worst, worst, new MedicationConcept(Code: null, worst, worst), worst, worst, AuthorizingPrescriptionId: null, 1_700_000_000),
        ];

        // Act / Assert
        foreach (bool medicationText in new[] { false, true })
        {
            EmitterGoldens.AssertExactSize(rows, (in MedicationDispenseValues row, IBufferWriter<byte> output) => new MedicationDispenseEmitter(Profile, IdentifierSystem, medicationText).Write(in row, output));
        }
    }

    private static byte[] Emit(bool medicationText) =>
        EmitterGoldens.Ndjson(Rows, (in MedicationDispenseValues row, IBufferWriter<byte> output) => new MedicationDispenseEmitter(Profile, IdentifierSystem, medicationText).Write(in row, output));
}
