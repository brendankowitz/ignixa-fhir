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

public class MicrobiologyObservationEmitterTests
{
    private const string Profile = "http://example.org/fhir/StructureDefinition/microbiology-observation";
    private const string IdentifierSystem = "http://example.org/fhir/identifier/microbiology-observation";

    private static readonly MicrobiologyObservationValues[] Rows =
    [
        new(
            "0193a000-0000-8000-8000-000000000001",
            "fixture-patient-01-01",
            "600-7",
            "Bacteria identified in Blood by Culture",
            "0193a000-0000-8000-8000-0000000000aa",
            "0193a000-0000-8000-8000-0000000000bb",
            1_700_000_000,
            1_700_086_400,
            new CodedValue("10828004", "Positive"),
            Interpretation: null,
            "0193a000-0000-8000-8000-0000000000cc",
            DerivedFromId: null,
            MemberIds: ["org-\"2\""]),
        new(
            "org-\"2\"",
            "org \"2\"\\\tµ",
            "11475-1",
            "Microorganism \\ identified\t",
            "0193a000-0000-8000-8000-0000000000aa",
            "enc\n\u0001\u007f",
            1_720_000_000,
            1_720_086_400,
            new CodedValue("112283007", "Escherichia coli µ"),
            Interpretation: null,
            "spec-2",
            "test-\"1\"",
            MemberIds: ["susc-3", "susc-\"b\""]),
        new(
            "susc-3",
            "fixture-patient-01-03",
            "18864-9",
            "Ampicillin [Susceptibility]",
            "0193a000-0000-8000-8000-0000000000aa",
            "enc-3",
            1_704_067_200,
            1_704_153_600,
            Value: null,
            new CodedValue("R", "Resistant"),
            "spec-3",
            "org-3",
            Mic: new MicQuantity(">=", new ScaledDecimal(32, 0))),
        new("susc-4", "fixture-patient-01-04", "19000-9", "Vancomycin [Susceptibility]", "pat-4", "enc-4", 1_704_067_200, 1_704_153_600, Value: null, new CodedValue("S", "Susceptible"), "spec-4", DerivedFromId: null),
        new(
            "test-5",
            "fixture-patient-01-05",
            "600-7",
            "Bacteria identified in Blood by Culture",
            "pat-5",
            "enc-5",
            1_704_067_200,
            1_704_153_600,
            new CodedValue("260385009", "Negative"),
            Interpretation: null,
            "spec-5",
            DerivedFromId: null,
            Corrected: true,
            Narrative: true),
    ];

    [Fact]
    public void GivenRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(EmitterGoldens.Path("golden-microbiology-observation.ndjson"), Emit());

    [Fact]
    public void GivenOutput_WhenParsed_ThenPinnedKeyOrderWithValueOrInterpretationAndOptionalDerivedFrom()
    {
        // Act
        List<string[]> keys = [.. EmitterGoldens.Lines(Emit()).Select(EmitterGoldens.KeysOf)];

        // Assert
        string[] head = ["resourceType", "id", "meta", "identifier", "status", "category", "code", "subject", "encounter", "effectiveDateTime", "issued"];
        keys.Count.ShouldBe(Rows.Length);
        keys[0].ShouldBe([.. head, "valueCodeableConcept", "specimen", "hasMember"]);
        keys[1].ShouldBe([.. head, "valueCodeableConcept", "specimen", "hasMember", "derivedFrom"]);
        keys[2].ShouldBe([.. head, "valueQuantity", "interpretation", "specimen", "derivedFrom"]);
        keys[3].ShouldBe([.. head, "interpretation", "specimen"]);
        keys[4].ShouldBe(["resourceType", "id", "meta", "text", .. head[3..], "valueCodeableConcept", "specimen"]);
    }

    [Fact]
    public void GivenCorrectedRowWithNarrative_WhenParsed_ThenStatusCorrectedAndBoilerplateNarrative()
    {
        // Act
        List<JsonElement> roots = [.. EmitterGoldens.Lines(Emit()).Select(EmitterGoldens.ParseRoot)];

        // Assert
        roots[4].GetProperty("status").GetString().ShouldBe("corrected");
        roots[4].GetProperty("text").GetProperty("status").GetString().ShouldBe("generated");
        roots[4].GetProperty("text").GetProperty("div").GetString().ShouldBe(ObservationTemplate.BoilerplateNarrativeDiv);
        roots.Take(4).Select(root => root.GetProperty("status").GetString()).ShouldAllBe(status => status == "final");
        roots.Take(4).Count(root => root.TryGetProperty("text", out JsonElement text)).ShouldBe(0);
    }

    [Fact]
    public void GivenEscapedStrings_WhenParsed_ThenRoundTripExactly()
    {
        // Act
        List<JsonElement> roots = [.. EmitterGoldens.Lines(Emit()).Select(EmitterGoldens.ParseRoot)];

        // Assert
        for (int i = 0; i < Rows.Length; i++)
        {
            MicrobiologyObservationValues row = Rows[i];
            roots[i].GetProperty("id").GetString().ShouldBe(row.Id);
            roots[i].GetProperty("identifier")[0].GetProperty("system").GetString().ShouldBe(IdentifierSystem);
            roots[i].GetProperty("identifier")[0].GetProperty("value").GetString().ShouldBe(row.IdentifierValue);
            roots[i].GetProperty("code").GetProperty("coding")[0].GetProperty("display").GetString().ShouldBe(row.Display);
            roots[i].GetProperty("encounter").GetProperty("reference").GetString().ShouldBe($"Encounter/{row.EncounterId}");
            roots[i].GetProperty("specimen").GetProperty("reference").GetString().ShouldBe($"Specimen/{row.SpecimenId}");
            if (row.Value is { } value)
            {
                JsonElement coding = roots[i].GetProperty("valueCodeableConcept").GetProperty("coding")[0];
                coding.GetProperty("system").GetString().ShouldBe("http://snomed.info/sct");
                coding.GetProperty("code").GetString().ShouldBe(value.Code);
                coding.GetProperty("display").GetString().ShouldBe(value.Display);
            }

            if (row.DerivedFromId is { } derivedFrom)
            {
                roots[i].GetProperty("derivedFrom")[0].GetProperty("reference").GetString().ShouldBe($"Observation/{derivedFrom}");
            }

            List<string> members = roots[i].TryGetProperty("hasMember", out JsonElement hasMember)
                ? [.. hasMember.EnumerateArray().Select(member => member.GetProperty("reference").GetString()!)]
                : [];
            members.ShouldBe([.. (row.MemberIds ?? []).Select(id => $"Observation/{id}")]);
        }
    }

    [Fact]
    public void GivenMicWithoutComparator_WhenEmitted_ThenQuantityHasValueAndUcumMicrogramsPerMillilitre()
    {
        // Arrange
        MicrobiologyObservationValues row = Rows[3] with { Mic = new MicQuantity(null, new ScaledDecimal(5, 1)) };
        var output = new ArrayBufferWriter<byte>();

        // Act
        new MicrobiologyObservationEmitter(Profile, IdentifierSystem).Write(in row, output);

        // Assert
        JsonElement quantity = EmitterGoldens.ParseRoot(Encoding.UTF8.GetString(output.WrittenSpan)).GetProperty("valueQuantity");
        quantity.EnumerateObject().Select(p => p.Name).ShouldBe(["value", "unit", "system", "code"]);
        quantity.GetProperty("value").GetRawText().ShouldBe("0.5");
        quantity.GetProperty("code").GetString().ShouldBe("ug/mL");
    }

    [Fact]
    public void GivenMicBesideACodedValue_WhenEmitted_ThenThrowsAndWritesNothing() =>
        AssertRejected(Rows[0] with { Mic = new MicQuantity(null, new ScaledDecimal(1, 0)) });

    [Fact]
    public void GivenCultureRow_WhenEmitted_ThenCompactObjectWithoutTrailingNewline()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new MicrobiologyObservationEmitter(Profile, IdentifierSystem).Write(in Rows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"Observation\",\"id\":\"0193a000-0000-8000-8000-000000000001\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/microbiology-observation\"]}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/microbiology-observation\",\"value\":\"fixture-patient-01-01\"}]," +
            "\"status\":\"final\"," +
            "\"category\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/observation-category\",\"code\":\"laboratory\",\"display\":\"Laboratory\"}]}]," +
            "\"code\":{\"coding\":[{\"system\":\"http://loinc.org\",\"code\":\"600-7\",\"display\":\"Bacteria identified in Blood by Culture\"}]}," +
            "\"subject\":{\"reference\":\"Patient/0193a000-0000-8000-8000-0000000000aa\"}," +
            "\"encounter\":{\"reference\":\"Encounter/0193a000-0000-8000-8000-0000000000bb\"}," +
            "\"effectiveDateTime\":\"2023-11-14T17:13:20-05:00\"," +
            "\"issued\":\"2023-11-15T17:13:20-05:00\"," +
            "\"valueCodeableConcept\":{\"coding\":[{\"system\":\"http://snomed.info/sct\",\"code\":\"10828004\",\"display\":\"Positive\"}]}," +
            "\"specimen\":{\"reference\":\"Specimen/0193a000-0000-8000-8000-0000000000cc\"}," +
            "\"hasMember\":[{\"reference\":\"Observation/org-\\\"2\\\"\"}]}");
    }

    [Fact]
    public void GivenSusceptibilityRow_WhenEmitted_ThenMicThenInterpretationThenSpecimenThenDerivedFrom()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new MicrobiologyObservationEmitter(Profile, IdentifierSystem).Write(in Rows[2], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldEndWith(
            "\"effectiveDateTime\":\"2023-12-31T19:00:00-05:00\"," +
            "\"issued\":\"2024-01-01T19:00:00-05:00\"," +
            "\"valueQuantity\":{\"value\":32,\"comparator\":\">=\",\"unit\":\"ug/mL\",\"system\":\"http://unitsofmeasure.org\",\"code\":\"ug/mL\"}," +
            "\"interpretation\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/v3-ObservationInterpretation\",\"code\":\"R\",\"display\":\"Resistant\"}]}]," +
            "\"specimen\":{\"reference\":\"Specimen/spec-3\"}," +
            "\"derivedFrom\":[{\"reference\":\"Observation/org-3\"}]}");
    }

    [Fact]
    public void GivenBothValueAndInterpretation_WhenEmitted_ThenThrowsAndWritesNothing() =>
        AssertRejected(Rows[0] with { Interpretation = new CodedValue("S", "Susceptible") });

    [Fact]
    public void GivenNeitherValueNorInterpretation_WhenEmitted_ThenThrowsAndWritesNothing() =>
        AssertRejected(Rows[0] with { Value = null });

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("Code")]
    [InlineData("Display")]
    [InlineData("PatientId")]
    [InlineData("EncounterId")]
    [InlineData("SpecimenId")]
    [InlineData("DerivedFromId")]
    [InlineData("Value.Code")]
    [InlineData("Value.Display")]
    [InlineData("Interpretation.Code")]
    [InlineData("Interpretation.Display")]
    [InlineData("MemberIds")]
    [InlineData("Mic.Comparator")]
    public void GivenEmptyString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        MicrobiologyObservationValues row = field switch
        {
            "MemberIds" => Rows[1] with { MemberIds = ["susc-3", string.Empty] },
            "Mic.Comparator" => Rows[2] with { Mic = new MicQuantity(string.Empty, new ScaledDecimal(1, 0)) },
            "Id" => Rows[1] with { Id = string.Empty },
            "IdentifierValue" => Rows[1] with { IdentifierValue = string.Empty },
            "Code" => Rows[1] with { Code = string.Empty },
            "Display" => Rows[1] with { Display = string.Empty },
            "PatientId" => Rows[1] with { PatientId = string.Empty },
            "EncounterId" => Rows[1] with { EncounterId = string.Empty },
            "SpecimenId" => Rows[1] with { SpecimenId = string.Empty },
            "DerivedFromId" => Rows[1] with { DerivedFromId = string.Empty },
            "Value.Code" => Rows[1] with { Value = new CodedValue(string.Empty, "x") },
            "Value.Display" => Rows[1] with { Value = new CodedValue("x", string.Empty) },
            "Interpretation.Code" => Rows[2] with { Interpretation = new CodedValue(string.Empty, "x") },
            "Interpretation.Display" => Rows[2] with { Interpretation = new CodedValue("x", string.Empty) },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new MicrobiologyObservationEmitter(Profile, IdentifierSystem).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain(field);
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenExactSizeBuffer_WhenEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange: the worst rows escape every character to six bytes, in every value and derivedFrom form.
        string worst = new('\u0001', 16);
        var coded = new CodedValue(worst, worst);
        MicrobiologyObservationValues[] rows =
        [
            .. Rows,
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, 1_700_086_400, coded, Interpretation: null, worst, DerivedFromId: null),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, 1_700_086_400, coded, Interpretation: null, worst, worst),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, 1_700_086_400, Value: null, coded, worst, worst),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, 1_700_086_400, Value: null, coded, worst, DerivedFromId: null),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, 1_700_086_400, coded, Interpretation: null, worst, worst, Corrected: true, Narrative: true),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, 1_700_086_400, Value: null, coded, worst, worst, Corrected: true),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, 1_700_086_400, coded, Interpretation: null, worst, worst, Narrative: true, System: worst, MemberIds: [worst, worst, worst]),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, 1_700_086_400, Value: null, coded, worst, worst, Mic: new MicQuantity(worst, new ScaledDecimal(long.MinValue, 18))),
            new(worst, worst, worst, worst, worst, worst, 1_700_000_000, 1_700_086_400, Value: null, coded, worst, worst, Mic: new MicQuantity(null, new ScaledDecimal(long.MinValue, 18))),
        ];

        // Act / Assert
        EmitterGoldens.AssertExactSize(rows, (in MicrobiologyObservationValues row, IBufferWriter<byte> output) => new MicrobiologyObservationEmitter(Profile, IdentifierSystem).Write(in row, output));
    }

    private static void AssertRejected(MicrobiologyObservationValues row)
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new MicrobiologyObservationEmitter(Profile, IdentifierSystem).Write(in row, output));

        // Assert
        exception.Message.ShouldContain(row.Id);
        output.WrittenCount.ShouldBe(0);
    }

    private static byte[] Emit() =>
        EmitterGoldens.Ndjson(Rows, (in MicrobiologyObservationValues row, IBufferWriter<byte> output) => new MicrobiologyObservationEmitter(Profile, IdentifierSystem).Write(in row, output));
}
