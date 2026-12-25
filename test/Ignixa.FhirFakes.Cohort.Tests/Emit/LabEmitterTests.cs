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

public class LabEmitterTests
{
    private const string PatientId = "0193a000-0000-8000-8000-0000000000aa";
    private const string EncounterId = "0193a000-0000-8000-8000-0000000000bb";

    private static readonly LabShape Shape = new(
        "http://example.org/fhir/StructureDefinition/lab-specimen",
        "http://example.org/fhir/identifier/lab-specimen",
        "http://example.org/fhir/CodeSystem/specimen-type",
        "http://example.org/fhir/StructureDefinition/lab-observation",
        "http://example.org/fhir/identifier/lab-observation",
        "http://example.org/fhir/CodeSystem/lab-item");

    private static readonly SpecimenValues[] SpecimenRows =
    [
        new("0193a000-0000-8000-8000-000000000101", "spec-1", "spec-blood", "Blood", PatientId, 1_700_000_000),
        new("0193a000-0000-8000-8000-000000000102", "spec-2", "spec-urine", "Urine \"clean catch\" \\ µ", PatientId, 1_720_000_000),
        new("0193a000-0000-8000-8000-000000000103", "spec-3", "spec-csf", "CSF\tLine1\nLine2\u0001", PatientId, 1_704_067_200),
    ];

    private static readonly LabObservationValues[] ObservationRows =
    [
        // Numeric with a full reference range and a normal interpretation.
        new(
            "0193a000-0000-8000-8000-000000000201",
            "lab-1",
            "lab-2001",
            "Sodium",
            PatientId,
            EncounterId,
            "0193a000-0000-8000-8000-000000000101",
            1_700_000_300,
            ScaledDecimal.Round(139, 0),
            null,
            "mEq/L",
            ScaledDecimal.Round(135, 0),
            ScaledDecimal.Round(145, 0),
            "N",
            null),

        // Text result outside an encounter, with a note and nothing else optional.
        new(
            "0193a000-0000-8000-8000-000000000202",
            "lab-2",
            "lab-2002",
            "Urine \"colour\"",
            PatientId,
            null,
            "0193a000-0000-8000-8000-000000000102",
            1_720_000_600,
            null,
            "Straw\tclear µ",
            null,
            null,
            null,
            null,
            "Specimen \"slightly\" haemolysed\n\\ repeat"),

        // Numeric with no unit (dimensionless) and only a lower bound.
        new(
            "0193a000-0000-8000-8000-000000000203",
            "lab-3",
            "lab-2003",
            "Specific gravity",
            PatientId,
            EncounterId,
            "0193a000-0000-8000-8000-000000000102",
            1_720_000_900,
            new ScaledDecimal(1015, 3),
            null,
            null,
            new ScaledDecimal(1005, 3),
            null,
            null,
            null),

        // High result with only an upper bound and a note.
        new(
            "0193a000-0000-8000-8000-000000000204",
            "lab-4",
            "lab-2004",
            "Lactate",
            PatientId,
            EncounterId,
            "0193a000-0000-8000-8000-000000000101",
            1_704_067_200,
            ScaledDecimal.Round(4.25, 2),
            null,
            "mmol/L",
            null,
            ScaledDecimal.Round(2, 1),
            "H",
            "Called to ward"),

        // A corrected result with UCUM-coded quantities and the boilerplate narrative.
        new(
            "0193a000-0000-8000-8000-000000000205",
            "lab-5",
            "lab-2005",
            "Potassium",
            PatientId,
            EncounterId,
            "0193a000-0000-8000-8000-000000000101",
            1_704_067_500,
            ScaledDecimal.Round(5.9, 1),
            null,
            "mmol/L",
            ScaledDecimal.Round(3.5, 1),
            ScaledDecimal.Round(5.1, 1),
            "H",
            null,
            UnitCode: "mmol/L",
            Status: ObservationStatus.Corrected,
            Narrative: true),

        // A result not performed, issued after collection: the reason replaces the value and the note says why.
        new(
            "0193a000-0000-8000-8000-000000000206",
            "lab-6",
            "lab-2006",
            "Potassium",
            PatientId,
            EncounterId,
            "0193a000-0000-8000-8000-000000000101",
            1_704_067_500,
            null,
            null,
            "mmol/L",
            ScaledDecimal.Round(3.5, 1),
            ScaledDecimal.Round(5.1, 1),
            null,
            "Specimen rejected: \"haemolysed\".",
            UnitCode: "mmol/L",
            IssuedEpoch: 1_704_071_100,
            DataAbsentReason: new CodedValue("not-performed", "Not Performed"),
            Status: ObservationStatus.Cancelled),
    ];

    [Fact]
    public void GivenSpecimenRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(GoldenPath("golden-lab-specimen.ndjson"), EmitSpecimens());

    [Fact]
    public void GivenObservationRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(GoldenPath("golden-lab-observation.ndjson"), EmitObservations());

    [Fact]
    public void GivenSpecimenOutput_WhenParsed_ThenValidJsonWithPinnedKeyOrder()
    {
        // Act
        List<string[]> keys = Lines(EmitSpecimens()).Select(line => KeysOf(ParseRoot(line))).ToList();

        // Assert
        keys.Count.ShouldBe(SpecimenRows.Length);
        keys.ShouldAllBe(k => k.SequenceEqual(new[]
        {
            "resourceType", "id", "meta", "identifier", "type", "subject", "collection",
        }));
    }

    [Fact]
    public void GivenObservationOutput_WhenParsed_ThenValidJsonWithPinnedKeyOrderAndNoAbsentKeys()
    {
        // Act
        List<string[]> keys = Lines(EmitObservations()).Select(line => KeysOf(ParseRoot(line))).ToList();

        // Assert
        keys.Count.ShouldBe(ObservationRows.Length);
        keys[0].ShouldBe(
        [
            "resourceType", "id", "meta", "identifier", "status", "category", "code", "subject", "encounter", "specimen",
            "effectiveDateTime", "valueQuantity", "interpretation", "referenceRange",
        ]);
        keys[1].ShouldBe(
        [
            "resourceType", "id", "meta", "identifier", "status", "category", "code", "subject", "specimen",
            "effectiveDateTime", "valueString", "note",
        ]);
        keys[2].ShouldBe(
        [
            "resourceType", "id", "meta", "identifier", "status", "category", "code", "subject", "encounter", "specimen",
            "effectiveDateTime", "valueQuantity", "referenceRange",
        ]);
        keys[3].ShouldBe(
        [
            "resourceType", "id", "meta", "identifier", "status", "category", "code", "subject", "encounter", "specimen",
            "effectiveDateTime", "valueQuantity", "interpretation", "referenceRange", "note",
        ]);
        keys[4].ShouldBe(
        [
            "resourceType", "id", "meta", "text", "identifier", "status", "category", "code", "subject", "encounter", "specimen",
            "effectiveDateTime", "valueQuantity", "interpretation", "referenceRange",
        ]);
        keys[5].ShouldBe(
        [
            "resourceType", "id", "meta", "identifier", "status", "category", "code", "subject", "encounter", "specimen",
            "effectiveDateTime", "issued", "dataAbsentReason", "referenceRange", "note",
        ]);
    }

    [Fact]
    public void GivenNotPerformedResult_WhenParsed_ThenIssuedInstantReasonCodingAndRangeUnitsAreWritten()
    {
        // Act
        JsonElement root = Lines(EmitObservations()).Select(ParseRoot).ToList()[5];

        // Assert
        root.GetProperty("status").GetString().ShouldBe("cancelled");
        root.GetProperty("issued").GetString().ShouldBe("2023-12-31T20:05:00-05:00");
        JsonElement coding = root.GetProperty("dataAbsentReason").GetProperty("coding")[0];
        KeysOf(coding).ShouldBe(["system", "code", "display"]);
        coding.GetProperty("system").GetString().ShouldBe("http://terminology.hl7.org/CodeSystem/data-absent-reason");
        coding.GetProperty("code").GetString().ShouldBe("not-performed");
        coding.GetProperty("display").GetString().ShouldBe("Not Performed");
        root.GetProperty("referenceRange")[0].GetProperty("low").GetProperty("code").GetString().ShouldBe("mmol/L");
        root.GetProperty("note")[0].GetProperty("text").GetString().ShouldBe(ObservationRows[5].Note);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void GivenAbsentReasonWithAValue_WhenEmitted_ThenThrowsAndWritesNothing(bool quantity, bool text)
    {
        // Arrange
        LabObservationValues row = ObservationRows[5] with { Value = quantity ? ScaledDecimal.Round(4, 0) : null, ValueString = text ? "4" : null };
        var output = new ArrayBufferWriter<byte>();

        // Act
        Should.Throw<ArgumentException>(() => new LabObservationEmitter(Shape).Write(in row, output));

        // Assert
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenUnitCodeCorrectedAndNarrative_WhenParsed_ThenEveryQuantityCarriesUcumAndTheResultIsCorrectedWithNarrative()
    {
        // Act
        JsonElement root = Lines(EmitObservations()).Select(ParseRoot).ToList()[4];

        // Assert
        JsonElement range = root.GetProperty("referenceRange")[0];
        foreach (JsonElement quantity in new[] { root.GetProperty("valueQuantity"), range.GetProperty("low"), range.GetProperty("high") })
        {
            KeysOf(quantity).ShouldBe(["value", "unit", "system", "code"]);
            quantity.GetProperty("system").GetString().ShouldBe("http://unitsofmeasure.org");
            quantity.GetProperty("code").GetString().ShouldBe("mmol/L");
        }

        root.GetProperty("status").GetString().ShouldBe("corrected");
        JsonElement text = root.GetProperty("text");
        KeysOf(text).ShouldBe(["status", "div"]);
        text.GetProperty("status").GetString().ShouldBe("generated");
        text.GetProperty("div").GetString().ShouldBe(ObservationTemplate.BoilerplateNarrativeDiv);
        Lines(EmitObservations()).Take(4).Select(ParseRoot).ShouldAllBe(other => other.GetProperty("status").GetString() == "final");
    }

    [Fact]
    public void GivenMissingUnitAndOneSidedRange_WhenParsed_ThenAbsentPartsHaveNoKeys()
    {
        // Act
        List<JsonElement> roots = Lines(EmitObservations()).Select(ParseRoot).ToList();

        // Assert
        KeysOf(roots[2].GetProperty("valueQuantity")).ShouldBe(["value"]);
        JsonElement lowOnly = roots[2].GetProperty("referenceRange").EnumerateArray().Single();
        KeysOf(lowOnly).ShouldBe(["low"]);
        KeysOf(lowOnly.GetProperty("low")).ShouldBe(["value"]);
        lowOnly.GetProperty("low").GetProperty("value").GetRawText().ShouldBe("1.005");

        JsonElement highOnly = roots[3].GetProperty("referenceRange").EnumerateArray().Single();
        KeysOf(highOnly).ShouldBe(["high"]);
        KeysOf(highOnly.GetProperty("high")).ShouldBe(["value", "unit"]);
    }

    [Fact]
    public void GivenObservationOutput_WhenParsed_ThenReferencesAndCodingsAreCorrect()
    {
        // Act
        List<JsonElement> roots = Lines(EmitObservations()).Select(ParseRoot).ToList();

        // Assert
        for (int i = 0; i < ObservationRows.Length; i++)
        {
            LabObservationValues row = ObservationRows[i];
            JsonElement root = roots[i];
            root.GetProperty("specimen").GetProperty("reference").GetString().ShouldBe("Specimen/" + row.SpecimenId);
            root.GetProperty("subject").GetProperty("reference").GetString().ShouldBe("Patient/" + row.PatientId);
            root.GetProperty("category")[0].GetProperty("coding")[0].GetProperty("code").GetString().ShouldBe("laboratory");
            JsonElement coding = root.GetProperty("code").GetProperty("coding")[0];
            coding.GetProperty("system").GetString().ShouldBe(Shape.ObservationCodeSystem);
            coding.GetProperty("display").GetString().ShouldBe(row.Display);
        }

        roots[1].GetProperty("valueString").GetString().ShouldBe(ObservationRows[1].ValueString);
        roots[1].GetProperty("note")[0].GetProperty("text").GetString().ShouldBe(ObservationRows[1].Note);
        JsonElement interpretation = roots[3].GetProperty("interpretation")[0].GetProperty("coding")[0];
        interpretation.GetProperty("system").GetString().ShouldBe("http://terminology.hl7.org/CodeSystem/v3-ObservationInterpretation");
        interpretation.GetProperty("code").GetString().ShouldBe("H");
    }

    [Fact]
    public void GivenSpecimenOutput_WhenParsed_ThenEscapedStringsRoundTrip()
    {
        // Act
        List<JsonElement> roots = Lines(EmitSpecimens()).Select(ParseRoot).ToList();

        // Assert
        for (int i = 0; i < SpecimenRows.Length; i++)
        {
            JsonElement coding = roots[i].GetProperty("type").GetProperty("coding")[0];
            coding.GetProperty("system").GetString().ShouldBe(Shape.SpecimenTypeSystem);
            coding.GetProperty("display").GetString().ShouldBe(SpecimenRows[i].TypeDisplay);
            roots[i].GetProperty("subject").GetProperty("reference").GetString().ShouldBe("Patient/" + SpecimenRows[i].PatientId);
        }
    }

    [Fact]
    public void GivenSpecimenRow_WhenEmitted_ThenCompactObjectWithoutTrailingNewline()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        BuildSpecimenEmitter(Shape).Write(in SpecimenRows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"Specimen\",\"id\":\"0193a000-0000-8000-8000-000000000101\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/lab-specimen\"]}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/lab-specimen\",\"value\":\"spec-1\"}]," +
            "\"type\":{\"coding\":[{\"system\":\"http://example.org/fhir/CodeSystem/specimen-type\",\"code\":\"spec-blood\",\"display\":\"Blood\"}]}," +
            "\"subject\":{\"reference\":\"Patient/0193a000-0000-8000-8000-0000000000aa\"}," +
            "\"collection\":{\"collectedDateTime\":\"2023-11-14T17:13:20-05:00\"}}");
    }

    [Fact]
    public void GivenObservationRow_WhenEmitted_ThenCompactObjectWithoutTrailingNewline()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new LabObservationEmitter(Shape).Write(in ObservationRows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"Observation\",\"id\":\"0193a000-0000-8000-8000-000000000201\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/lab-observation\"]}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/lab-observation\",\"value\":\"lab-1\"}]," +
            "\"status\":\"final\"," +
            "\"category\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/observation-category\",\"code\":\"laboratory\",\"display\":\"Laboratory\"}]}]," +
            "\"code\":{\"coding\":[{\"system\":\"http://example.org/fhir/CodeSystem/lab-item\",\"code\":\"lab-2001\",\"display\":\"Sodium\"}]}," +
            "\"subject\":{\"reference\":\"Patient/0193a000-0000-8000-8000-0000000000aa\"}," +
            "\"encounter\":{\"reference\":\"Encounter/0193a000-0000-8000-8000-0000000000bb\"}," +
            "\"specimen\":{\"reference\":\"Specimen/0193a000-0000-8000-8000-000000000101\"}," +
            "\"effectiveDateTime\":\"2023-11-14T17:18:20-05:00\"," +
            "\"valueQuantity\":{\"value\":139,\"unit\":\"mEq/L\"}," +
            "\"interpretation\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/v3-ObservationInterpretation\",\"code\":\"N\"}]}]," +
            "\"referenceRange\":[{\"low\":{\"value\":135,\"unit\":\"mEq/L\"},\"high\":{\"value\":145,\"unit\":\"mEq/L\"}}]}");
    }

    [Fact]
    public void GivenBothValueQuantityAndValueString_WhenEmitted_ThenThrows()
    {
        // Arrange
        LabObservationValues row = ObservationRows[0] with { ValueString = "139" };
        var emitter = new LabObservationEmitter(Shape);

        // Act / Assert
        Should.Throw<ArgumentException>(() => emitter.Write(in row, new ArrayBufferWriter<byte>()));
    }

    [Fact]
    public void GivenNeitherValueQuantityNorValueString_WhenEmitted_ThenThrows()
    {
        // Arrange
        LabObservationValues row = ObservationRows[0] with { Value = null };
        var emitter = new LabObservationEmitter(Shape);

        // Act / Assert
        Should.Throw<ArgumentException>(() => emitter.Write(in row, new ArrayBufferWriter<byte>()));
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("Code")]
    [InlineData("Display")]
    [InlineData("PatientId")]
    [InlineData("EncounterId")]
    [InlineData("SpecimenId")]
    [InlineData("ValueString")]
    [InlineData("Unit")]
    [InlineData("UnitCode")]
    [InlineData("Interpretation")]
    [InlineData("Note")]
    public void GivenEmptyObservationString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        LabObservationValues row = ObservationRows[3];
        row = field switch
        {
            "Id" => row with { Id = string.Empty },
            "IdentifierValue" => row with { IdentifierValue = string.Empty },
            "Code" => row with { Code = string.Empty },
            "Display" => row with { Display = string.Empty },
            "PatientId" => row with { PatientId = string.Empty },
            "EncounterId" => row with { EncounterId = string.Empty },
            "SpecimenId" => row with { SpecimenId = string.Empty },
            "ValueString" => row with { Value = null, ValueString = string.Empty },
            "Unit" => row with { Unit = string.Empty },
            "UnitCode" => row with { UnitCode = string.Empty },
            "Interpretation" => row with { Interpretation = string.Empty },
            "Note" => row with { Note = string.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var emitter = new LabObservationEmitter(Shape);
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => emitter.Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain(field);
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenEmptyUnitOnTextResultWithoutRange_WhenEmitted_ThenThrows()
    {
        // Arrange
        LabObservationValues row = ObservationRows[1] with { Unit = string.Empty };
        var emitter = new LabObservationEmitter(Shape);

        // Act / Assert
        Should.Throw<ArgumentException>(() => emitter.Write(in row, new ArrayBufferWriter<byte>()))
            .ParamName.ShouldBe("values.Unit");
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("TypeCode")]
    [InlineData("TypeDisplay")]
    [InlineData("PatientId")]
    public void GivenEmptySpecimenString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        SpecimenValues row = SpecimenRows[0];
        row = field switch
        {
            "Id" => row with { Id = string.Empty },
            "IdentifierValue" => row with { IdentifierValue = string.Empty },
            "TypeCode" => row with { TypeCode = string.Empty },
            "TypeDisplay" => row with { TypeDisplay = string.Empty },
            "PatientId" => row with { PatientId = string.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var emitter = BuildSpecimenEmitter(Shape);
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => emitter.Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain(field);
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenEmptyShapeCanonical_WhenConstructed_ThenThrows()
    {
        // Arrange
        LabShape shape = Shape with { ObservationCodeSystem = string.Empty, SpecimenProfile = string.Empty };

        // Act / Assert
        Should.Throw<ArgumentException>(() => new LabObservationEmitter(shape));
        Should.Throw<ArgumentException>(() => BuildSpecimenEmitter(shape));
    }

    [Fact]
    public void GivenExactSizeBuffer_WhenSpecimensEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange
        var emitter = BuildSpecimenEmitter(Shape);
        string worst = new('\u0001', 16);
        SpecimenValues[] rows = [.. SpecimenRows, new(worst, worst, worst, worst, worst, 1_700_000_000)];

        foreach (SpecimenValues row in rows)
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
    public void GivenExactSizeBuffer_WhenObservationsEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange
        var emitter = new LabObservationEmitter(Shape, "http://example.org/fhir/CodeSystem/local");
        string worst = new('\u0001', 16);
        var extreme = new ScaledDecimal(long.MinValue, 18);
        DecimalLiteral noisy = DecimalLiteral.WithFloatNoise(extreme);
        LabObservationValues[] rows =
        [
            .. ObservationRows,
            new(worst, worst, worst, worst, worst, worst, worst, 1_700_000_000, extreme, null, worst, extreme, extreme, worst, worst),
            new(worst, worst, worst, worst, worst, worst, worst, 1_700_000_000, null, worst, worst, extreme, extreme, worst, worst),
            new(worst, worst, worst, worst, worst, worst, worst, 1_700_000_000, noisy, null, worst, extreme, extreme, worst, worst, TimePrecision.Day, CodeForm.TextOnly, worst, Status: ObservationStatus.Corrected, Narrative: true),
            new(worst, worst, worst, worst, worst, worst, worst, 1_700_000_000, noisy, null, null, extreme, extreme, worst, worst, TimePrecision.Day, CodeForm.LocalSystem, worst, Status: ObservationStatus.Corrected, Narrative: true),
            new(worst, worst, worst, worst, worst, worst, worst, 1_700_000_000, noisy, null, null, extreme, extreme, worst, worst, TimePrecision.Second, CodeForm.LocalSystem),
            new(worst, worst, worst, worst, worst, worst, worst, 1_700_000_000, DecimalLiteral.WithFloatNoise(new ScaledDecimal(long.MaxValue, 0)), null, worst, null, null, null, null, TimePrecision.Day, CodeForm.TextOnly, worst),
            new(worst, worst, worst, worst, worst, worst, worst, 1_700_000_000, null, null, worst, extreme, extreme, null, worst, TimePrecision.Day, CodeForm.LocalSystem, worst, Status: ObservationStatus.Corrected, Narrative: true, System: worst, IssuedEpoch: 1_700_000_000, DataAbsentReason: new CodedValue(worst, worst)),
            new(worst, worst, worst, worst, worst, worst, worst, 1_700_000_000, noisy, null, worst, extreme, extreme, worst, worst, IssuedEpoch: 1_700_000_000),
        ];

        foreach (LabObservationValues row in rows)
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

    private static SpecimenEmitter BuildSpecimenEmitter(LabShape shape) => new(shape.SpecimenProfile, shape.SpecimenIdentifierSystem, shape.SpecimenTypeSystem);

    private static byte[] EmitSpecimens()
    {
        var emitter = BuildSpecimenEmitter(Shape);
        var output = new ArrayBufferWriter<byte>();
        foreach (SpecimenValues row in SpecimenRows)
        {
            emitter.Write(in row, output);
            output.Write("\n"u8);
        }

        return output.WrittenSpan.ToArray();
    }

    private static byte[] EmitObservations()
    {
        var emitter = new LabObservationEmitter(Shape);
        var output = new ArrayBufferWriter<byte>();
        foreach (LabObservationValues row in ObservationRows)
        {
            emitter.Write(in row, output);
            output.Write("\n"u8);
        }

        return output.WrittenSpan.ToArray();
    }

    private static IEnumerable<string> Lines(byte[] ndjson) =>
        Encoding.UTF8.GetString(ndjson).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static string[] KeysOf(JsonElement element) => element.EnumerateObject().Select(p => p.Name).ToArray();

    private static JsonElement ParseRoot(string line)
    {
        using JsonDocument document = JsonDocument.Parse(line);
        return document.RootElement.Clone();
    }

    private static string GoldenPath(string name) =>
        Path.Combine(RepoRoot.Find(), "test", "Ignixa.FhirFakes.Cohort.Tests", "Goldens", name);
}
