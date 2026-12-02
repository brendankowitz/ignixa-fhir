// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Emit;

public class PatientEncounterEmitterTests
{
    private const ulong Seed = 42;
    private const long FirstSupportedInstant = -62167201200;
    private const long LastSupportedInstant = 253402318799;
    private const string PatientId = "0193a000-0000-8000-8000-0000000000aa";
    private const string RaceUrl = "http://hl7.org/fhir/us/core/StructureDefinition/us-core-race";
    private const string EthnicityUrl = "http://hl7.org/fhir/us/core/StructureDefinition/us-core-ethnicity";
    private const string BirthSexUrl = "http://hl7.org/fhir/us/core/StructureDefinition/us-core-birthsex";
    private const string OmbSystem = "urn:oid:2.16.840.1.113883.6.238";
    private const string WardId = "0193a000-0000-8000-8000-000000000401";
    private const string IcuUnitId = "0193a000-0000-8000-8000-000000000402";
    private const string EdUnitId = "0193a000-0000-8000-8000-000000000403";

    private static readonly string OrganizationId = DeterministicIds.DeriveReference(Seed, ResourceKind.Organization, 0, "org");

    private static readonly PatientShape PatientShape = new(
        "http://example.org/fhir/StructureDefinition/patient",
        "http://example.org/fhir/identifier/patient");

    private static readonly EncounterShape EncounterShape = new(
        "http://example.org/fhir/identifier/encounter",
        "http://example.org/fhir/CodeSystem/encounter-type",
        "http://example.org/fhir/CodeSystem/service-type",
        "http://example.org/fhir/CodeSystem/encounter-priority",
        "http://example.org/fhir/CodeSystem/admit-source",
        "http://example.org/fhir/CodeSystem/discharge-disposition");

    private static readonly PatientValues[] PatientRows =
    [
        // Living, every optional present; born at 1980-03-15T00:00:00Z, which is the 14th in US-Eastern.
        new(
            PatientId,
            "pat-1",
            "Patient_100000001",
            "female",
            321_926_400,
            null,
            OrganizationId,
            "2106-3",
            "White",
            "2186-5",
            "Not Hispanic or Latino",
            "F",
            new CodedValue("M", "Married"),
            new CodedValue("en", "English")),

        // Deceased in summer time, ethnicity and birth sex only, no marital status or language.
        new(
            "0193a000-0000-8000-8000-0000000000ab",
            "pat-2",
            "Patient_100000002",
            "male",
            -315_619_200,
            1_720_000_000,
            OrganizationId,
            null,
            null,
            "2135-2",
            "Hispanic or Latino",
            "M",
            null,
            null),
    ];

    private static readonly EncounterValues[] EncounterRows =
    [
        // Inpatient stay with every optional present.
        new(
            "0193a000-0000-8000-8000-000000000301",
            "stay-1",
            OrganizationId,
            "IMP",
            "http://example.org/fhir/StructureDefinition/hospital-encounter",
            PatientId,
            1_700_000_000,
            1_700_432_000,
            new CodedValue("inpatient", "Inpatient stay"),
            new CodedValue("MED", "Medical Service"),
            new CodedValue("urgent", "Urgent"),
            new CodedValue("emd", "From accident/emergency department"),
            new CodedValue("home", "Home"),
            [new(WardId, 1_700_000_000, 1_700_100_000), new(IcuUnitId, 1_700_100_000, 1_700_300_000), new(WardId, 1_700_300_000, 1_700_432_000)],
            OrganizationId,
            null),

        // Emergency visit in summer time with a type, an admit source and a discharge disposition only.
        new(
            "0193a000-0000-8000-8000-000000000302",
            "ed-1",
            OrganizationId,
            "EMER",
            "http://example.org/fhir/StructureDefinition/ed-encounter",
            PatientId,
            1_720_000_000,
            1_720_014_400,
            new CodedValue("ed-visit", "Emergency visit"),
            null,
            null,
            new CodedValue("other", "Other"),
            new CodedValue("oth", "Other"),
            [new(EdUnitId, 1_720_000_000, 1_720_014_400)],
            OrganizationId,
            "0193a000-0000-8000-8000-000000000301"),

        // ICU stay across the end of daylight saving time with no optionals.
        new(
            "0193a000-0000-8000-8000-000000000303",
            "icu-1",
            null,
            "ACUTE",
            "http://example.org/fhir/StructureDefinition/icu-encounter",
            PatientId,
            1_699_142_400,
            1_699_200_000,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null),
    ];

    [Fact]
    public void GivenPatientRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(GoldenPath("golden-patient.ndjson"), EmitPatients(PatientRows));

    [Fact]
    public void GivenEncounterRows_WhenEmitted_ThenMatchGolden() =>
        GoldenFile.AssertMatches(GoldenPath("golden-encounter.ndjson"), EmitEncounters(EncounterRows));

    [Fact]
    public void GivenPatientOutput_WhenParsed_ThenValidJsonWithPinnedKeyOrderAndNoAbsentKeys()
    {
        // Act
        List<string[]> keys = Lines(EmitPatients(PatientRows)).Select(line => KeysOf(ParseRoot(line))).ToList();

        // Assert
        keys.Count.ShouldBe(PatientRows.Length);
        keys[0].ShouldBe(
        [
            "resourceType", "id", "meta", "extension", "identifier", "name", "gender", "birthDate", "maritalStatus",
            "communication", "managingOrganization",
        ]);
        keys[1].ShouldBe(
        [
            "resourceType", "id", "meta", "extension", "identifier", "name", "gender", "birthDate", "deceasedDateTime",
            "managingOrganization",
        ]);
    }

    [Fact]
    public void GivenPatientWithoutRaceEthnicityOrBirthSex_WhenEmitted_ThenNoExtensionKey()
    {
        // Arrange
        PatientValues row = PatientRows[1] with { EthnicityCode = null, EthnicityDisplay = null, BirthSex = null };

        // Act
        JsonElement root = ParseRoot(Lines(EmitPatients([row])).Single());

        // Assert
        KeysOf(root).ShouldBe(
        [
            "resourceType", "id", "meta", "identifier", "name", "gender", "birthDate", "deceasedDateTime", "managingOrganization",
        ]);
    }

    [Fact]
    public void GivenPatientWithBirthSexOnly_WhenParsed_ThenOneSimpleBirthSexExtension()
    {
        // Arrange
        PatientValues row = PatientRows[1] with { EthnicityCode = null, EthnicityDisplay = null };

        // Act
        JsonElement root = ParseRoot(Lines(EmitPatients([row])).Single());

        // Assert
        JsonElement extension = root.GetProperty("extension").EnumerateArray().Single();
        KeysOf(extension).ShouldBe(["url", "valueCode"]);
        extension.GetProperty("url").GetString().ShouldBe(BirthSexUrl);
        extension.GetProperty("valueCode").GetString().ShouldBe("M");
    }

    [Fact]
    public void GivenPatientRow_WhenParsed_ThenOfficialNameCarriesTheFamilyName()
    {
        // Act
        JsonElement root = ParseRoot(Lines(EmitPatients([PatientRows[0]])).Single());

        // Assert
        JsonElement name = root.GetProperty("name").EnumerateArray().Single();
        KeysOf(name).ShouldBe(["use", "family"]);
        name.GetProperty("use").GetString().ShouldBe("official");
        name.GetProperty("family").GetString().ShouldBe("Patient_100000001");
    }

    [Fact]
    public void GivenFullyCodedPatientAndEncounterRows_WhenEmittedAgain_ThenSizingAndWritingAllocateNothing()
    {
        // Arrange: the first rows carry every optional coding; one write of each warms the emitters and sizes the buffer.
        var patients = new PatientEmitter(PatientShape);
        var encounters = new EncounterEmitter(EncounterShape);
        var output = new ArrayBufferWriter<byte>(64 * 1024);
        patients.Write(in PatientRows[0], output);
        encounters.Write(in EncounterRows[0], output);
        output.ResetWrittenCount();

        // Act
        long before = GC.GetAllocatedBytesForCurrentThread();
        patients.Write(in PatientRows[0], output);
        encounters.Write(in EncounterRows[0], output);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Assert
        allocated.ShouldBe(0);
    }

    [Fact]
    public void GivenPatientRow_WhenEmitted_ThenCompactObjectWithoutTrailingNewline()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new PatientEmitter(PatientShape).Write(in PatientRows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"Patient\",\"id\":\"0193a000-0000-8000-8000-0000000000aa\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/patient\"]}," +
            "\"extension\":[" +
            "{\"url\":\"http://hl7.org/fhir/us/core/StructureDefinition/us-core-race\",\"extension\":[" +
            "{\"url\":\"ombCategory\",\"valueCoding\":{\"system\":\"urn:oid:2.16.840.1.113883.6.238\",\"code\":\"2106-3\",\"display\":\"White\"}}," +
            "{\"url\":\"text\",\"valueString\":\"White\"}]}," +
            "{\"url\":\"http://hl7.org/fhir/us/core/StructureDefinition/us-core-ethnicity\",\"extension\":[" +
            "{\"url\":\"ombCategory\",\"valueCoding\":{\"system\":\"urn:oid:2.16.840.1.113883.6.238\",\"code\":\"2186-5\",\"display\":\"Not Hispanic or Latino\"}}," +
            "{\"url\":\"text\",\"valueString\":\"Not Hispanic or Latino\"}]}," +
            "{\"url\":\"http://hl7.org/fhir/us/core/StructureDefinition/us-core-birthsex\",\"valueCode\":\"F\"}]," +
            "\"identifier\":[{\"system\":\"http://example.org/fhir/identifier/patient\",\"value\":\"pat-1\"}]," +
            "\"name\":[{\"use\":\"official\",\"family\":\"Patient_100000001\"}]," +
            "\"gender\":\"female\",\"birthDate\":\"1980-03-14\"," +
            "\"maritalStatus\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/v3-MaritalStatus\",\"code\":\"M\",\"display\":\"Married\"}]}," +
            "\"communication\":[{\"language\":{\"coding\":[{\"system\":\"urn:ietf:bcp:47\",\"code\":\"en\",\"display\":\"English\"}]}}]," +
            "\"managingOrganization\":{\"reference\":\"Organization/" + OrganizationId + "\"}}");
    }

    [Fact]
    public void GivenPatientRows_WhenParsed_ThenBirthDateIsEasternLocalDayAndDeathHasSecondPrecisionWithOffset()
    {
        // Act
        List<JsonElement> roots = Lines(EmitPatients(PatientRows)).Select(ParseRoot).ToList();

        // Assert
        roots[0].GetProperty("birthDate").GetString().ShouldBe("1980-03-14");
        roots[1].GetProperty("birthDate").GetString().ShouldBe("1959-12-31");
        roots[1].GetProperty("deceasedDateTime").GetString().ShouldBe("2024-07-03T05:46:40-04:00");
    }

    [Fact]
    public void GivenPatientWithEthnicityOnly_WhenParsed_ThenOnlyEthnicityExtensionWithOmbCodingAndText()
    {
        // Act
        JsonElement root = ParseRoot(Lines(EmitPatients([PatientRows[1] with { BirthSex = null }])).Single());

        // Assert
        JsonElement extension = root.GetProperty("extension").EnumerateArray().Single();
        extension.GetProperty("url").GetString().ShouldBe(EthnicityUrl);
        JsonElement[] parts = extension.GetProperty("extension").EnumerateArray().ToArray();
        parts.Length.ShouldBe(2);
        parts[0].GetProperty("url").GetString().ShouldBe("ombCategory");
        JsonElement coding = parts[0].GetProperty("valueCoding");
        coding.GetProperty("system").GetString().ShouldBe(OmbSystem);
        coding.GetProperty("code").GetString().ShouldBe("2135-2");
        coding.GetProperty("display").GetString().ShouldBe("Hispanic or Latino");
        parts[1].GetProperty("url").GetString().ShouldBe("text");
        parts[1].GetProperty("valueString").GetString().ShouldBe("Hispanic or Latino");
    }

    [Fact]
    public void GivenSliceOne_WhenPatientEmitted_ThenManagingOrganizationUsesReferenceIdThatDanglesUntilOrganizationIsEmitted()
    {
        // Arrange
        string organizationId = DeterministicIds.DeriveReference(Seed, ResourceKind.Organization, 0, "org");
        PatientValues row = PatientRows[1] with { ManagingOrganizationId = organizationId };

        // Act
        JsonElement root = ParseRoot(Lines(EmitPatients([row])).Single());

        // Assert
        root.GetProperty("managingOrganization").GetProperty("reference").GetString().ShouldBe("Organization/" + organizationId);
    }

    [Fact]
    public void GivenEscapingStrings_WhenPatientParsed_ThenStringsRoundTrip()
    {
        // Arrange
        PatientValues row = PatientRows[0] with
        {
            IdentifierValue = "pat \"1\" \\ µ",
            FamilyName = "Patient \"1\"\t\\ µ",
            RaceDisplay = "White\t\"other\"\n\u0001",
            EthnicityDisplay = "Not \\ Hispanic µ",
            MaritalStatus = new CodedValue("M\"", "Married \\ µ"),
            Language = new CodedValue("en\\US", "English\t\"US\""),
        };

        // Act
        JsonElement root = ParseRoot(Lines(EmitPatients([row])).Single());

        // Assert
        root.GetProperty("identifier")[0].GetProperty("value").GetString().ShouldBe(row.IdentifierValue);
        root.GetProperty("name")[0].GetProperty("family").GetString().ShouldBe(row.FamilyName);
        JsonElement[] extensions = root.GetProperty("extension").EnumerateArray().ToArray();
        extensions[0].GetProperty("url").GetString().ShouldBe(RaceUrl);
        extensions[1].GetProperty("url").GetString().ShouldBe(EthnicityUrl);
        extensions[0].GetProperty("extension")[0].GetProperty("valueCoding").GetProperty("display").GetString().ShouldBe(row.RaceDisplay);
        extensions[0].GetProperty("extension")[1].GetProperty("valueString").GetString().ShouldBe(row.RaceDisplay);
        extensions[1].GetProperty("extension")[1].GetProperty("valueString").GetString().ShouldBe(row.EthnicityDisplay);
        JsonElement maritalStatus = root.GetProperty("maritalStatus").GetProperty("coding")[0];
        maritalStatus.GetProperty("code").GetString().ShouldBe(row.MaritalStatus!.Value.Code);
        maritalStatus.GetProperty("display").GetString().ShouldBe(row.MaritalStatus!.Value.Display);
        JsonElement language = root.GetProperty("communication")[0].GetProperty("language").GetProperty("coding")[0];
        language.GetProperty("code").GetString().ShouldBe(row.Language!.Value.Code);
        language.GetProperty("display").GetString().ShouldBe(row.Language!.Value.Display);
    }

    [Theory]
    [InlineData("M")]
    [InlineData("Female")]
    [InlineData("")]
    public void GivenInvalidGender_WhenPatientEmitted_ThenThrowsAndWritesNothing(string gender)
    {
        // Arrange
        PatientValues row = PatientRows[0] with { Gender = gender };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new PatientEmitter(PatientShape).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain("Gender");
        output.WrittenCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("f")]
    [InlineData("female")]
    [InlineData("UNKNOWN")]
    [InlineData("")]
    public void GivenInvalidBirthSex_WhenPatientEmitted_ThenThrowsAndWritesNothing(string birthSex)
    {
        // Arrange
        PatientValues row = PatientRows[0] with { BirthSex = birthSex };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new PatientEmitter(PatientShape).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain("BirthSex");
        output.WrittenCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("RaceCode")]
    [InlineData("RaceDisplay")]
    [InlineData("EthnicityCode")]
    [InlineData("EthnicityDisplay")]
    public void GivenHalfOfOmbCategory_WhenPatientEmitted_ThenThrowsAndWritesNothing(string missing)
    {
        // Arrange
        PatientValues row = PatientRows[0];
        row = missing switch
        {
            "RaceCode" => row with { RaceCode = null },
            "RaceDisplay" => row with { RaceDisplay = null },
            "EthnicityCode" => row with { EthnicityCode = null },
            "EthnicityDisplay" => row with { EthnicityDisplay = null },
            _ => throw new ArgumentOutOfRangeException(nameof(missing)),
        };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new PatientEmitter(PatientShape).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain(missing.StartsWith("Race", StringComparison.Ordinal) ? "Race" : "Ethnicity");
        output.WrittenCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("FamilyName")]
    [InlineData("ManagingOrganizationId")]
    [InlineData("RaceCode")]
    [InlineData("RaceDisplay")]
    [InlineData("EthnicityCode")]
    [InlineData("EthnicityDisplay")]
    [InlineData("MaritalStatus.Code")]
    [InlineData("MaritalStatus.Display")]
    [InlineData("Language.Code")]
    [InlineData("Language.Display")]
    public void GivenEmptyPatientString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        PatientValues row = PatientRows[0];
        row = field switch
        {
            "Id" => row with { Id = string.Empty },
            "IdentifierValue" => row with { IdentifierValue = string.Empty },
            "FamilyName" => row with { FamilyName = string.Empty },
            "ManagingOrganizationId" => row with { ManagingOrganizationId = string.Empty },
            "RaceCode" => row with { RaceCode = string.Empty },
            "RaceDisplay" => row with { RaceDisplay = string.Empty },
            "EthnicityCode" => row with { EthnicityCode = string.Empty },
            "EthnicityDisplay" => row with { EthnicityDisplay = string.Empty },
            "MaritalStatus.Code" => row with { MaritalStatus = new CodedValue(string.Empty, "x") },
            "MaritalStatus.Display" => row with { MaritalStatus = new CodedValue("x", string.Empty) },
            "Language.Code" => row with { Language = new CodedValue(string.Empty, "x") },
            "Language.Display" => row with { Language = new CodedValue("x", string.Empty) },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new PatientEmitter(PatientShape).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain(field);
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenEncounterOutput_WhenParsed_ThenValidJsonWithPinnedKeyOrderAndNoAbsentKeys()
    {
        // Act
        List<JsonElement> roots = Lines(EmitEncounters(EncounterRows)).Select(ParseRoot).ToList();

        // Assert
        roots.Count.ShouldBe(EncounterRows.Length);
        KeysOf(roots[0]).ShouldBe(
        [
            "resourceType", "id", "meta", "identifier", "status", "class", "type", "serviceType", "priority", "subject", "period",
            "hospitalization", "location", "serviceProvider",
        ]);
        KeysOf(roots[0].GetProperty("identifier")[0]).ShouldBe(["use", "system", "value", "assigner"]);
        KeysOf(roots[0].GetProperty("class")).ShouldBe(["system", "code", "display"]);
        KeysOf(roots[0].GetProperty("hospitalization")).ShouldBe(["admitSource", "dischargeDisposition"]);
        KeysOf(roots[0].GetProperty("location")[0]).ShouldBe(["location", "period"]);
        KeysOf(roots[1]).ShouldBe(
        [
            "resourceType", "id", "meta", "identifier", "status", "class", "type", "subject", "period", "hospitalization",
            "location", "serviceProvider", "partOf",
        ]);
        KeysOf(roots[1].GetProperty("hospitalization")).ShouldBe(["admitSource", "dischargeDisposition"]);
        KeysOf(roots[2]).ShouldBe(["resourceType", "id", "meta", "identifier", "status", "class", "subject", "period"]);
        KeysOf(roots[2].GetProperty("identifier")[0]).ShouldBe(["use", "system", "value"]);
    }

    [Fact]
    public void GivenCodedRow_WhenEncounterParsed_ThenIdentifierIsUsualAndAssignedAndEachCodingCarriesItsSystemCodeAndDisplay()
    {
        // Act
        JsonElement root = ParseRoot(Lines(EmitEncounters([EncounterRows[0]])).Single());

        // Assert
        JsonElement identifier = root.GetProperty("identifier")[0];
        identifier.GetProperty("use").GetString().ShouldBe("usual");
        identifier.GetProperty("assigner").GetProperty("reference").GetString().ShouldBe($"Organization/{OrganizationId}");
        AssertCoding(root.GetProperty("type")[0], EncounterShape.TypeSystem, EncounterRows[0].Type!.Value);
        AssertCoding(root.GetProperty("serviceType"), EncounterShape.ServiceTypeSystem, EncounterRows[0].ServiceType!.Value);
        AssertCoding(root.GetProperty("priority"), EncounterShape.PrioritySystem, EncounterRows[0].Priority!.Value);
    }

    [Theory]
    [InlineData("IMP", "inpatient encounter")]
    [InlineData("EMER", "emergency")]
    [InlineData("ACUTE", "inpatient acute")]
    public void GivenClassCode_WhenEncounterParsed_ThenClassCarriesTheActCodeDisplay(string classCode, string display)
    {
        // Arrange
        EncounterValues row = EncounterRows[2] with { ClassCode = classCode };

        // Act
        JsonElement encounterClass = ParseRoot(Lines(EmitEncounters([row])).Single()).GetProperty("class");

        // Assert
        encounterClass.GetProperty("code").GetString().ShouldBe(classCode);
        encounterClass.GetProperty("display").GetString().ShouldBe(display);
    }

    [Fact]
    public void GivenAdmitSourceOnly_WhenEncounterParsed_ThenHospitalizationHasOnlyAdmitSource()
    {
        // Arrange
        EncounterValues row = EncounterRows[2] with { AdmitSource = new CodedValue("hosp-trans", "Transferred from other hospital") };

        // Act
        JsonElement root = ParseRoot(Lines(EmitEncounters([row])).Single());

        // Assert
        JsonElement hospitalization = root.GetProperty("hospitalization");
        KeysOf(hospitalization).ShouldBe(["admitSource"]);
        JsonElement coding = hospitalization.GetProperty("admitSource").GetProperty("coding")[0];
        coding.GetProperty("system").GetString().ShouldBe(EncounterShape.AdmitSourceSystem);
        coding.GetProperty("code").GetString().ShouldBe("hosp-trans");
        coding.GetProperty("display").GetString().ShouldBe("Transferred from other hospital");
    }

    [Fact]
    public void GivenLocations_WhenEncounterParsed_ThenWrittenInOrderWithTheirPeriods()
    {
        // Act
        JsonElement root = ParseRoot(Lines(EmitEncounters([EncounterRows[0]])).Single());

        // Assert
        List<(string Location, long Start, long End)> locations =
        [
            .. root.GetProperty("location").EnumerateArray().Select(l => (
                l.GetProperty("location").GetProperty("reference").GetString()!,
                DateTimeOffset.Parse(l.GetProperty("period").GetProperty("start").GetString()!, CultureInfo.InvariantCulture).ToUnixTimeSeconds(),
                DateTimeOffset.Parse(l.GetProperty("period").GetProperty("end").GetString()!, CultureInfo.InvariantCulture).ToUnixTimeSeconds())),
        ];
        locations.ShouldBe(EncounterRows[0].Locations!.Select(l => ($"Location/{l.LocationId}", l.PeriodStart, l.PeriodEnd)));
        root.GetProperty("serviceProvider").GetProperty("reference").GetString().ShouldBe($"Organization/{OrganizationId}");
    }

    [Fact]
    public void GivenEmptyLocationList_WhenEncounterEmitted_ThenThrowsAndWritesNothing()
    {
        // Arrange
        EncounterValues row = EncounterRows[0] with { Locations = [] };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new EncounterEmitter(EncounterShape).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain("Locations");
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenLocationEndingBeforeItStarts_WhenEncounterEmitted_ThenThrowsAndWritesNothing()
    {
        // Arrange
        EncounterValues row = EncounterRows[0] with { Locations = [new(WardId, 1_700_000_001, 1_700_000_000)] };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new EncounterEmitter(EncounterShape).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain("Locations");
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenEncounterRow_WhenEmitted_ThenCompactObjectWithoutTrailingNewline()
    {
        // Arrange
        var output = new ArrayBufferWriter<byte>();

        // Act
        new EncounterEmitter(EncounterShape).Write(in EncounterRows[0], output);

        // Assert
        Encoding.UTF8.GetString(output.WrittenSpan).ShouldBe(
            "{\"resourceType\":\"Encounter\",\"id\":\"0193a000-0000-8000-8000-000000000301\"," +
            "\"meta\":{\"profile\":[\"http://example.org/fhir/StructureDefinition/hospital-encounter\"]}," +
            "\"identifier\":[{\"use\":\"usual\",\"system\":\"http://example.org/fhir/identifier/encounter\",\"value\":\"stay-1\"," +
            "\"assigner\":{\"reference\":\"Organization/" + OrganizationId + "\"}}]," +
            "\"status\":\"finished\"," +
            "\"class\":{\"system\":\"http://terminology.hl7.org/CodeSystem/v3-ActCode\",\"code\":\"IMP\",\"display\":\"inpatient encounter\"}," +
            "\"type\":[{\"coding\":[{\"system\":\"http://example.org/fhir/CodeSystem/encounter-type\",\"code\":\"inpatient\",\"display\":\"Inpatient stay\"}]}]," +
            "\"serviceType\":{\"coding\":[{\"system\":\"http://example.org/fhir/CodeSystem/service-type\",\"code\":\"MED\",\"display\":\"Medical Service\"}]}," +
            "\"priority\":{\"coding\":[{\"system\":\"http://example.org/fhir/CodeSystem/encounter-priority\",\"code\":\"urgent\",\"display\":\"Urgent\"}]}," +
            "\"subject\":{\"reference\":\"Patient/0193a000-0000-8000-8000-0000000000aa\"}," +
            "\"period\":{\"start\":\"2023-11-14T17:13:20-05:00\",\"end\":\"2023-11-19T17:13:20-05:00\"}," +
            "\"hospitalization\":{" +
            "\"admitSource\":{\"coding\":[{\"system\":\"http://example.org/fhir/CodeSystem/admit-source\",\"code\":\"emd\",\"display\":\"From accident/emergency department\"}]}," +
            "\"dischargeDisposition\":{\"coding\":[{\"system\":\"http://example.org/fhir/CodeSystem/discharge-disposition\",\"code\":\"home\",\"display\":\"Home\"}]}}," +
            "\"location\":[" +
            "{\"location\":{\"reference\":\"Location/0193a000-0000-8000-8000-000000000401\"},\"period\":{\"start\":\"2023-11-14T17:13:20-05:00\",\"end\":\"2023-11-15T21:00:00-05:00\"}}," +
            "{\"location\":{\"reference\":\"Location/0193a000-0000-8000-8000-000000000402\"},\"period\":{\"start\":\"2023-11-15T21:00:00-05:00\",\"end\":\"2023-11-18T04:33:20-05:00\"}}," +
            "{\"location\":{\"reference\":\"Location/0193a000-0000-8000-8000-000000000401\"},\"period\":{\"start\":\"2023-11-18T04:33:20-05:00\",\"end\":\"2023-11-19T17:13:20-05:00\"}}]," +
            "\"serviceProvider\":{\"reference\":\"Organization/" + OrganizationId + "\"}}");
    }

    [Fact]
    public void GivenEncounterRows_WhenParsed_ThenClassProfileSubjectAndPeriodAreCorrect()
    {
        // Act
        List<JsonElement> roots = Lines(EmitEncounters(EncounterRows)).Select(ParseRoot).ToList();

        // Assert
        for (int i = 0; i < EncounterRows.Length; i++)
        {
            EncounterValues row = EncounterRows[i];
            JsonElement root = roots[i];
            root.GetProperty("meta").GetProperty("profile")[0].GetString().ShouldBe(row.Profile);
            root.GetProperty("status").GetString().ShouldBe("finished");
            root.GetProperty("class").GetProperty("system").GetString().ShouldBe("http://terminology.hl7.org/CodeSystem/v3-ActCode");
            root.GetProperty("class").GetProperty("code").GetString().ShouldBe(row.ClassCode);
            root.GetProperty("subject").GetProperty("reference").GetString().ShouldBe("Patient/" + row.PatientId);
        }

        roots[1].GetProperty("period").GetProperty("start").GetString().ShouldBe("2024-07-03T05:46:40-04:00");
        roots[1].GetProperty("period").GetProperty("end").GetString().ShouldBe("2024-07-03T09:46:40-04:00");
        roots[2].GetProperty("period").GetProperty("start").GetString().ShouldBe("2023-11-04T20:00:00-04:00");
        roots[2].GetProperty("period").GetProperty("end").GetString().ShouldBe("2023-11-05T11:00:00-05:00");
    }

    [Fact]
    public void GivenEscapingStrings_WhenEncounterParsed_ThenStringsRoundTrip()
    {
        // Arrange
        EncounterValues row = EncounterRows[0] with
        {
            IdentifierValue = "stay \"1\" \\ µ",
            IdentifierAssignerId = "org \"a\"\t",
            Profile = "http://example.org/\"profile\"",
            Type = new CodedValue("type\t1", "Type \"1\""),
            ServiceType = new CodedValue("svc \\ 1", "Service\n\u0001"),
            Priority = new CodedValue("pri\n\u0001", "Priority µ"),
            AdmitSource = new CodedValue("admit \\ µ", "Admit \"x\"\t"),
            DischargeDisposition = new CodedValue("home \"care\"", "d\n\u0001"),
            Locations = [new("loc \"1\" \\ µ", 1_700_000_000, 1_700_432_000)],
            ServiceProviderId = "org\t\"1\"",
            PartOfId = "enc \\ \u007f",
        };

        // Act
        JsonElement root = ParseRoot(Lines(EmitEncounters([row])).Single());

        // Assert
        root.GetProperty("identifier")[0].GetProperty("value").GetString().ShouldBe(row.IdentifierValue);
        root.GetProperty("identifier")[0].GetProperty("assigner").GetProperty("reference").GetString().ShouldBe("Organization/" + row.IdentifierAssignerId);
        root.GetProperty("meta").GetProperty("profile")[0].GetString().ShouldBe(row.Profile);
        AssertCoding(root.GetProperty("type")[0], EncounterShape.TypeSystem, row.Type!.Value);
        AssertCoding(root.GetProperty("serviceType"), EncounterShape.ServiceTypeSystem, row.ServiceType!.Value);
        AssertCoding(root.GetProperty("priority"), EncounterShape.PrioritySystem, row.Priority!.Value);
        JsonElement hospitalization = root.GetProperty("hospitalization");
        hospitalization.GetProperty("admitSource").GetProperty("coding")[0].GetProperty("code").GetString().ShouldBe(row.AdmitSource!.Value.Code);
        hospitalization.GetProperty("admitSource").GetProperty("coding")[0].GetProperty("display").GetString().ShouldBe(row.AdmitSource!.Value.Display);
        hospitalization.GetProperty("dischargeDisposition").GetProperty("coding")[0].GetProperty("code").GetString().ShouldBe(row.DischargeDisposition!.Value.Code);
        hospitalization.GetProperty("dischargeDisposition").GetProperty("coding")[0].GetProperty("display").GetString().ShouldBe(row.DischargeDisposition!.Value.Display);
        root.GetProperty("location")[0].GetProperty("location").GetProperty("reference").GetString().ShouldBe("Location/" + row.Locations![0].LocationId);
        root.GetProperty("serviceProvider").GetProperty("reference").GetString().ShouldBe("Organization/" + row.ServiceProviderId);
        root.GetProperty("partOf").GetProperty("reference").GetString().ShouldBe("Encounter/" + row.PartOfId);
    }

    [Theory]
    [InlineData("imp")]
    [InlineData("AMB")]
    [InlineData("EMER ")]
    [InlineData("")]
    public void GivenInvalidClassCode_WhenEncounterEmitted_ThenThrowsAndWritesNothing(string classCode)
    {
        // Arrange
        EncounterValues row = EncounterRows[0] with { ClassCode = classCode };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new EncounterEmitter(EncounterShape).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain("ClassCode");
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenPeriodEndBeforeStart_WhenEncounterEmitted_ThenThrowsAndWritesNothing()
    {
        // Arrange
        EncounterValues row = EncounterRows[0] with { PeriodEnd = EncounterRows[0].PeriodStart - 1 };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new EncounterEmitter(EncounterShape).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain("PeriodEnd");
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenPeriodEndEqualToStart_WhenEncounterEmitted_ThenStartAndEndMatch()
    {
        // Arrange
        EncounterValues row = EncounterRows[2] with { PeriodEnd = EncounterRows[2].PeriodStart };

        // Act
        JsonElement period = ParseRoot(Lines(EmitEncounters([row])).Single()).GetProperty("period");

        // Assert
        period.GetProperty("end").GetString().ShouldBe(period.GetProperty("start").GetString());
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("IdentifierValue")]
    [InlineData("IdentifierAssignerId")]
    [InlineData("Profile")]
    [InlineData("PatientId")]
    [InlineData("Type.Code")]
    [InlineData("Type.Display")]
    [InlineData("ServiceType.Code")]
    [InlineData("ServiceType.Display")]
    [InlineData("Priority.Code")]
    [InlineData("Priority.Display")]
    [InlineData("AdmitSource.Code")]
    [InlineData("AdmitSource.Display")]
    [InlineData("DischargeDisposition.Code")]
    [InlineData("DischargeDisposition.Display")]
    [InlineData("Locations.LocationId")]
    [InlineData("ServiceProviderId")]
    [InlineData("PartOfId")]
    public void GivenEmptyEncounterString_WhenEmitted_ThenThrowsAndWritesNothing(string field)
    {
        // Arrange
        EncounterValues row = EncounterRows[0];
        row = field switch
        {
            "Id" => row with { Id = string.Empty },
            "IdentifierValue" => row with { IdentifierValue = string.Empty },
            "IdentifierAssignerId" => row with { IdentifierAssignerId = string.Empty },
            "Profile" => row with { Profile = string.Empty },
            "PatientId" => row with { PatientId = string.Empty },
            "Type.Code" => row with { Type = new CodedValue(string.Empty, "x") },
            "Type.Display" => row with { Type = new CodedValue("x", string.Empty) },
            "ServiceType.Code" => row with { ServiceType = new CodedValue(string.Empty, "x") },
            "ServiceType.Display" => row with { ServiceType = new CodedValue("x", string.Empty) },
            "Priority.Code" => row with { Priority = new CodedValue(string.Empty, "x") },
            "Priority.Display" => row with { Priority = new CodedValue("x", string.Empty) },
            "AdmitSource.Code" => row with { AdmitSource = new CodedValue(string.Empty, "x") },
            "AdmitSource.Display" => row with { AdmitSource = new CodedValue("x", string.Empty) },
            "DischargeDisposition.Code" => row with { DischargeDisposition = new CodedValue(string.Empty, "x") },
            "DischargeDisposition.Display" => row with { DischargeDisposition = new CodedValue("x", string.Empty) },
            "Locations.LocationId" => row with { Locations = [new(WardId, 1_700_000_000, 1_700_100_000), new(string.Empty, 1_700_100_000, 1_700_432_000)] },
            "ServiceProviderId" => row with { ServiceProviderId = string.Empty },
            "PartOfId" => row with { PartOfId = string.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        var output = new ArrayBufferWriter<byte>();

        // Act
        ArgumentException exception = Should.Throw<ArgumentException>(() => new EncounterEmitter(EncounterShape).Write(in row, output));

        // Assert
        exception.ParamName.ShouldNotBeNull().ShouldContain(field);
        output.WrittenCount.ShouldBe(0);
    }

    [Fact]
    public void GivenEmptyShapeCanonical_WhenConstructed_ThenThrows()
    {
        // Act / Assert
        Should.Throw<ArgumentException>(() => new PatientEmitter(PatientShape with { Profile = string.Empty }));
        Should.Throw<ArgumentException>(() => new PatientEmitter(PatientShape with { IdentifierSystem = string.Empty }));
        Should.Throw<ArgumentException>(() => new EncounterEmitter(EncounterShape with { IdentifierSystem = string.Empty }));
        Should.Throw<ArgumentException>(() => new EncounterEmitter(EncounterShape with { TypeSystem = string.Empty }));
        Should.Throw<ArgumentException>(() => new EncounterEmitter(EncounterShape with { ServiceTypeSystem = string.Empty }));
        Should.Throw<ArgumentException>(() => new EncounterEmitter(EncounterShape with { PrioritySystem = string.Empty }));
        Should.Throw<ArgumentException>(() => new EncounterEmitter(EncounterShape with { AdmitSourceSystem = string.Empty }));
        Should.Throw<ArgumentException>(() => new EncounterEmitter(EncounterShape with { DischargeDispositionSystem = string.Empty }));
    }

    [Fact]
    public void GivenExactSizeBuffer_WhenPatientsEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange
        var emitter = new PatientEmitter(PatientShape);
        string worst = new('\u0001', 16);
        PatientValues[] rows =
        [
            .. PatientRows,
            PatientRows[1] with { EthnicityCode = null, EthnicityDisplay = null, BirthSex = null },
            new(worst, worst, worst, "unknown", FirstSupportedInstant, LastSupportedInstant, worst, worst, worst, worst, worst, "UNK", new CodedValue(worst, worst), new CodedValue(worst, worst)),
            new(worst, worst, worst, "other", LastSupportedInstant, FirstSupportedInstant, worst, worst, worst, null, null, null, new CodedValue(worst, worst), null),
        ];

        foreach (PatientValues row in rows)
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
    public void GivenExactSizeBuffer_WhenEncountersEmitted_ThenSameBytesAsGrowingBuffer()
    {
        // Arrange
        var emitter = new EncounterEmitter(EncounterShape);
        string worst = new('\u0001', 16);
        EncounterValues[] rows =
        [
            .. EncounterRows,
            new(
                worst,
                worst,
                worst,
                "ACUTE",
                worst,
                worst,
                FirstSupportedInstant,
                LastSupportedInstant,
                new CodedValue(worst, worst),
                new CodedValue(worst, worst),
                new CodedValue(worst, worst),
                new CodedValue(worst, worst),
                new CodedValue(worst, worst),
                [new(worst, FirstSupportedInstant, LastSupportedInstant), new(worst, LastSupportedInstant, LastSupportedInstant), new(worst, FirstSupportedInstant, FirstSupportedInstant)],
                worst,
                worst),
            new(worst, worst, null, "EMER", worst, worst, LastSupportedInstant, LastSupportedInstant, null, null, new CodedValue(worst, worst), new CodedValue(worst, worst), null, null, null, worst),
            new(worst, worst, worst, "IMP", worst, worst, LastSupportedInstant, LastSupportedInstant, null, new CodedValue(worst, worst), null, null, new CodedValue(worst, worst), [new(worst, FirstSupportedInstant, LastSupportedInstant)], worst, null),
        ];

        foreach (EncounterValues row in rows)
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

    private static byte[] EmitPatients(PatientValues[] rows)
    {
        var emitter = new PatientEmitter(PatientShape);
        var output = new ArrayBufferWriter<byte>();
        foreach (PatientValues row in rows)
        {
            emitter.Write(in row, output);
            output.Write("\n"u8);
        }

        return output.WrittenSpan.ToArray();
    }

    private static byte[] EmitEncounters(EncounterValues[] rows)
    {
        var emitter = new EncounterEmitter(EncounterShape);
        var output = new ArrayBufferWriter<byte>();
        foreach (EncounterValues row in rows)
        {
            emitter.Write(in row, output);
            output.Write("\n"u8);
        }

        return output.WrittenSpan.ToArray();
    }

    private static IEnumerable<string> Lines(byte[] ndjson) =>
        Encoding.UTF8.GetString(ndjson).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static void AssertCoding(JsonElement concept, string system, CodedValue expected)
    {
        JsonElement coding = concept.GetProperty("coding").EnumerateArray().Single();
        KeysOf(coding).ShouldBe(["system", "code", "display"]);
        coding.GetProperty("system").GetString().ShouldBe(system);
        coding.GetProperty("code").GetString().ShouldBe(expected.Code);
        coding.GetProperty("display").GetString().ShouldBe(expected.Display);
    }

    private static string[] KeysOf(JsonElement element) => element.EnumerateObject().Select(p => p.Name).ToArray();

    private static JsonElement ParseRoot(string line)
    {
        using JsonDocument document = JsonDocument.Parse(line);
        return document.RootElement.Clone();
    }

    private static string GoldenPath(string name) =>
        Path.Combine(RepoRoot.Find(), "test", "Ignixa.FhirFakes.Cohort.Tests", "Goldens", name);
}
