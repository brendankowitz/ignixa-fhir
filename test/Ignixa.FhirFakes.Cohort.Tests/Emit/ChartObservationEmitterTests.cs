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

public class ChartObservationEmitterTests
{
    private static readonly ChartShape Shape = new(
        "http://example.org/fhir/StructureDefinition/chart-observation",
        "http://example.org/fhir/identifier/chart-observation",
        "http://example.org/fhir/CodeSystem/chart-item",
        "vital-signs");

    private static readonly ChartObservationValues[] Rows =
    [
        new(
            "0193a000-0000-8000-8000-000000000001",
            "chart-1",
            "chart-1001",
            "Heart rate",
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000bb",
            1_700_000_000,
            ScaledDecimal.Round(88, 0),
            "beats/min"),
        new(
            "0193a000-0000-8000-8000-000000000002",
            "chart-2",
            "chart-1002",
            "Temp \"core\" \\ probe\tµ",
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000bb",
            1_720_000_000,
            ScaledDecimal.Round(37.25, 2),
            "°C"),
        new(
            "0193a000-0000-8000-8000-000000000003",
            "chart-3",
            "chart-1003",
            "Line1\nLine2\r\u0001\b\f\u001f\u007f",
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000bb",
            1_704_067_200,
            ScaledDecimal.Round(-1.5, 1),
            "µg/kg/min"),

        // A corrected result whose unit text differs from its UCUM code.
        new(
            "0193a000-0000-8000-8000-000000000004",
            "chart-4",
            "chart-1004",
            "Mean arterial pressure",
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000bb",
            1_704_067_500,
            ScaledDecimal.Round(72, 0),
            "mmHg",
            UnitCode: "mm[Hg]",
            Status: ObservationStatus.Corrected),
    ];

    [Fact]
    public void GivenRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(GoldenPath("golden-chart-observation.ndjson"), Emit());

    [Fact]
    public void GivenOutput_WhenParsed_ThenValidJsonWithPinnedKeyOrder()
    {
        // Act
        List<string[]> keys = Lines(Emit()).Select(KeysOf).ToList();

        // Assert
        keys.Count.ShouldBe(Rows.Length);
        keys.ShouldAllBe(k => k.SequenceEqual(new[]
        {
            "resourceType", "id", "meta", "identifier", "status", "category", "code", "subject", "encounter", "effectiveDateTime", "valueQuantity",
        }));
    }

    [Fact]
    public void GivenUnitCodeAndCorrectedStatus_WhenParsed_ThenQuantityCarriesUcumAndStatusIsCorrected()
    {
        // Act
        List<JsonElement> roots = Lines(Emit()).Select(ParseRoot).ToList();

        // Assert
        JsonElement quantity = roots[3].GetProperty("valueQuantity");
        quantity.EnumerateObject().Select(p => p.Name).ShouldBe(["value", "unit", "system", "code"]);
        quantity.GetProperty("unit").GetString().ShouldBe("mmHg");
        quantity.GetProperty("system").GetString().ShouldBe("http://unitsofmeasure.org");
        quantity.GetProperty("code").GetString().ShouldBe("mm[Hg]");
        roots[3].GetProperty("status").GetString().ShouldBe("corrected");
        roots.Take(3).ShouldAllBe(root => root.GetProperty("status").GetString() == "final");
        roots[0].GetProperty("valueQuantity").EnumerateObject().Select(p => p.Name).ShouldBe(["value", "unit"]);
    }

    [Fact]
    public void GivenEscapedStrings_WhenParsed_ThenRoundTripExactly()
    {
        // Act
        List<JsonElement> roots = Lines(Emit()).Select(ParseRoot).ToList();

        // Assert
        for (int i = 0; i < Rows.Length; i++)
        {
            JsonElement coding = roots[i].GetProperty("code").GetProperty("coding")[0];
            coding.GetProperty("display").GetString().ShouldBe(Rows[i].Display);
            coding.GetProperty("system").GetString().ShouldBe(Shape.CodeSystem);
            roots[i].GetProperty("valueQuantity").GetProperty("unit").GetString().ShouldBe(Rows[i].Unit);
            roots[i].GetProperty("subject").GetProperty("reference").GetString().ShouldBe("Patient/" + Rows[i].PatientId);
        }
    }

    [Fact]
    public void GivenRow_WhenEmitted_ThenCompactObjectWithoutTrailingNewline()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new ChartObservationEmitter(Shape).Write(in Rows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"Observation\",\"id\":\"0193a000-0000-8000-8000-000000000001\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/chart-observation\"]}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/chart-observation\",\"value\":\"chart-1\"}]," +
            "\"status\":\"final\"," +
            "\"category\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/observation-category\",\"code\":\"vital-signs\",\"display\":\"Vital Signs\"}]}]," +
            "\"code\":{\"coding\":[{\"system\":\"http://example.org/fhir/CodeSystem/chart-item\",\"code\":\"chart-1001\",\"display\":\"Heart rate\"}]}," +
            "\"subject\":{\"reference\":\"Patient/0193a000-0000-8000-8000-0000000000aa\"}," +
            "\"encounter\":{\"reference\":\"Encounter/0193a000-0000-8000-8000-0000000000bb\"}," +
            "\"effectiveDateTime\":\"2023-11-14T17:13:20-05:00\"," +
            "\"valueQuantity\":{\"value\":88,\"unit\":\"beats/min\"}}");
    }

    [Fact]
    public void GivenIssuedAndReferenceRange_WhenEmitted_ThenIssuedFollowsEffectiveAndRangeFollowsValueInR4Order()
    {
        // Arrange
        ChartObservationValues row = Rows[3] with { IssuedEpoch = 1_704_068_100, ReferenceLow = new ScaledDecimal(70, 0), ReferenceHigh = new ScaledDecimal(105, 0) };
        var output = new ArrayBufferWriter<byte>();

        // Act
        new ChartObservationEmitter(Shape).Write(in row, output);

        // Assert
        JsonElement root = ParseRoot(Encoding.UTF8.GetString(output.WrittenSpan));
        root.EnumerateObject().Select(p => p.Name).ShouldBe(
            ["resourceType", "id", "meta", "identifier", "status", "category", "code", "subject", "encounter", "effectiveDateTime", "issued", "valueQuantity", "referenceRange"]);
        root.GetProperty("issued").GetString().ShouldBe("2023-12-31T19:15:00-05:00");
        JsonElement range = root.GetProperty("referenceRange")[0];
        range.EnumerateObject().Select(p => p.Name).ShouldBe(["low", "high"]);
        foreach ((string bound, int value) in new[] { ("low", 70), ("high", 105) })
        {
            JsonElement quantity = range.GetProperty(bound);
            quantity.EnumerateObject().Select(p => p.Name).ShouldBe(["value", "unit", "system", "code"]);
            quantity.GetProperty("value").GetInt32().ShouldBe(value);
            quantity.GetProperty("unit").GetString().ShouldBe("mmHg");
            quantity.GetProperty("code").GetString().ShouldBe("mm[Hg]");
        }
    }

    [Fact]
    public void GivenOneBoundAndNoUnit_WhenEmitted_ThenRangeHoldsTheBoundAsAValueAlone()
    {
        // Arrange
        ChartObservationValues row = Rows[0] with { Unit = null, ReferenceHigh = new ScaledDecimal(100, 0) };
        var output = new ArrayBufferWriter<byte>();

        // Act
        new ChartObservationEmitter(Shape).Write(in row, output);

        // Assert
        JsonElement range = ParseRoot(Encoding.UTF8.GetString(output.WrittenSpan)).GetProperty("referenceRange")[0];
        range.EnumerateObject().Select(p => p.Name).ShouldBe(["high"]);
        range.GetProperty("high").EnumerateObject().Select(p => p.Name).ShouldBe(["value"]);
    }

    [Fact]
    public void GivenValueString_WhenEmitted_ThenValueStringReplacesTheQuantity()
    {
        // Arrange
        ChartObservationValues row = Rows[0] with { Value = null, Unit = null, ValueString = "Sinus \"rhythm\"", IssuedEpoch = 1_700_000_060 };
        var output = new ArrayBufferWriter<byte>();

        // Act
        new ChartObservationEmitter(Shape).Write(in row, output);

        // Assert
        JsonElement root = ParseRoot(Encoding.UTF8.GetString(output.WrittenSpan));
        root.EnumerateObject().Select(p => p.Name).TakeLast(3).ShouldBe(["effectiveDateTime", "issued", "valueString"]);
        root.GetProperty("valueString").GetString().ShouldBe("Sinus \"rhythm\"");
    }

    [Fact]
    public void GivenDataAbsentReason_WhenEmitted_ThenReasonCodingReplacesTheValueAndTheRangeKeepsItsUnit()
    {
        // Arrange
        ChartObservationValues row = Rows[0] with
        {
            Value = null,
            DataAbsentReason = new CodedValue("not-performed", "Not Performed"),
            Status = ObservationStatus.Cancelled,
            ReferenceLow = new ScaledDecimal(60, 0),
            ReferenceHigh = new ScaledDecimal(100, 0),
        };
        var output = new ArrayBufferWriter<byte>();

        // Act
        new ChartObservationEmitter(Shape).Write(in row, output);

        // Assert
        JsonElement root = ParseRoot(Encoding.UTF8.GetString(output.WrittenSpan));
        root.EnumerateObject().Select(p => p.Name).TakeLast(3).ShouldBe(["effectiveDateTime", "dataAbsentReason", "referenceRange"]);
        root.GetProperty("status").GetString().ShouldBe("cancelled");
        JsonElement coding = root.GetProperty("dataAbsentReason").GetProperty("coding")[0];
        coding.GetProperty("system").GetString().ShouldBe("http://terminology.hl7.org/CodeSystem/data-absent-reason");
        coding.GetProperty("code").GetString().ShouldBe("not-performed");
        coding.GetProperty("display").GetString().ShouldBe("Not Performed");
        root.GetProperty("referenceRange")[0].GetProperty("low").GetProperty("unit").GetString().ShouldBe("beats/min");
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void GivenNotExactlyOneOfValueStringAndAbsentReason_WhenEmitted_ThenThrowsAndWritesNothing(bool value, bool text, bool absent)
    {
        // Arrange
        ChartObservationValues row = Rows[0] with
        {
            Value = value ? new ScaledDecimal(1, 0) : null,
            ValueString = text ? "text" : null,
            DataAbsentReason = absent ? new CodedValue("not-performed", "Not Performed") : null,
        };
        var output = new ArrayBufferWriter<byte>();

        // Act
        Should.Throw<ArgumentException>(() => new ChartObservationEmitter(Shape).Write(in row, output));

        // Assert
        output.WrittenCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("exam", "Exam")]
    [InlineData("survey", "Survey")]
    [InlineData("vital-signs", "Vital Signs")]
    [InlineData("procedure", "Procedure")]
    public void GivenShapeCategory_WhenEmitted_ThenCategoryWithItsDisplayAndProfileComeFromTheShape(string category, string display)
    {
        // Arrange
        ChartShape shape = Shape with { Profile = "http://example.org/fhir/StructureDefinition/" + category, Category = category };
        var output = new ArrayBufferWriter<byte>();

        // Act
        new ChartObservationEmitter(shape).Write(in Rows[0], output);

        // Assert
        JsonElement root = ParseRoot(Encoding.UTF8.GetString(output.WrittenSpan));
        JsonElement coding = root.GetProperty("category")[0].GetProperty("coding")[0];
        coding.GetProperty("system").GetString().ShouldBe("http://terminology.hl7.org/CodeSystem/observation-category");
        coding.GetProperty("code").GetString().ShouldBe(category);
        coding.GetProperty("display").GetString().ShouldBe(display);
        root.GetProperty("meta").GetProperty("profile")[0].GetString().ShouldBe(shape.Profile);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-category")]
    public void GivenCategoryOutsideTheObservationCategoryCodeSystem_WhenEmitterBuilt_ThenThrows(string category) =>
        Should.Throw<ArgumentException>(() => new ChartObservationEmitter(Shape with { Category = category }));

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("Code")]
    [InlineData("Display")]
    [InlineData("PatientId")]
    [InlineData("EncounterId")]
    [InlineData("Unit")]
    [InlineData("UnitCode")]
    [InlineData("ValueString")]
    [InlineData("DataAbsentReason")]
    public void GivenEmptyString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        ChartObservationValues row = Rows[0];
        row = field switch
        {
            "ValueString" => row with { Value = null, ValueString = string.Empty },
            "DataAbsentReason" => row with { Value = null, DataAbsentReason = new CodedValue(string.Empty, "Not Performed") },
            "Id" => row with { Id = string.Empty },
            "IdentifierValue" => row with { IdentifierValue = string.Empty },
            "Code" => row with { Code = string.Empty },
            "Display" => row with { Display = string.Empty },
            "PatientId" => row with { PatientId = string.Empty },
            "EncounterId" => row with { EncounterId = string.Empty },
            "Unit" => row with { Unit = string.Empty },
            "UnitCode" => row with { UnitCode = string.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var emitter = new ChartObservationEmitter(Shape);
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => emitter.Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain(field);
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenExactSizeBuffer_WhenEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange
        var emitter = new ChartObservationEmitter(Shape);
        string worst = new('\u0001', 16);
        ChartObservationValues[] rows =
        [
            .. Rows,
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, new ScaledDecimal(long.MinValue, 18), worst),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, new ScaledDecimal(long.MinValue, 18), worst, worst, Status: ObservationStatus.Corrected),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, DecimalLiteral.WithFloatNoise(new ScaledDecimal(long.MinValue, 18)), worst, worst),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, DecimalLiteral.WithFloatNoise(new ScaledDecimal(long.MaxValue, 0)), Unit: null),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, new ScaledDecimal(long.MinValue, 18), Unit: null, worst),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, DecimalLiteral.WithFloatNoise(new ScaledDecimal(long.MinValue, 18)), worst, worst, Status: ObservationStatus.Corrected, System: worst)
            {
                IssuedEpoch = 1_700_000_000,
                ReferenceLow = new ScaledDecimal(long.MinValue, 18),
                ReferenceHigh = new ScaledDecimal(long.MinValue, 18),
            },
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, Value: null, worst, worst, ValueString: worst) { IssuedEpoch = 1_700_000_000 },
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, Value: null, worst, worst, DataAbsentReason: new CodedValue(worst, worst))
            {
                ReferenceLow = new ScaledDecimal(long.MinValue, 18),
            },
        ];

        foreach (ChartObservationValues row in rows)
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
        var emitter = new ChartObservationEmitter(Shape);
        var output = new ArrayBufferWriter<byte>();
        foreach (ChartObservationValues row in Rows)
        {
            emitter.Write(in row, output);
            output.Write("\n"u8);
        }

        return output.WrittenSpan.ToArray();
    }

    private static IEnumerable<string> Lines(byte[] ndjson) =>
        Encoding.UTF8.GetString(ndjson).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static string[] KeysOf(string line) => ParseRoot(line).EnumerateObject().Select(p => p.Name).ToArray();

    private static JsonElement ParseRoot(string line)
    {
        using JsonDocument document = JsonDocument.Parse(line);
        return document.RootElement.Clone();
    }

    private static string GoldenPath(string name) =>
        Path.Combine(RepoRoot.Find(), "test", "Ignixa.FhirFakes.Cohort.Tests", "Goldens", name);
}
