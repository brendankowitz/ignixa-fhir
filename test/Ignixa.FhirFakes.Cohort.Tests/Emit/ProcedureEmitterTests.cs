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

public class ProcedureEmitterTests
{
    private static readonly ProcedureShape Shape = new(
        "http://example.org/fhir/StructureDefinition/procedure",
        "http://example.org/fhir/identifier/procedure",
        "http://example.org/fhir/CodeSystem/procedure");

    private static readonly ProcedureValues[] Rows =
    [
        new(
            "0193a000-0000-8000-8000-000000000001",
            "0193a000-0000-8000-8000-0000000000bb-1",
            "5A1955Z",
            "Respiratory Ventilation, Greater than 96 Consecutive Hours",
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000bb",
            1_700_000_000,
            PerformedEnd: null),
        new(
            "0193a000-0000-8000-8000-000000000002",
            "px-2",
            "X\"1\"",
            "Line \"one\" \\ two\tµ",
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000cc",
            1_720_000_000,
            1_720_003_600),
        new(
            "0193a000-0000-8000-8000-000000000003",
            "px-3",
            "112798008",
            "Line1\nLine2\r\u0001\b\f\u001f\u007f",
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000cc",
            1_704_067_200,
            1_704_067_200,
            Category: new CodedValue("387713003", "Surgical procedure"),
            BodySite: new CodedValue("44567001", "Tracheal \"structure\"")),
    ];

    [Fact]
    public void GivenRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(GoldenPath("golden-procedure.ndjson"), Emit());

    [Fact]
    public void GivenOutput_WhenParsed_ThenPinnedKeyOrderWithDateTimeOrPeriod()
    {
        // Act
        List<string[]> keys = [.. Lines(Emit()).Select(KeysOf)];

        // Assert
        string[] head = ["resourceType", "id", "meta", "identifier", "status", "code", "subject", "encounter"];
        keys.Count.ShouldBe(Rows.Length);
        keys[0].ShouldBe([.. head, "performedDateTime"]);
        keys[1].ShouldBe([.. head, "performedPeriod"]);
        keys[2].ShouldBe(["resourceType", "id", "meta", "identifier", "status", "category", "code", "subject", "encounter", "performedPeriod", "bodySite"]);
    }

    [Fact]
    public void GivenCategoryAndBodySite_WhenParsed_ThenEachIsOneSnomedCtCodingWithItsDisplay()
    {
        // Act
        JsonElement root = ParseRoot(Lines(Emit()).ElementAt(2));

        // Assert
        JsonElement category = root.GetProperty("category");
        category.ValueKind.ShouldBe(JsonValueKind.Object);
        JsonElement bodySites = root.GetProperty("bodySite");
        bodySites.GetArrayLength().ShouldBe(1);
        foreach ((JsonElement concept, CodedValue expected) in new[] { (category, Rows[2].Category!.Value), (bodySites[0], Rows[2].BodySite!.Value) })
        {
            JsonElement coding = concept.GetProperty("coding").EnumerateArray().Single();
            coding.EnumerateObject().Select(p => p.Name).ShouldBe(["system", "code", "display"]);
            coding.GetProperty("system").GetString().ShouldBe("http://snomed.info/sct");
            coding.GetProperty("code").GetString().ShouldBe(expected.Code);
            coding.GetProperty("display").GetString().ShouldBe(expected.Display);
        }
    }

    [Fact]
    public void GivenEscapedStrings_WhenParsed_ThenRoundTripExactly()
    {
        // Act
        List<JsonElement> roots = [.. Lines(Emit()).Select(ParseRoot)];

        // Assert
        for (int i = 0; i < Rows.Length; i++)
        {
            JsonElement coding = roots[i].GetProperty("code").GetProperty("coding")[0];
            coding.GetProperty("code").GetString().ShouldBe(Rows[i].Code);
            coding.GetProperty("display").GetString().ShouldBe(Rows[i].Display);
            coding.GetProperty("system").GetString().ShouldBe(Shape.CodeSystem);
            roots[i].GetProperty("status").GetString().ShouldBe("completed");
        }
    }

    [Fact]
    public void GivenPeriodRow_WhenEmitted_ThenCompactObjectWithoutTrailingNewline()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();
        ProcedureValues row = Rows[1] with { Code = "112798008", Display = "Insertion of endotracheal tube" };

        // Act
        new ProcedureEmitter(Shape).Write(in row, output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"Procedure\",\"id\":\"0193a000-0000-8000-8000-000000000002\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/procedure\"]}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/procedure\",\"value\":\"px-2\"}]," +
            "\"status\":\"completed\"," +
            "\"code\":{\"coding\":[{\"system\":\"http://example.org/fhir/CodeSystem/procedure\",\"code\":\"112798008\",\"display\":\"Insertion of endotracheal tube\"}]}," +
            "\"subject\":{\"reference\":\"Patient/0193a000-0000-8000-8000-0000000000aa\"}," +
            "\"encounter\":{\"reference\":\"Encounter/0193a000-0000-8000-8000-0000000000cc\"}," +
            "\"performedPeriod\":{\"start\":\"2024-07-03T05:46:40-04:00\",\"end\":\"2024-07-03T06:46:40-04:00\"}}");
    }

    [Fact]
    public void GivenDateTimeRow_WhenEmitted_ThenEndsWithPerformedDateTime()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new ProcedureEmitter(Shape).Write(in Rows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldEndWith(
            "\"encounter\":{\"reference\":\"Encounter/0193a000-0000-8000-8000-0000000000bb\"}," +
            "\"performedDateTime\":\"2023-11-14T17:13:20-05:00\"}");
    }

    [Fact]
    public void GivenPeriodEndingBeforeStart_WhenEmitted_ThenThrowsAndWritesNothing()
    {
        // Arrange
        ProcedureValues row = Rows[1] with { PerformedEnd = Rows[1].PerformedStart - 1 };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new ProcedureEmitter(Shape).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain("PerformedEnd");
        output.WrittenCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("Code")]
    [InlineData("Display")]
    [InlineData("PatientId")]
    [InlineData("EncounterId")]
    [InlineData("Category.Code")]
    [InlineData("BodySite.Display")]
    public void GivenEmptyString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        ProcedureValues row = Rows[1];
        row = field switch
        {
            "Category.Code" => row with { Category = new CodedValue(string.Empty, "x") },
            "BodySite.Display" => row with { BodySite = new CodedValue("x", string.Empty) },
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
        ArgumentException exception = Should.Throw<ArgumentException>(() => new ProcedureEmitter(Shape).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain(field);
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenExactSizeBuffer_WhenEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange: the worst rows escape every character to six bytes, with each performed form.
        var emitter = new ProcedureEmitter(Shape);
        string worst = new('\u0001', 16);
        ProcedureValues[] rows =
        [
            .. Rows,
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, PerformedEnd: null),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, 1_800_000_000),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, PerformedEnd: null, System: worst, Category: new CodedValue(worst, worst), BodySite: new CodedValue(worst, worst)),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, 1_800_000_000, Category: new CodedValue(worst, worst)),
        ];

        foreach (ProcedureValues row in rows)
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

    private static byte[] Emit()
    {
        var emitter = new ProcedureEmitter(Shape);
        var output = new ArrayBufferWriter<byte>();
        foreach (ProcedureValues row in Rows)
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
