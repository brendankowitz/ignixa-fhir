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

public class DatetimeObservationEmitterTests
{
    private static readonly ChartShape Shape = new(
        "http://example.org/fhir/StructureDefinition/datetime-observation",
        "http://example.org/fhir/identifier/chart-observation",
        "http://snomed.info/sct",
        "procedure");

    private static readonly DatetimeObservationValues[] Rows =
    [
        new(
            "0193a000-0000-8000-8000-000000000001",
            "fixture-patient-01-01",
            "233527006",
            "Central venous cannula insertion",
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000bb",
            1_700_000_000,
            1_699_990_000,
            IssuedEpoch: 1_700_000_600),
        new("dt-\"2\"", "dt \"2\"\\\tµ", "X\"1\"", "Line1\nLine2\r\u0001\b\f\u001f\u007f", "pat-2", "enc\n2", 1_720_000_000, 1_720_000_000),
    ];

    [Fact]
    public void GivenRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(EmitterGoldens.Path("golden-datetime-observation.ndjson"), Emit());

    [Fact]
    public void GivenOutput_WhenParsed_ThenPinnedKeyOrderWithIssuedAfterEffectiveWhenSet()
    {
        // Act
        List<string[]> keys = [.. EmitterGoldens.Lines(Emit()).Select(EmitterGoldens.KeysOf)];

        // Assert
        string[] head = ["resourceType", "id", "meta", "identifier", "status", "category", "code", "subject", "encounter", "effectiveDateTime"];
        keys[0].ShouldBe([.. head, "issued", "valueDateTime"]);
        keys[1].ShouldBe([.. head, "valueDateTime"]);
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
            roots[i].GetProperty("identifier")[0].GetProperty("system").GetString().ShouldBe(Shape.IdentifierSystem);
            roots[i].GetProperty("identifier")[0].GetProperty("value").GetString().ShouldBe(Rows[i].IdentifierValue);
            JsonElement coding = roots[i].GetProperty("code").GetProperty("coding")[0];
            coding.GetProperty("system").GetString().ShouldBe(Shape.CodeSystem);
            coding.GetProperty("code").GetString().ShouldBe(Rows[i].Code);
            coding.GetProperty("display").GetString().ShouldBe(Rows[i].Display);
            roots[i].GetProperty("encounter").GetProperty("reference").GetString().ShouldBe($"Encounter/{Rows[i].EncounterId}");
            DateTimeOffset.Parse(roots[i].GetProperty("valueDateTime").GetString()!, System.Globalization.CultureInfo.InvariantCulture)
                .ToUnixTimeSeconds().ShouldBe(Rows[i].ValueEpoch);
        }
    }

    [Fact]
    public void GivenRow_WhenEmitted_ThenCompactObjectWithoutTrailingNewline()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new DatetimeObservationEmitter(Shape).Write(in Rows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"Observation\",\"id\":\"0193a000-0000-8000-8000-000000000001\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/datetime-observation\"]}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/chart-observation\",\"value\":\"fixture-patient-01-01\"}]," +
            "\"status\":\"final\"," +
            "\"category\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/observation-category\",\"code\":\"procedure\",\"display\":\"Procedure\"}]}]," +
            "\"code\":{\"coding\":[{\"system\":\"http://snomed.info/sct\",\"code\":\"233527006\",\"display\":\"Central venous cannula insertion\"}]}," +
            "\"subject\":{\"reference\":\"Patient/0193a000-0000-8000-8000-0000000000aa\"}," +
            "\"encounter\":{\"reference\":\"Encounter/0193a000-0000-8000-8000-0000000000bb\"}," +
            "\"effectiveDateTime\":\"2023-11-14T17:13:20-05:00\"," +
            "\"issued\":\"2023-11-14T17:23:20-05:00\"," +
            "\"valueDateTime\":\"2023-11-14T14:26:40-05:00\"}");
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
        DatetimeObservationValues row = field switch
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
        ArgumentException exception = Should.Throw<ArgumentException>(() => new DatetimeObservationEmitter(Shape).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain(field);
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenEmptyShapeValue_WhenEmitterBuilt_ThenThrows()
    {
        Should.Throw<ArgumentException>(() => new DatetimeObservationEmitter(Shape with { Profile = string.Empty }));
        Should.Throw<ArgumentException>(() => new DatetimeObservationEmitter(Shape with { IdentifierSystem = string.Empty }));
        Should.Throw<ArgumentException>(() => new DatetimeObservationEmitter(Shape with { CodeSystem = string.Empty }));
        Should.Throw<ArgumentException>(() => new DatetimeObservationEmitter(Shape with { Category = string.Empty }));
    }

    [Fact]
    public void GivenExactSizeBuffer_WhenEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange: the worst row escapes every character to six bytes, and its instants are the widest the writer formats.
        string worst = new('\u0001', 16);
        DatetimeObservationValues[] rows =
        [
            .. Rows,
            new(worst, worst, worst, worst, worst, worst, 253_402_300_799, -62_135_596_800 + 86_400),
            new(worst, worst, worst, worst, worst, worst, 253_402_300_799, -62_135_596_800 + 86_400, IssuedEpoch: 253_402_300_799, System: worst),
        ];

        // Act / Assert
        EmitterGoldens.AssertExactSize(rows, (in DatetimeObservationValues row, IBufferWriter<byte> output) => new DatetimeObservationEmitter(Shape).Write(in row, output));
    }

    private static byte[] Emit() =>
        EmitterGoldens.Ndjson(Rows, (in DatetimeObservationValues row, IBufferWriter<byte> output) => new DatetimeObservationEmitter(Shape).Write(in row, output));
}
