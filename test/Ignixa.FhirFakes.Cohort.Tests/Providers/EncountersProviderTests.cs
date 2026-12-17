// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Providers;

/// <summary>
/// Encounter details: <c>partOf</c>, the location history, <c>serviceProvider</c> and <c>hospitalization</c>.
/// </summary>
public class EncountersProviderTests
{
    private const ulong Seed = 42;
    private const int Patients = 200;
    private const int PatientsPerFacility = 64;
    private const string AdmitSourceSystem = "http://terminology.hl7.org/CodeSystem/admit-source";
    private const string DischargeDispositionSystem = "http://terminology.hl7.org/CodeSystem/discharge-disposition";
    private const string PrioritySystem = "http://terminology.hl7.org/CodeSystem/v3-ActPriority";
    private const string ServiceTypeSystem = "http://terminology.hl7.org/CodeSystem/v2-0069";
    private const string SnomedCt = "http://snomed.info/sct";

    // The authored defaults (default-model.sources.md, "Patient and encounter shapes"): the elective share of admissions
    // that do not arrive through the ED, the hospital services and the ED visits' arrival sources.
    private const double ElectiveShare = 0.6;

    private static readonly Dictionary<string, (string Display, double Weight)> ServiceTypes = new(StringComparer.Ordinal)
    {
        ["MED"] = ("Medical Service", 0.6),
        ["SUR"] = ("Surgical Service", 0.25),
        ["CAR"] = ("Cardiac Service", 0.1),
        ["PUL"] = ("Pulmonary Service", 0.04),
        ["URO"] = ("Urology Service", 0.01),
    };

    private static readonly Dictionary<string, double> EdAdmitSources = new(StringComparer.Ordinal)
    {
        ["other"] = 0.7,
        ["gp"] = 0.1,
        ["nursing"] = 0.08,
        ["hosp-trans"] = 0.07,
        ["mp"] = 0.05,
    };

    // Quirks off: these tests pin the clean location layout and ED hand-over; QuirkTests pins the quirks over it.
    private static readonly EffectiveModel Model = EngineRuns.Patched("""{"topology":{"patientsPerFacility":64},"quirks":{"enabled":false}}""");
    private static readonly InMemoryResourceWriter Run = EngineRuns.Generate(Model, Seed, 0, Patients);
    private static readonly Dictionary<string, long> PatientIndex =
        Enumerable.Range(0, Patients).ToDictionary(i => $"Patient/{CohortEngine.PatientId(Seed, i)}", i => (long)i);

    [Fact]
    public void GivenIcuEncounters_WhenGenerated_ThenPartOfIsTheHospitalEncounterOfTheStay()
    {
        // Arrange
        Dictionary<string, JsonObject> hospital = ById(ResourceKind.HospitalEncounter);
        List<JsonObject> icu = [.. EngineRuns.Parse(Run, ResourceKind.IcuEncounter)];

        // Act / Assert
        icu.ShouldNotBeEmpty();
        foreach (JsonObject encounter in icu)
        {
            JsonObject stay = hospital[(string)encounter["partOf"]!["reference"]!];
            Subject(stay).ShouldBe(Subject(encounter));
            Start(encounter).ShouldBeInRange(Start(stay), End(stay));
            End(encounter).ShouldBeInRange(Start(stay), End(stay));
        }
    }

    [Fact]
    public void GivenEdEncounters_WhenGenerated_ThenPartOfIsTheHospitalEncounterTheVisitLeadsTo()
    {
        // Arrange
        Dictionary<string, JsonObject> hospital = ById(ResourceKind.HospitalEncounter);
        List<JsonObject> ed = [.. EngineRuns.Parse(Run, ResourceKind.EdEncounter)];

        // Act / Assert
        ed.ShouldNotBeEmpty();
        foreach (JsonObject encounter in ed)
        {
            JsonObject stay = hospital[(string)encounter["partOf"]!["reference"]!];
            Subject(stay).ShouldBe(Subject(encounter));
            End(encounter).ShouldBe(Start(stay));
        }

        EngineRuns.Parse(Run, ResourceKind.HospitalEncounter).ShouldAllBe(e => e["partOf"] == null);
    }

    [Fact]
    public void GivenEncounters_WhenGenerated_ThenLocationPeriodsAreContiguousAndSpanTheEncounter()
    {
        foreach (ResourceKind kind in EngineRuns.EncounterKinds)
        {
            List<JsonObject> encounters = [.. EngineRuns.Parse(Run, kind)];
            encounters.ShouldNotBeEmpty();
            foreach (JsonObject encounter in encounters)
            {
                JsonArray locations = encounter["location"]!.AsArray();
                locations.Count.ShouldBeGreaterThan(0);
                Instant(locations[0]!["period"]!["start"]).ShouldBe(Start(encounter));
                Instant(locations[^1]!["period"]!["end"]).ShouldBe(End(encounter));
                for (int i = 0; i < locations.Count; i++)
                {
                    Instant(locations[i]!["period"]!["end"]).ShouldBeGreaterThanOrEqualTo(Instant(locations[i]!["period"]!["start"]));
                    if (i > 0)
                    {
                        Instant(locations[i]!["period"]!["start"]).ShouldBe(Instant(locations[i - 1]!["period"]!["end"]));
                        LocationOf(locations[i]!).ShouldNotBe(LocationOf(locations[i - 1]!), "adjacent segments in one location are merged");
                    }
                }
            }
        }
    }

    [Fact]
    public void GivenEncounters_WhenGenerated_ThenLocationsAreFacilityUnitsOfTheirRole()
    {
        // Arrange
        Dictionary<string, JsonObject> icuByStay = EngineRuns.Parse(Run, ResourceKind.IcuEncounter).ToDictionary(e => (string)e["partOf"]!["reference"]!);

        // Act / Assert
        foreach (JsonObject ed in EngineRuns.Parse(Run, ResourceKind.EdEncounter))
        {
            ed["location"]!.AsArray().Select(LocationOf).ShouldBe([UnitLocation(ed, "ed")]);
        }

        foreach (JsonObject icu in EngineRuns.Parse(Run, ResourceKind.IcuEncounter))
        {
            icu["location"]!.AsArray().Select(LocationOf).ShouldBe([UnitLocation(icu, "icu")]);
        }

        foreach (JsonObject stay in EngineRuns.Parse(Run, ResourceKind.HospitalEncounter))
        {
            JsonArray locations = stay["location"]!.AsArray();
            string ward = UnitLocation(stay, "ward");
            string icuUnit = UnitLocation(stay, "icu");
            locations.Select(LocationOf).ShouldAllBe(location => location == ward || location == icuUnit);
            if (icuByStay.TryGetValue($"Encounter/{stay["id"]}", out JsonObject? icu))
            {
                // A zero-length ICU segment is dropped from the history; any other appears with the ICU stay's period.
                JsonNode? segment = locations.SingleOrDefault(l => LocationOf(l!) == icuUnit);
                if (Start(icu) < End(icu))
                {
                    segment.ShouldNotBeNull();
                    Instant(segment["period"]!["start"]).ShouldBe(Start(icu));
                    Instant(segment["period"]!["end"]).ShouldBe(End(icu));
                }
            }
            else
            {
                locations.Select(LocationOf).ShouldBe([ward]);
            }
        }
    }

    [Fact]
    public void GivenEncounters_WhenGenerated_ThenServiceProviderIsThePatientsFacility()
    {
        // Act
        List<JsonObject> encounters = [.. EngineRuns.EncounterKinds.SelectMany(kind => EngineRuns.Parse(Run, kind))];

        // Assert
        encounters.Select(e => (string)e["serviceProvider"]!["reference"]!).Distinct().Count().ShouldBe(4);
        encounters.ShouldAllBe(e => (string)e["serviceProvider"]!["reference"]! == $"Organization/{ReferenceProvider.OrganizationId(Seed, Facility(e))}");
    }

    [Fact]
    public void GivenHospitalEncounters_WhenGenerated_ThenAdmitSourceIsEmergencyExactlyForEdArrivals()
    {
        // Arrange
        HashSet<string> viaEd = [.. EngineRuns.Parse(Run, ResourceKind.EdEncounter).Select(e => (string)e["partOf"]!["reference"]!)];
        IReadOnlyDictionary<string, double> weights = Model.Model.Topology.AdmitSource!.Weights!;

        // Act / Assert
        viaEd.ShouldNotBeEmpty();
        foreach (JsonObject stay in EngineRuns.Parse(Run, ResourceKind.HospitalEncounter))
        {
            JsonNode coding = stay["hospitalization"]!["admitSource"]!["coding"]![0]!;
            ((string)coding["system"]!).ShouldBe(AdmitSourceSystem);
            if (viaEd.Contains($"Encounter/{stay["id"]}"))
            {
                ((string)coding["code"]!).ShouldBe("emd");
                ((string)coding["display"]!).ShouldBe("From accident/emergency department");
            }
            else
            {
                weights.ShouldContainKey((string)coding["code"]!);
            }
        }
    }

    [Fact]
    public void GivenHospitalEncounters_WhenGenerated_ThenDeceasedPatientsExpireAtTheirLastStayOnly()
    {
        // Arrange
        HashSet<string> deceased = [.. EngineRuns.Parse(Run, ResourceKind.Patient).Where(p => p["deceasedDateTime"] is not null).Select(p => $"Patient/{p["id"]}")];
        IReadOnlyDictionary<string, double> weights = Model.Model.Topology.DischargeDisposition!.Weights!;

        // Act
        List<(JsonObject Stay, bool Last)> stays =
        [
            .. EngineRuns.Parse(Run, ResourceKind.HospitalEncounter).GroupBy(Subject)
                .SelectMany(patient => patient.OrderBy(Start).Select((stay, i) => (stay, i == patient.Count() - 1))),
        ];

        // Assert
        deceased.ShouldNotBeEmpty();
        foreach ((JsonObject stay, bool last) in stays)
        {
            JsonNode coding = stay["hospitalization"]!["dischargeDisposition"]!["coding"]![0]!;
            ((string)coding["system"]!).ShouldBe(DischargeDispositionSystem);
            if (last && deceased.Contains(Subject(stay)))
            {
                ((string)coding["code"]!).ShouldBe("exp");
                ((string)coding["display"]!).ShouldBe("Expired");
            }
            else
            {
                weights.ShouldContainKey((string)coding["code"]!);
            }
        }
    }

    [Fact]
    public void GivenIcuEncounters_WhenGenerated_ThenNoHospitalization() =>
        EngineRuns.Parse(Run, ResourceKind.IcuEncounter).ShouldAllBe(e => e["hospitalization"] == null);

    [Fact]
    public void GivenEdEncounters_WhenGenerated_ThenHospitalizationIsAnArrivalSourceOnly()
    {
        // Act
        List<JsonObject> ed = [.. EngineRuns.Parse(Run, ResourceKind.EdEncounter)];

        // Assert
        ed.ShouldNotBeEmpty();
        foreach (JsonObject visit in ed)
        {
            JsonObject hospitalization = visit["hospitalization"]!.AsObject();
            hospitalization.Select(property => property.Key).ShouldBe(["admitSource"]);
            JsonNode coding = hospitalization["admitSource"]!["coding"]!.AsArray().Single()!;
            ((string)coding["system"]!).ShouldBe(AdmitSourceSystem);
            EdAdmitSources.ShouldContainKey((string)coding["code"]!);
            ((string?)coding["display"]).ShouldBe(EncounterTerminology.AdmitSourceDisplay((string)coding["code"]!));
        }
    }

    [Fact]
    public void GivenManyEdVisits_WhenGenerated_ThenArrivalSourcesFollowTheAuthoredWeights()
    {
        // Arrange: every stay arrives through the ED and no leaf volumes, so generation is quick.
        EffectiveModel model = EngineRuns.Patched("""{"topology":{"edShare":1},"volumes":null}""");

        // Act
        List<JsonObject> visits = [.. EngineRuns.Parse(EngineRuns.Generate(model, Seed, 0, 2000), ResourceKind.EdEncounter)];

        // Assert
        AssertShares(visits, "admitSource", EdAdmitSources);
    }

    [Fact]
    public void GivenEncounters_WhenGenerated_ThenIdentifierIsUsualAndAssignedByTheFacilityAndClassCarriesItsDisplay()
    {
        // Act / Assert
        foreach (JsonObject encounter in EngineRuns.EncounterKinds.SelectMany(kind => EngineRuns.Parse(Run, kind)))
        {
            JsonNode identifier = encounter["identifier"]!.AsArray().Single()!;
            ((string)identifier["use"]!).ShouldBe("usual");
            ((string)identifier["assigner"]!["reference"]!).ShouldBe((string)encounter["serviceProvider"]!["reference"]!);
            ((string)identifier["assigner"]!["reference"]!).ShouldBe($"Organization/{ReferenceProvider.OrganizationId(Seed, Facility(encounter))}");
            string classCode = (string)encounter["class"]!["code"]!;
            ((string)encounter["class"]!["display"]!).ShouldBe(classCode switch
            {
                "IMP" => "inpatient encounter",
                "EMER" => "emergency",
                "ACUTE" => "inpatient acute",
                _ => throw new ShouldAssertException($"Unexpected class {classCode}."),
            });
        }
    }

    [Fact]
    public void GivenEncounters_WhenGenerated_ThenTypeAndPriorityFollowTheEncounterKindAndArrivalRoute()
    {
        // Arrange
        HashSet<string> viaEd = [.. EngineRuns.Parse(Run, ResourceKind.EdEncounter).Select(e => (string)e["partOf"]!["reference"]!)];

        // Act / Assert
        foreach (JsonObject visit in EngineRuns.Parse(Run, ResourceKind.EdEncounter))
        {
            SnomedType(visit).ShouldBe(("4525004", "Emergency department patient visit"));
            visit["priority"].ShouldBeNull();
            visit["serviceType"].ShouldBeNull();
        }

        foreach (JsonObject icu in EngineRuns.Parse(Run, ResourceKind.IcuEncounter))
        {
            SnomedType(icu).ShouldBe(("305351004", "Admission to intensive care unit"));
            icu["priority"].ShouldBeNull();
            icu["serviceType"].ShouldBeNull();
        }

        List<JsonObject> stays = [.. EngineRuns.Parse(Run, ResourceKind.HospitalEncounter)];
        stays.ShouldContain(stay => !viaEd.Contains($"Encounter/{stay["id"]}"));
        foreach (JsonObject stay in stays)
        {
            (string Code, string Display) priority = Coded(stay["priority"]!, PrioritySystem);
            (string Code, string Display) type = SnomedType(stay);
            if (viaEd.Contains($"Encounter/{stay["id"]}"))
            {
                priority.ShouldBe(("EM", "emergency"));
                type.ShouldBe(("183452005", "Emergency hospital admission"));
            }
            else
            {
                (priority, type).ShouldBeOneOf(
                    (("EL", "elective"), ("8715000", "Hospital admission, elective")),
                    (("UR", "urgent"), ("32485007", "Hospital admission")));
            }
        }
    }

    [Fact]
    public void GivenHospitalEncounters_WhenGenerated_ThenServiceTypeIsAnHl7HospitalService()
    {
        // Act / Assert
        foreach (JsonObject stay in EngineRuns.Parse(Run, ResourceKind.HospitalEncounter))
        {
            (string code, string display) = Coded(stay["serviceType"]!, ServiceTypeSystem);
            ServiceTypes.ShouldContainKey(code);
            display.ShouldBe(ServiceTypes[code].Display);
        }
    }

    [Fact]
    public void GivenManyDirectAdmissions_WhenGenerated_ThenAdmitSourceSharesFollowWeights()
    {
        // Arrange: no ED arrivals and no leaf volumes, so every stay draws its admit source and generation is quick.
        EffectiveModel model = EngineRuns.Patched("""{"topology":{"edShare":0},"population":{"deceasedShare":0},"volumes":null}""");

        // Act
        List<JsonObject> stays = [.. EngineRuns.Parse(EngineRuns.Generate(model, Seed, 0, 3000), ResourceKind.HospitalEncounter)];

        // Assert
        AssertShares(stays, "admitSource", model.Model.Topology.AdmitSource!.Weights!);
        AssertShares(stays, "dischargeDisposition", model.Model.Topology.DischargeDisposition!.Weights!);
        AssertConceptShares(stays, "serviceType", ServiceTypes.ToDictionary(entry => entry.Key, entry => entry.Value.Weight));
        AssertConceptShares(stays, "priority", new Dictionary<string, double> { ["EL"] = ElectiveShare, ["UR"] = 1 - ElectiveShare });
    }

    [Fact]
    public void GivenNoUnitsAndNoHospitalizationModel_WhenRun_ThenBuildingLocationAndNoHospitalization()
    {
        // Arrange
        EffectiveModel model = EngineRuns.Patched("""{"topology":{"units":null,"admitSource":null,"dischargeDisposition":null}}""");

        // Act
        InMemoryResourceWriter run = EngineRuns.GenerateRun(model, Seed, 0, 50);

        // Assert
        string site = $"Location/{EngineRuns.Parse(run, ResourceKind.Location).Single()["id"]}";
        foreach (JsonObject encounter in EngineRuns.EncounterKinds.SelectMany(kind => EngineRuns.Parse(run, kind)))
        {
            encounter["location"]!.AsArray().Select(LocationOf).ShouldBe([site]);
            encounter["hospitalization"].ShouldBeNull();
        }
    }

    [Fact]
    public void GivenAdmitSourceChange_WhenGenerated_ThenOnlyHospitalEncounterBytesChange()
    {
        // Act
        InMemoryResourceWriter patched = EngineRuns.Generate(
            EngineRuns.Patched("""{"topology":{"patientsPerFacility":64,"admitSource":{"weights":{"mp":0}}},"quirks":{"enabled":false}}"""), Seed, 0, Patients);

        // Assert
        patched.ToNdjson(ResourceKind.HospitalEncounter).ShouldNotBe(Run.ToNdjson(ResourceKind.HospitalEncounter));
        EngineRuns.PatientKinds.Where(kind => kind != ResourceKind.HospitalEncounter)
            .ShouldAllBe(kind => patched.ToNdjson(kind) == Run.ToNdjson(kind));
    }

    private static void AssertShares(List<JsonObject> stays, string element, IReadOnlyDictionary<string, double> weights)
    {
        double total = weights.Values.Sum();
        Dictionary<string, int> counts = stays.GroupBy(s => (string)s["hospitalization"]![element]!["coding"]![0]!["code"]!)
            .ToDictionary(g => g.Key, g => g.Count());
        counts.Keys.ShouldBeSubsetOf(weights.Keys);
        foreach ((string code, double weight) in weights)
        {
            ((double)counts.GetValueOrDefault(code) / stays.Count).ShouldBe(weight / total, 0.03, $"{element} {code}");
        }
    }

    private static void AssertConceptShares(List<JsonObject> stays, string element, IReadOnlyDictionary<string, double> weights)
    {
        Dictionary<string, int> counts = stays.GroupBy(s => (string)s[element]!["coding"]![0]!["code"]!).ToDictionary(g => g.Key, g => g.Count());
        counts.Keys.ShouldBeSubsetOf(weights.Keys);
        foreach ((string code, double weight) in weights)
        {
            ((double)counts.GetValueOrDefault(code) / stays.Count).ShouldBe(weight, 0.03, $"{element} {code}");
        }
    }

    private static (string Code, string Display) SnomedType(JsonObject encounter) => Coded(encounter["type"]!.AsArray().Single()!, SnomedCt);

    private static (string Code, string Display) Coded(JsonNode concept, string system)
    {
        JsonNode coding = concept["coding"]!.AsArray().Single()!;
        ((string)coding["system"]!).ShouldBe(system);
        return ((string)coding["code"]!, (string)coding["display"]!);
    }

    private static string UnitLocation(JsonObject encounter, string unitKey) =>
        $"Location/{ReferenceProvider.LocationId(Seed, Facility(encounter), unitKey)}";

    private static long Facility(JsonObject encounter) => PatientIndex[Subject(encounter)] / PatientsPerFacility;

    private static Dictionary<string, JsonObject> ById(ResourceKind kind) => EngineRuns.Parse(Run, kind).ToDictionary(e => $"Encounter/{e["id"]}");

    private static string LocationOf(JsonNode? segment) => (string)segment!["location"]!["reference"]!;

    private static string Subject(JsonObject resource) => (string)resource["subject"]!["reference"]!;

    private static DateTimeOffset Start(JsonObject encounter) => Instant(encounter["period"]!["start"]);

    private static DateTimeOffset End(JsonObject encounter) => Instant(encounter["period"]!["end"]);

    private static DateTimeOffset Instant(JsonNode? node) => DateTimeOffset.Parse((string)node!, CultureInfo.InvariantCulture);
}
