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

public class ReferenceEmitterTests
{
    private const string OrganizationId = "0193a000-0000-8000-8000-0000000000f0";
    private const string SiteId = "0193a000-0000-8000-8000-0000000000f1";
    private const string Worst = "\u0001\u0001\u0001\u0001\u0001\u0001\u0001\u0001\u0001\u0001\u0001\u0001\u0001\u0001\u0001\u0001";

    private static readonly ReferenceShape Shape = new(
        "http://example.org/fhir/StructureDefinition/organization",
        "http://example.org/fhir/identifier/organization",
        "http://example.org/fhir/StructureDefinition/location",
        "http://example.org/fhir/identifier/location",
        "http://example.org/fhir/StructureDefinition/medication",
        "http://example.org/fhir/StructureDefinition/compound-medication",
        "http://example.org/fhir/identifier/medication");

    private static readonly OrganizationValues[] OrganizationRows =
    [
        new(OrganizationId, "0", "Hospital 0"),
        new("0193a000-0000-8000-8000-0000000000f9", "17", "St. \"Mary's\" \\ µ"),
    ];

    private static readonly LocationValues[] LocationRows =
    [
        // The facility's building: no type, no parent.
        new(SiteId, "0-000000000000000001", "Hospital 0 main building", null, null, "bu", "Building", OrganizationId, null),

        // A unit within it.
        new("0193a000-0000-8000-8000-0000000000f2", "0-000000000000000002", "Medical Intensive Care Unit", "ICU", "Intensive care unit", "wa", "Ward", OrganizationId, SiteId),
    ];

    private static readonly MedicationValues[] CatalogRows =
    [
        new("0193a000-0000-8000-8000-000000000a01", "0-000000000000000003", "161"),
        new("0193a000-0000-8000-8000-000000000a02", "0-000000000000000004", "8591\"", "http://example.org/fhir/CodeSystem/drug"),
    ];

    private static readonly CompoundMedicationValues[] CompoundRows =
    [
        new("0193a000-0000-8000-8000-000000000b01", "0-000000000000000005", "piperacillin / tazobactam", ["0193a000-0000-8000-8000-000000000a11", "0193a000-0000-8000-8000-000000000a12"]),
        new(
            "0193a000-0000-8000-8000-000000000b02",
            "0-000000000000000006",
            "glucose <5%> & sodium chloride",
            ["0193a000-0000-8000-8000-000000000a13", "0193a000-0000-8000-8000-000000000a14", "0193a000-0000-8000-8000-000000000a02"]),
    ];

    [Fact]
    public void GivenOrganizationRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(GoldenPath("golden-organization.ndjson"), Emit(OrganizationRows, (in OrganizationValues r, IBufferWriter<byte> o) => new OrganizationEmitter(Shape).Write(in r, o)));

    [Fact]
    public void GivenLocationRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(GoldenPath("golden-location.ndjson"), Emit(LocationRows, (in LocationValues r, IBufferWriter<byte> o) => new LocationEmitter(Shape).Write(in r, o)));

    [Fact]
    public void GivenCatalogRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(GoldenPath("golden-medication-catalog-entry.ndjson"), Emit(CatalogRows, (in MedicationValues r, IBufferWriter<byte> o) => new MedicationEmitter(Shape).WriteCatalogEntry(in r, o)));

    [Fact]
    public void GivenCompoundRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(GoldenPath("golden-compound-medication.ndjson"), Emit(CompoundRows, (in CompoundMedicationValues r, IBufferWriter<byte> o) => new MedicationEmitter(Shape).WriteCompound(in r, o)));

    [Fact]
    public void GivenOrganizationRow_WhenEmitted_ThenCompactObjectWithPinnedShape()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new OrganizationEmitter(Shape).Write(in OrganizationRows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"Organization\",\"id\":\"" + OrganizationId + "\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/organization\"]}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/organization\",\"value\":\"0\"}]," +
            "\"active\":true," +
            "\"type\":[{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/organization-type\",\"code\":\"prov\",\"display\":\"Healthcare Provider\"}]}]," +
            "\"name\":\"Hospital 0\"}");
    }

    [Fact]
    public void GivenLocationRows_WhenParsed_ThenPinnedKeyOrderAndNoAbsentKeys()
    {
        // Act
        List<JsonElement> roots = [.. Lines(Emit(LocationRows, (in LocationValues r, IBufferWriter<byte> o) => new LocationEmitter(Shape).Write(in r, o))).Select(ParseRoot)];

        // Assert
        KeysOf(roots[0]).ShouldBe(["resourceType", "id", "meta", "identifier", "status", "name", "mode", "physicalType", "managingOrganization"]);
        KeysOf(roots[1]).ShouldBe(["resourceType", "id", "meta", "identifier", "status", "name", "mode", "type", "physicalType", "managingOrganization", "partOf"]);
        roots[1].GetProperty("type")[0].GetProperty("coding")[0].GetProperty("system").GetString().ShouldBe("http://terminology.hl7.org/CodeSystem/v3-RoleCode");
        roots[1].GetProperty("physicalType").GetProperty("coding")[0].GetProperty("system").GetString().ShouldBe("http://terminology.hl7.org/CodeSystem/location-physical-type");
        roots[1].GetProperty("managingOrganization").GetProperty("reference").GetString().ShouldBe("Organization/" + OrganizationId);
        roots[1].GetProperty("partOf").GetProperty("reference").GetString().ShouldBe("Location/" + SiteId);
    }

    [Fact]
    public void GivenMedicationRows_WhenParsed_ThenPinnedKeyOrder()
    {
        // Act
        JsonElement catalog = ParseRoot(Lines(Emit(CatalogRows, (in MedicationValues r, IBufferWriter<byte> o) => new MedicationEmitter(Shape).WriteCatalogEntry(in r, o))).First());
        JsonElement compound = ParseRoot(Lines(Emit(CompoundRows, (in CompoundMedicationValues r, IBufferWriter<byte> o) => new MedicationEmitter(Shape).WriteCompound(in r, o))).First());

        // Assert
        KeysOf(catalog).ShouldBe(["resourceType", "id", "meta", "identifier", "code", "status"]);
        KeysOf(compound).ShouldBe(["resourceType", "id", "meta", "text", "identifier", "status", "ingredient"]);
        catalog.GetProperty("meta").GetProperty("profile")[0].GetString().ShouldBe(Shape.MedicationProfile);
        compound.GetProperty("meta").GetProperty("profile")[0].GetString().ShouldBe(Shape.CompoundMedicationProfile);
        compound.GetProperty("ingredient").GetArrayLength().ShouldBe(2);
    }

    [Fact]
    public void GivenCatalogRow_WhenEmitted_ThenCodedWithoutDisplay()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new MedicationEmitter(Shape).WriteCatalogEntry(in CatalogRows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"Medication\",\"id\":\"0193a000-0000-8000-8000-000000000a01\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/medication\"]}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/medication\",\"value\":\"0-000000000000000003\"}]," +
            "\"code\":{\"coding\":[{\"system\":\"http://www.nlm.nih.gov/research/umls/rxnorm\",\"code\":\"161\"}]}," +
            "\"status\":\"active\"}");
    }

    [Fact]
    public void GivenCompoundRow_WhenEmitted_ThenNarrativeOfItsTextAndOneReferencePerIngredientMedication()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new MedicationEmitter(Shape).WriteCompound(in CompoundRows[1], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"Medication\",\"id\":\"0193a000-0000-8000-8000-000000000b02\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/compound-medication\"]}," +
            "\"text\":{\"status\":\"generated\",\"div\":\"<div xmlns=\\\"http://www.w3.org/1999/xhtml\\\"><p>glucose &lt;5%&gt; &amp; sodium chloride</p></div>\"}," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/medication\",\"value\":\"0-000000000000000006\"}]," +
            "\"status\":\"active\"," +
            "\"ingredient\":[{\"itemReference\":{\"reference\":\"Medication/0193a000-0000-8000-8000-000000000a13\"}}," +
            "{\"itemReference\":{\"reference\":\"Medication/0193a000-0000-8000-8000-000000000a14\"}}," +
            "{\"itemReference\":{\"reference\":\"Medication/0193a000-0000-8000-8000-000000000a02\"}}]}");
    }

    [Fact]
    public void GivenEscapingStrings_WhenReferenceResourcesParsed_ThenStringsRoundTrip()
    {
        // Arrange
        const string Tricky = "a \"b\" \\ c\t\n\u0001 µ";
        OrganizationValues organization = OrganizationRows[0] with { IdentifierValue = Tricky, Name = Tricky };
        LocationValues location = LocationRows[1] with { IdentifierValue = Tricky, Name = Tricky, TypeCode = Tricky, TypeDisplay = Tricky, PhysicalTypeCode = Tricky, PhysicalTypeDisplay = Tricky };
        MedicationValues catalog = CatalogRows[0] with { IdentifierValue = Tricky, Code = Tricky, System = Tricky };
        CompoundMedicationValues compound = CompoundRows[0] with { IdentifierValue = Tricky, Text = Tricky, IngredientIds = [Tricky] };

        // Act
        JsonElement org = ParseRoot(Lines(Emit([organization], (in OrganizationValues r, IBufferWriter<byte> o) => new OrganizationEmitter(Shape).Write(in r, o))).Single());
        JsonElement loc = ParseRoot(Lines(Emit([location], (in LocationValues r, IBufferWriter<byte> o) => new LocationEmitter(Shape).Write(in r, o))).Single());
        JsonElement med = ParseRoot(Lines(Emit([catalog], (in MedicationValues r, IBufferWriter<byte> o) => new MedicationEmitter(Shape).WriteCatalogEntry(in r, o))).Single());
        JsonElement mix = ParseRoot(Lines(Emit([compound], (in CompoundMedicationValues r, IBufferWriter<byte> o) => new MedicationEmitter(Shape).WriteCompound(in r, o))).Single());

        // Assert
        org.GetProperty("identifier")[0].GetProperty("value").GetString().ShouldBe(Tricky);
        org.GetProperty("name").GetString().ShouldBe(Tricky);
        loc.GetProperty("identifier")[0].GetProperty("value").GetString().ShouldBe(Tricky);
        med.GetProperty("identifier")[0].GetProperty("value").GetString().ShouldBe(Tricky);
        mix.GetProperty("identifier")[0].GetProperty("value").GetString().ShouldBe(Tricky);
        loc.GetProperty("identifier")[0].GetProperty("system").GetString().ShouldBe(Shape.LocationIdentifierSystem);
        med.GetProperty("identifier")[0].GetProperty("system").GetString().ShouldBe(Shape.MedicationIdentifierSystem);
        mix.GetProperty("identifier")[0].GetProperty("system").GetString().ShouldBe(Shape.MedicationIdentifierSystem);
        loc.GetProperty("name").GetString().ShouldBe(Tricky);
        loc.GetProperty("type")[0].GetProperty("coding")[0].GetProperty("code").GetString().ShouldBe(Tricky);
        loc.GetProperty("type")[0].GetProperty("coding")[0].GetProperty("display").GetString().ShouldBe(Tricky);
        loc.GetProperty("physicalType").GetProperty("coding")[0].GetProperty("code").GetString().ShouldBe(Tricky);
        loc.GetProperty("physicalType").GetProperty("coding")[0].GetProperty("display").GetString().ShouldBe(Tricky);
        med.GetProperty("code").GetProperty("coding")[0].GetProperty("code").GetString().ShouldBe(Tricky);
        med.GetProperty("code").GetProperty("coding")[0].GetProperty("system").GetString().ShouldBe(Tricky);
        mix.GetProperty("text").GetProperty("div").GetString().ShouldBe("<div xmlns=\"http://www.w3.org/1999/xhtml\"><p>a \"b\" \\ c\t\n\u0001 µ</p></div>");
        mix.GetProperty("ingredient")[0].GetProperty("itemReference").GetProperty("reference").GetString().ShouldBe($"Medication/{Tricky}");
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("Name")]
    public void GivenEmptyOrganizationString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        OrganizationValues row = field switch
        {
            "Id" => OrganizationRows[0] with { Id = string.Empty },
            "IdentifierValue" => OrganizationRows[0] with { IdentifierValue = string.Empty },
            "Name" => OrganizationRows[0] with { Name = string.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };

        // Act / Assert
        AssertRejected(field, output => new OrganizationEmitter(Shape).Write(in row, output));
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("Name")]
    [InlineData("TypeCode")]
    [InlineData("TypeDisplay")]
    [InlineData("PhysicalTypeCode")]
    [InlineData("PhysicalTypeDisplay")]
    [InlineData("ManagingOrganizationId")]
    [InlineData("PartOfId")]
    public void GivenEmptyLocationString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        LocationValues unit = LocationRows[1];
        LocationValues row = field switch
        {
            "Id" => unit with { Id = string.Empty },
            "IdentifierValue" => unit with { IdentifierValue = string.Empty },
            "Name" => unit with { Name = string.Empty },
            "TypeCode" => unit with { TypeCode = string.Empty },
            "TypeDisplay" => unit with { TypeDisplay = string.Empty },
            "PhysicalTypeCode" => unit with { PhysicalTypeCode = string.Empty },
            "PhysicalTypeDisplay" => unit with { PhysicalTypeDisplay = string.Empty },
            "ManagingOrganizationId" => unit with { ManagingOrganizationId = string.Empty },
            "PartOfId" => unit with { PartOfId = string.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };

        // Act / Assert
        AssertRejected(field, output => new LocationEmitter(Shape).Write(in row, output));
    }

    [Theory]
    [InlineData("TypeCode")]
    [InlineData("TypeDisplay")]
    public void GivenHalfOfLocationType_WhenEmitted_ThenThrowsAndWritesNothing(string missing)
    {
        // Arrange
        LocationValues row = missing == "TypeCode" ? LocationRows[1] with { TypeCode = null } : LocationRows[1] with { TypeDisplay = null };

        // Act / Assert
        AssertRejected("Type", output => new LocationEmitter(Shape).Write(in row, output));
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("Code")]
    [InlineData("System")]
    public void GivenEmptyCatalogString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        MedicationValues row = field switch
        {
            "Id" => CatalogRows[0] with { Id = string.Empty },
            "IdentifierValue" => CatalogRows[0] with { IdentifierValue = string.Empty },
            "Code" => CatalogRows[0] with { Code = string.Empty },
            "System" => CatalogRows[0] with { System = string.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };

        // Act / Assert
        AssertRejected(field, output => new MedicationEmitter(Shape).WriteCatalogEntry(in row, output));
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("Text")]
    [InlineData("Ingredient")]
    [InlineData("IngredientIds")]
    public void GivenEmptyCompoundStringOrNoIngredients_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        CompoundMedicationValues compound = CompoundRows[1];
        CompoundMedicationValues row = field switch
        {
            "Id" => compound with { Id = string.Empty },
            "IdentifierValue" => compound with { IdentifierValue = string.Empty },
            "Text" => compound with { Text = string.Empty },
            "Ingredient" => compound with { IngredientIds = [compound.IngredientIds[0], string.Empty] },
            "IngredientIds" => compound with { IngredientIds = [] },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };

        // Act / Assert
        AssertRejected(field, output => new MedicationEmitter(Shape).WriteCompound(in row, output));
    }

    [Fact]
    public void GivenEmptyShapeCanonical_WhenConstructed_ThenThrows()
    {
        // Act / Assert
        Should.Throw<ArgumentException>(() => new OrganizationEmitter(Shape with { OrganizationProfile = string.Empty }));
        Should.Throw<ArgumentException>(() => new OrganizationEmitter(Shape with { OrganizationIdentifierSystem = string.Empty }));
        Should.Throw<ArgumentException>(() => new LocationEmitter(Shape with { LocationProfile = string.Empty }));
        Should.Throw<ArgumentException>(() => new LocationEmitter(Shape with { LocationIdentifierSystem = string.Empty }));
        Should.Throw<ArgumentException>(() => new MedicationEmitter(Shape with { MedicationIdentifierSystem = string.Empty }));
        Should.Throw<ArgumentException>(() => new MedicationEmitter(Shape with { MedicationProfile = string.Empty }));
        Should.Throw<ArgumentException>(() => new MedicationEmitter(Shape with { CompoundMedicationProfile = string.Empty }));
    }

    [Fact]
    public void GivenExactSizeBuffer_WhenReferenceResourcesEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange
        var organizations = new OrganizationEmitter(Shape);
        var locations = new LocationEmitter(Shape);
        var medications = new MedicationEmitter(Shape);
        OrganizationValues[] organizationRows = [.. OrganizationRows, new(Worst, Worst, Worst)];
        LocationValues[] locationRows =
        [
            .. LocationRows,
            new(Worst, Worst, Worst, Worst, Worst, Worst, Worst, Worst, Worst),
            new(Worst, Worst, Worst, null, null, Worst, Worst, Worst, null),
        ];
        MedicationValues[] catalogRows = [.. CatalogRows, new(Worst, Worst, Worst, Worst), new(Worst, Worst, Worst)];
        CompoundMedicationValues[] compoundRows = [.. CompoundRows, new(Worst, Worst, Worst, [Worst, Worst, Worst]), new(Worst, Worst, "<&>\"<&>", [Worst])];

        // Act / Assert
        foreach (OrganizationValues row in organizationRows)
        {
            AssertExact((output) => organizations.Write(in row, output));
        }

        foreach (LocationValues row in locationRows)
        {
            AssertExact((output) => locations.Write(in row, output));
        }

        foreach (MedicationValues row in catalogRows)
        {
            AssertExact((output) => medications.WriteCatalogEntry(in row, output));
        }

        foreach (CompoundMedicationValues row in compoundRows)
        {
            AssertExact((output) => medications.WriteCompound(in row, output));
        }
    }

    [Fact]
    public void GivenGoldenRows_WhenValidatedAgainstR4_ThenNoErrors()
    {
        // Arrange
        IEnumerable<string> lines =
        [
            .. Lines(Emit(OrganizationRows, (in OrganizationValues r, IBufferWriter<byte> o) => new OrganizationEmitter(Shape).Write(in r, o))),
            .. Lines(Emit(LocationRows, (in LocationValues r, IBufferWriter<byte> o) => new LocationEmitter(Shape).Write(in r, o))),
            .. Lines(Emit(CatalogRows, (in MedicationValues r, IBufferWriter<byte> o) => new MedicationEmitter(Shape).WriteCatalogEntry(in r, o))),
            .. Lines(Emit(CompoundRows, (in CompoundMedicationValues r, IBufferWriter<byte> o) => new MedicationEmitter(Shape).WriteCompound(in r, o))),
        ];

        // Act
        List<string> errors = [.. lines.SelectMany(line => R4Validator.Errors(Encoding.UTF8.GetBytes(line)))];

        // Assert
        errors.ShouldBeEmpty();
    }

    private delegate void RowWriter<T>(in T row, IBufferWriter<byte> output);

    private static void AssertRejected(string field, Action<IBufferWriter<byte>> write)
    {
        var output = new ArrayBufferWriter<byte>();
        ArgumentException exception = Should.Throw<ArgumentException>(() => write(output));
        exception.ParamName.ShouldNotBeNull().ShouldContain(field);
        output.WrittenCount.ShouldBe(0);
    }

    private static void AssertExact(Action<IBufferWriter<byte>> write)
    {
        var exact = new ExactSizeBufferWriter();
        var growing = new ArrayBufferWriter<byte>();
        write(exact);
        write(growing);
        exact.WrittenBytes.ShouldBe(growing.WrittenSpan.ToArray());
    }

    private static byte[] Emit<T>(T[] rows, RowWriter<T> write)
    {
        var output = new ArrayBufferWriter<byte>();
        foreach (T row in rows)
        {
            write(in row, output);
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
