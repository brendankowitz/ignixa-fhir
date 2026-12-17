// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Providers;

/// <summary>
/// The US Core patient shapes: the official de-identified-style name, the race, ethnicity and birth-sex extensions, the
/// marital status and the communication language, at the authored shares <c>default-model.sources.md</c> documents.
/// </summary>
public class DemographicsProviderTests
{
    private const ulong Seed = 42;
    private const int Patients = 4000;
    private const string RaceUrl = "http://hl7.org/fhir/us/core/StructureDefinition/us-core-race";
    private const string EthnicityUrl = "http://hl7.org/fhir/us/core/StructureDefinition/us-core-ethnicity";
    private const string BirthSexUrl = "http://hl7.org/fhir/us/core/StructureDefinition/us-core-birthsex";

    // The authored defaults (default-model.sources.md, "Patient and encounter shapes"): each element's recorded share and
    // its codes' weights among the patients that carry it.
    private const double RaceShare = 0.9;
    private const double EthnicityShare = 0.9;
    private const double MaritalStatusShare = 0.95;
    private const double LanguageShare = 0.95;

    private static readonly Dictionary<string, (string Display, double Weight)> Races = new(StringComparer.Ordinal)
    {
        ["2106-3"] = ("White", 0.76),
        ["2054-5"] = ("Black or African American", 0.15),
        ["2028-9"] = ("Asian", 0.07),
        ["1002-5"] = ("American Indian or Alaska Native", 0.015),
        ["2076-8"] = ("Native Hawaiian or Other Pacific Islander", 0.005),
    };

    private static readonly Dictionary<string, (string Display, double Weight)> Ethnicities = new(StringComparer.Ordinal)
    {
        ["2135-2"] = ("Hispanic or Latino", 0.19),
        ["2186-5"] = ("Not Hispanic or Latino", 0.81),
    };

    private static readonly Dictionary<string, (string Display, double Weight)> MaritalStatuses = new(StringComparer.Ordinal)
    {
        ["M"] = ("Married", 0.48),
        ["S"] = ("Never Married", 0.29),
        ["D"] = ("Divorced", 0.11),
        ["W"] = ("Widowed", 0.10),
        ["L"] = ("Legally Separated", 0.02),
    };

    private static readonly Dictionary<string, (string Display, double Weight)> Languages = new(StringComparer.Ordinal)
    {
        ["en"] = ("English", 0.85),
        ["es"] = ("Spanish", 0.11),
        ["zh"] = ("Chinese", 0.02),
        ["vi"] = ("Vietnamese", 0.01),
        ["ar"] = ("Arabic", 0.01),
    };

    // No leaf volumes, so thousands of patients generate quickly; the patient resource depends only on the skeleton.
    private static readonly List<JsonObject> PatientResources =
        [.. EngineRuns.Parse(EngineRuns.Generate(EngineRuns.Patched("""{"volumes":null}"""), Seed, 0, Patients), ResourceKind.Patient)];

    [Fact]
    public void GivenPatients_WhenGenerated_ThenOfficialFamilyNameIsDerivedFromTheMedicalRecordNumber()
    {
        // Act / Assert
        foreach (JsonObject patient in PatientResources)
        {
            JsonObject name = patient["name"]!.AsArray().Single()!.AsObject();
            name.Select(property => property.Key).ShouldBe(["use", "family"]);
            ((string)name["use"]!).ShouldBe("official");
            ((string)name["family"]!).ShouldBe($"Patient_{(string)patient["identifier"]![0]!["value"]!}");
        }
    }

    [Fact]
    public void GivenPatients_WhenGenerated_ThenBirthSexIsTheLastExtensionAndFollowsAdministrativeGender()
    {
        // Act / Assert
        foreach (JsonObject patient in PatientResources)
        {
            JsonNode birthSex = patient["extension"]!.AsArray()[^1]!;
            ((string)birthSex["url"]!).ShouldBe(BirthSexUrl);
            ((string)birthSex["valueCode"]!).ShouldBe((string)patient["gender"]! == "female" ? "F" : "M");
        }
    }

    [Fact]
    public void GivenPatientsOfUnknownGender_WhenGenerated_ThenBirthSexIsUnknown()
    {
        // Arrange
        EffectiveModel model = EngineRuns.Patched("""{"volumes":null,"population":{"gender":{"weights":{"female":null,"male":null,"unknown":1}}}}""");

        // Act
        List<JsonObject> patients = [.. EngineRuns.Parse(EngineRuns.Generate(model, Seed, 0, 20), ResourceKind.Patient)];

        // Assert
        patients.Select(patient => (string?)patient["extension"]!.AsArray().Last()!["valueCode"]).ShouldAllBe(code => code == "UNK");
    }

    [Fact]
    public void GivenManyPatients_WhenGenerated_ThenRaceAndEthnicityAreUsCoreOmbCategoriesAtTheAuthoredShares()
    {
        // Act
        List<(string Code, string Display, string Text)> races = [.. PatientResources.Select(p => OmbCategory(p, RaceUrl)).OfType<(string, string, string)>()];
        List<(string Code, string Display, string Text)> ethnicities = [.. PatientResources.Select(p => OmbCategory(p, EthnicityUrl)).OfType<(string, string, string)>()];

        // Assert
        AssertShares([.. races.Select(race => race.Code)], RaceShare, Races.ToDictionary(entry => entry.Key, entry => entry.Value.Weight));
        AssertShares([.. ethnicities.Select(ethnicity => ethnicity.Code)], EthnicityShare, Ethnicities.ToDictionary(entry => entry.Key, entry => entry.Value.Weight));
        races.ShouldAllBe(race => race.Display == Races[race.Code].Display && race.Text == race.Display);
        ethnicities.ShouldAllBe(ethnicity => ethnicity.Display == Ethnicities[ethnicity.Code].Display && ethnicity.Text == ethnicity.Display);
    }

    [Fact]
    public void GivenManyPatients_WhenGenerated_ThenMaritalStatusAndLanguageAreStandardCodesAtTheAuthoredShares()
    {
        // Act
        List<(string Code, string Display)> maritalStatuses =
            [.. PatientResources.Select(p => p["maritalStatus"]).OfType<JsonNode>().Select(c => Coding(c, "http://terminology.hl7.org/CodeSystem/v3-MaritalStatus"))];
        List<(string Code, string Display)> languages =
            [.. PatientResources.Select(p => p["communication"]).OfType<JsonNode>().Select(c => Coding(c.AsArray().Single()!["language"]!, "urn:ietf:bcp:47"))];

        // Assert
        AssertShares([.. maritalStatuses.Select(m => m.Code)], MaritalStatusShare, MaritalStatuses.ToDictionary(entry => entry.Key, entry => entry.Value.Weight));
        AssertShares([.. languages.Select(l => l.Code)], LanguageShare, Languages.ToDictionary(entry => entry.Key, entry => entry.Value.Weight));
        maritalStatuses.ShouldAllBe(m => m.Display == MaritalStatuses[m.Code].Display);
        languages.ShouldAllBe(l => l.Display == Languages[l.Code].Display);
    }

    private static (string Code, string Display, string Text)? OmbCategory(JsonObject patient, string url)
    {
        JsonNode? extension = patient["extension"]!.AsArray().SingleOrDefault(e => (string)e!["url"]! == url);
        if (extension is null)
        {
            return null;
        }

        JsonArray parts = extension["extension"]!.AsArray();
        parts.Select(part => (string)part!["url"]!).ShouldBe(["ombCategory", "text"]);
        JsonNode coding = parts[0]!["valueCoding"]!;
        ((string)coding["system"]!).ShouldBe("urn:oid:2.16.840.1.113883.6.238");
        return ((string)coding["code"]!, (string)coding["display"]!, (string)parts[1]!["valueString"]!);
    }

    private static (string Code, string Display) Coding(JsonNode concept, string system)
    {
        JsonNode coding = concept["coding"]!.AsArray().Single()!;
        ((string)coding["system"]!).ShouldBe(system);
        return ((string)coding["code"]!, (string)coding["display"]!);
    }

    // Each share within four binomial standard errors of its expectation over the patients, so a small weight is
    // constrained as tightly as its sampling allows.
    private static void AssertShares(List<string> codes, double presence, IReadOnlyDictionary<string, double> weights)
    {
        ((double)codes.Count / Patients).ShouldBe(presence, BinomialTolerance(presence));
        codes.ShouldBeSubsetOf(weights.Keys);
        foreach ((string code, double weight) in weights)
        {
            double expected = presence * weight;
            ((double)codes.Count(c => c == code) / Patients).ShouldBe(expected, BinomialTolerance(expected), code);
        }
    }

    private static double BinomialTolerance(double share) => Math.Max(4 * Math.Sqrt(share * (1 - share) / Patients), 1.0 / Patients);
}
