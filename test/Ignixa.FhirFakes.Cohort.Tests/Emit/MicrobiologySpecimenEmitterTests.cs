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

public class MicrobiologySpecimenEmitterTests
{
    private const string Profile = "http://example.org/fhir/StructureDefinition/microbiology-specimen";
    private const string IdentifierSystem = "http://example.org/fhir/identifier/microbiology-specimen";
    private const string TypeSystem = "http://terminology.hl7.org/CodeSystem/v2-0487";

    private static readonly SpecimenValues[] Rows =
    [
        new("0193a000-0000-8000-8000-000000000001", "fixture-patient-01-01", "BLD", "Whole blood", "0193a000-0000-8000-8000-0000000000aa", 1_700_000_000),
        new("specimen-\"2\"", "acc \"2\"\\\tµ", "UR", "Urine \\ µ\t", "pat\n\u0001\u007f", 1_720_000_000),
    ];

    [Fact]
    public void GivenRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(EmitterGoldens.Path("golden-microbiology-specimen.ndjson"), Emit());

    [Fact]
    public void GivenOutput_WhenParsed_ThenPinnedKeyOrder() =>
        EmitterGoldens.Lines(Emit()).Select(EmitterGoldens.KeysOf)
            .ShouldAllBe(keys => keys.SequenceEqual(new[] { "resourceType", "id", "meta", "identifier", "type", "subject", "collection" }));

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
            JsonElement coding = roots[i].GetProperty("type").GetProperty("coding")[0];
            coding.GetProperty("code").GetString().ShouldBe(Rows[i].TypeCode);
            coding.GetProperty("display").GetString().ShouldBe(Rows[i].TypeDisplay);
            roots[i].GetProperty("subject").GetProperty("reference").GetString().ShouldBe($"Patient/{Rows[i].PatientId}");
        }
    }

    [Fact]
    public void GivenRow_WhenEmitted_ThenCompactObjectWithoutTrailingNewline()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new SpecimenEmitter(Profile, IdentifierSystem, TypeSystem).Write(in Rows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"Specimen\",\"id\":\"0193a000-0000-8000-8000-000000000001\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/microbiology-specimen\"]}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/microbiology-specimen\",\"value\":\"fixture-patient-01-01\"}]," +
            "\"type\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/v2-0487\",\"code\":\"BLD\",\"display\":\"Whole blood\"}]}," +
            "\"subject\":{\"reference\":\"Patient/0193a000-0000-8000-8000-0000000000aa\"}," +
            "\"collection\":{\"collectedDateTime\":\"2023-11-14T17:13:20-05:00\"}}");
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("TypeCode")]
    [InlineData("TypeDisplay")]
    [InlineData("PatientId")]
    public void GivenEmptyString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        SpecimenValues row = field switch
        {
            "Id" => Rows[0] with { Id = string.Empty },
            "IdentifierValue" => Rows[0] with { IdentifierValue = string.Empty },
            "TypeCode" => Rows[0] with { TypeCode = string.Empty },
            "TypeDisplay" => Rows[0] with { TypeDisplay = string.Empty },
            "PatientId" => Rows[0] with { PatientId = string.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new SpecimenEmitter(Profile, IdentifierSystem, TypeSystem).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain(field);
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenExactSizeBuffer_WhenEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange: the worst row escapes every character to six bytes.
        string worst = new('\u0001', 16);
        SpecimenValues[] rows = [.. Rows, new(worst, worst, worst, worst, worst, 1_700_000_000)];

        // Act / Assert
        EmitterGoldens.AssertExactSize(rows, (in SpecimenValues row, IBufferWriter<byte> output) => new SpecimenEmitter(Profile, IdentifierSystem, TypeSystem).Write(in row, output));
    }

    private static byte[] Emit() =>
        EmitterGoldens.Ndjson(Rows, (in SpecimenValues row, IBufferWriter<byte> output) => new SpecimenEmitter(Profile, IdentifierSystem, TypeSystem).Write(in row, output));
}
