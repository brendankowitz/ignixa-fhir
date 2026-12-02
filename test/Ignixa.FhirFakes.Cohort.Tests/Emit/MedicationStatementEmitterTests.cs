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

public class MedicationStatementEmitterTests
{
    private const string Profile = "http://example.org/fhir/StructureDefinition/medication-statement";
    private const string IdentifierSystem = "http://example.org/fhir/identifier/medication-statement";

    private static readonly MedicationStatementValues[] Rows =
    [
        new(
            "0193a000-0000-8000-8000-000000000001",
            "fixture-patient-01-01",
            "29046",
            "lisinopril",
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000bb",
            1_700_000_000),
        new("stmt-\"2\"", "stmt \"2\"\\\tµ", "X\"1\"", "Line \"one\" \\ two\tµ\n\u0001\u007f", "0193a000-0000-8000-8000-0000000000aa", "enc-2", 1_720_000_000),
    ];

    [Fact]
    public void GivenRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(EmitterGoldens.Path("golden-medication-statement.ndjson"), Emit());

    [Fact]
    public void GivenOutput_WhenParsed_ThenPinnedKeyOrder()
    {
        // Act
        List<string[]> keys = [.. EmitterGoldens.Lines(Emit()).Select(EmitterGoldens.KeysOf)];

        // Assert
        keys.Count.ShouldBe(Rows.Length);
        foreach (string[] row in keys)
        {
            row.ShouldBe(["resourceType", "id", "meta", "identifier", "status", "medicationCodeableConcept", "subject", "context", "dateAsserted"]);
        }
    }

    [Fact]
    public void GivenEscapedStrings_WhenParsed_ThenRoundTripExactly()
    {
        // Act
        List<JsonElement> roots = [.. EmitterGoldens.Lines(Emit()).Select(EmitterGoldens.ParseRoot)];

        // Assert
        for (int i = 0; i < Rows.Length; i++)
        {
            roots[i].GetProperty("identifier")[0].GetProperty("system").GetString().ShouldBe(IdentifierSystem);
            roots[i].GetProperty("identifier")[0].GetProperty("value").GetString().ShouldBe(Rows[i].IdentifierValue);
            JsonElement coding = roots[i].GetProperty("medicationCodeableConcept").GetProperty("coding")[0];
            coding.GetProperty("system").GetString().ShouldBe("http://www.nlm.nih.gov/research/umls/rxnorm");
            coding.GetProperty("code").GetString().ShouldBe(Rows[i].Code);
            coding.GetProperty("display").GetString().ShouldBe(Rows[i].Display);
            roots[i].GetProperty("medicationCodeableConcept").GetProperty("text").GetString().ShouldBe(Rows[i].Display);
            roots[i].GetProperty("status").GetString().ShouldBe("active");
        }
    }

    [Fact]
    public void GivenRow_WhenEmitted_ThenCompactObjectWithoutTrailingNewline()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new MedicationStatementEmitter(Profile, IdentifierSystem).Write(in Rows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"MedicationStatement\",\"id\":\"0193a000-0000-8000-8000-000000000001\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/medication-statement\"]}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/medication-statement\",\"value\":\"fixture-patient-01-01\"}]," +
            "\"status\":\"active\"," +
            "\"medicationCodeableConcept\":{\"coding\":[{\"system\":\"http://www.nlm.nih.gov/research/umls/rxnorm\",\"code\":\"29046\",\"display\":\"lisinopril\"}],\"text\":\"lisinopril\"}," +
            "\"subject\":{\"reference\":\"Patient/0193a000-0000-8000-8000-0000000000aa\"}," +
            "\"context\":{\"reference\":\"Encounter/0193a000-0000-8000-8000-0000000000bb\"}," +
            "\"dateAsserted\":\"2023-11-14T17:13:20-05:00\"}");
    }

    [Theory]
    [InlineData((int)CodeForm.LocalSystem, "{\"coding\":[{\"system\":\"http://example.org/CodeSystem/local\",\"code\":\"29046\",\"display\":\"lisinopril\"}],\"text\":\"lisinopril\"}")]
    [InlineData((int)CodeForm.TextOnly, "{\"text\":\"lisinopril\"}")]
    public void GivenAFaultedCodeForm_WhenEmitted_ThenTheTextStaysAndOnlyTheCodingChanges(int form, string expected)
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();
        MedicationStatementValues row = Rows[0] with { CodeForm = (CodeForm)form };

        // Act
        new MedicationStatementEmitter(Profile, IdentifierSystem, "http://example.org/CodeSystem/local").Write(in row, output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldContain("\"medicationCodeableConcept\":" + expected + ",\"subject\":");
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("Code")]
    [InlineData("Display")]
    [InlineData("PatientId")]
    [InlineData("EncounterId")]
    public void GivenEmptyString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        MedicationStatementValues row = field switch
        {
            "Id" => Rows[0] with { Id = string.Empty },
            "IdentifierValue" => Rows[0] with { IdentifierValue = string.Empty },
            "Code" => Rows[0] with { Code = string.Empty },
            "Display" => Rows[0] with { Display = string.Empty },
            "PatientId" => Rows[0] with { PatientId = string.Empty },
            "EncounterId" => Rows[0] with { EncounterId = string.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new MedicationStatementEmitter(Profile, IdentifierSystem).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain(field);
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenExactSizeBuffer_WhenEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange: the worst row escapes every character to six bytes.
        string worst = new('\u0001', 16);
        MedicationStatementValues[] rows = [.. Rows, new(worst, worst, worst, worst, worst, worst, 1_700_000_000)];

        // Act / Assert
        EmitterGoldens.AssertExactSize(rows, (in MedicationStatementValues row, IBufferWriter<byte> output) => new MedicationStatementEmitter(Profile, IdentifierSystem).Write(in row, output));
    }

    private static byte[] Emit() =>
        EmitterGoldens.Ndjson(Rows, (in MedicationStatementValues row, IBufferWriter<byte> output) => new MedicationStatementEmitter(Profile, IdentifierSystem).Write(in row, output));
}
