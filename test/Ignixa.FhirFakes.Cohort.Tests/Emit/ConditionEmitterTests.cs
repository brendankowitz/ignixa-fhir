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

public class ConditionEmitterTests
{
    private static readonly ConditionShape Shape = new(
        "http://example.org/fhir/StructureDefinition/condition",
        "http://example.org/fhir/identifier/condition",
        "http://example.org/fhir/CodeSystem/diagnosis");

    private static readonly ConditionValues[] Rows =
    [
        new(
            "0193a000-0000-8000-8000-000000000001",
            "0193a000-0000-8000-8000-0000000000bb-1",
            "A41.9",
            "Sepsis, unspecified organism",
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000bb"),
        new(
            "0193a000-0000-8000-8000-000000000002",
            "dx-2",
            "X\"1\"",
            "Fever \"high\" \\ chills\tµ",
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000bb"),
        new(
            "0193a000-0000-8000-8000-000000000003",
            "dx-3",
            "R07.9",
            "Line1\nLine2\r\u0001\b\f\u001f\u007f",
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000cc"),
    ];

    [Fact]
    public void GivenRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(GoldenPath("golden-condition.ndjson"), Emit());

    [Fact]
    public void GivenOutput_WhenParsed_ThenValidJsonWithPinnedKeyOrder() =>
        Lines(Emit()).Select(KeysOf).ShouldAllBe(k => k.SequenceEqual(new[]
        {
            "resourceType", "id", "meta", "identifier", "category", "code", "subject", "encounter",
        }));

    [Fact]
    public void GivenEscapedStrings_WhenParsed_ThenRoundTripExactly()
    {
        // Act
        List<JsonElement> roots = [.. Lines(Emit()).Select(ParseRoot)];

        // Assert
        roots.Count.ShouldBe(Rows.Length);
        for (int i = 0; i < Rows.Length; i++)
        {
            JsonElement coding = roots[i].GetProperty("code").GetProperty("coding")[0];
            coding.GetProperty("code").GetString().ShouldBe(Rows[i].Code);
            coding.GetProperty("display").GetString().ShouldBe(Rows[i].Display);
            roots[i].GetProperty("identifier")[0].GetProperty("value").GetString().ShouldBe(Rows[i].IdentifierValue);
            roots[i].GetProperty("encounter").GetProperty("reference").GetString().ShouldBe("Encounter/" + Rows[i].EncounterId);
        }
    }

    [Fact]
    public void GivenRow_WhenEmitted_ThenCompactObjectWithoutTrailingNewline()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new ConditionEmitter(Shape).Write(in Rows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"Condition\",\"id\":\"0193a000-0000-8000-8000-000000000001\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/condition\"]}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/condition\",\"value\":\"0193a000-0000-8000-8000-0000000000bb-1\"}]," +
            "\"category\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/condition-category\",\"code\":\"encounter-diagnosis\",\"display\":\"Encounter Diagnosis\"}]}]," +
            "\"code\":{\"coding\":[{\"system\":\"http://example.org/fhir/CodeSystem/diagnosis\",\"code\":\"A41.9\",\"display\":\"Sepsis, unspecified organism\"}]}," +
            "\"subject\":{\"reference\":\"Patient/0193a000-0000-8000-8000-0000000000aa\"}," +
            "\"encounter\":{\"reference\":\"Encounter/0193a000-0000-8000-8000-0000000000bb\"}}");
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
        ConditionValues row = Rows[0];
        row = field switch
        {
            "Id" => row with { Id = string.Empty },
            "IdentifierValue" => row with { IdentifierValue = string.Empty },
            "Code" => row with { Code = string.Empty },
            "Display" => row with { Display = string.Empty },
            "PatientId" => row with { PatientId = string.Empty },
            "EncounterId" => row with { EncounterId = string.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new ConditionEmitter(Shape).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain(field);
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenExactSizeBuffer_WhenEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange: the worst row escapes every character to six bytes.
        var emitter = new ConditionEmitter(Shape);
        string worst = new('\u0001', 16);
        ConditionValues[] rows = [.. Rows, new(worst, worst, worst, worst, worst, worst)];

        foreach (ConditionValues row in rows)
        {
            var exact = new ExactSizeBufferWriter();
            var growing = new ArrayBufferWriter<byte>();

            // Act
            emitter.Write(in row, exact);
            emitter.Write(in row, growing);

            // Assert
            exact.WrittenBytes.ShouldBe(growing.WrittenSpan.ToArray());
        }
    }

    [Fact]
    public void GivenRecordedTime_WhenEmitted_ThenRecordedDateFollowsEncounterAndExactSizeBufferMatches()
    {
        // Arrange: 2100-03-01T12:00:00Z is 07:00 Eastern Standard Time.
        ConditionValues row = Rows[0] with { RecordedEpoch = 4107585600 };
        var exact = new ExactSizeBufferWriter();
        var growing = new ArrayBufferWriter<byte>();

        // Act
        new ConditionEmitter(Shape).Write(in row, exact);
        new ConditionEmitter(Shape).Write(in row, growing);

        // Assert
        string json = Encoding.UTF8.GetString(growing.WrittenSpan);
        json.ShouldEndWith("\"encounter\":{\"reference\":\"Encounter/0193a000-0000-8000-8000-0000000000bb\"},\"recordedDate\":\"2100-03-01T07:00:00-05:00\"}");
        KeysOf(json).ShouldBe(["resourceType", "id", "meta", "identifier", "category", "code", "subject", "encounter", "recordedDate"]);
        exact.WrittenBytes.ShouldBe(growing.WrittenSpan.ToArray());
    }

    private static byte[] Emit()
    {
        var emitter = new ConditionEmitter(Shape);
        var output = new ArrayBufferWriter<byte>();
        foreach (ConditionValues row in Rows)
        {
            emitter.Write(in row, output);
            output.Write("\n"u8);
        }

        return output.WrittenSpan.ToArray();
    }

    private static IEnumerable<string> Lines(byte[] ndjson) =>
        Encoding.UTF8.GetString(ndjson).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static string[] KeysOf(string line) => [.. ParseRoot(line).EnumerateObject().Select(p => p.Name)];

    private static JsonElement ParseRoot(string line)
    {
        using JsonDocument document = JsonDocument.Parse(line);
        return document.RootElement.Clone();
    }

    private static string GoldenPath(string name) =>
        Path.Combine(RepoRoot.Find(), "test", "Ignixa.FhirFakes.Cohort.Tests", "Goldens", name);
}
