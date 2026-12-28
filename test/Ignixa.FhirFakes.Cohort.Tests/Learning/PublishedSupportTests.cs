// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// What a learned layer (<see cref="ModelLearner.Complete"/>) tells of groups below <c>minPatientsPerCell</c>: that some were
/// withheld, and nothing else. Each corpus is an engine run with some patients' records edited or left out.
/// </summary>
public class PublishedSupportTests
{
    private const ulong Seed = 42;
    private const int Patients = 63;
    private const int MinPatients = 10;
    private const string SuppressedCells = "suppressedCells";

    private static readonly EffectiveModel Model = EngineRuns.GoldenModel;

    private static readonly Lazy<InMemoryResourceWriter> Run = new(() => EngineRuns.GenerateRun(Model, Seed, 0, Patients));

    [Fact]
    public void GivenACorpus_WhenLearned_ThenEveryPatientCountIsRoundedAndNoOtherCountIsPublished()
    {
        // Act
        JsonObject learned = Learn((_, _) => { });

        // Assert
        (string Path, double Value)[] numbers = [.. Numbers(learned["support"]!, "support")];
        numbers.Count(number => number.Path.EndsWith(".patients", StringComparison.Ordinal)).ShouldBeGreaterThan(50);
        numbers.Where(number => number.Path.EndsWith(".patients", StringComparison.Ordinal)).ShouldAllBe(number => number.Value % MinPatients == 0);
        numbers.Select(number => number.Path.Split('.'))
            .Where(path => !path.Contains("units") && !path.Contains("shrunk"))
            .Select(path => path[^1])
            .Distinct()
            .ShouldBe(["patients", "minPatientsPerCell", SuppressedCells, "sampleCapacity", "valueBudget"], ignoreOrder: true);
    }

    [Fact]
    public void GivenOnePatientOfAGender_WhenLearned_ThenTheLayerIsThatOfTheCorpusNotStatingIt()
    {
        // Arrange
        string patient = Ids(ResourceKind.Patient)[7];

        // Act
        JsonObject one = Learn((kind, resource) => { if (kind == ResourceKind.Patient && Id(resource) == patient) { resource["gender"] = "other"; } });
        JsonObject none = Learn((kind, resource) => { if (kind == ResourceKind.Patient && Id(resource) == patient) { resource.Remove("gender"); } });

        // Assert
        ShouldDifferInSuppressedCellsAlone(one, none, "population");
    }

    [Fact]
    public void GivenOneStayOfAnAdmitSource_WhenLearned_ThenTheLayerIsThatOfTheCorpusNotStatingIt()
    {
        // Arrange: a stay admitted from a source the run holds none of, and the same stay without one.
        HashSet<string> withEd = [.. EngineRuns.Parse(Run.Value, ResourceKind.EdEncounter).Select(ed => ((string)ed["partOf"]!["reference"]!)["Encounter/".Length..])];
        string stay = EngineRuns.Parse(Run.Value, ResourceKind.HospitalEncounter).Select(Id).First(id => !withEd.Contains(id));
        string[] seen = [.. EngineRuns.Parse(Run.Value, ResourceKind.HospitalEncounter).Select(encounter => (string?)encounter["hospitalization"]?["admitSource"]?["coding"]?[0]?["code"]).OfType<string>()];
        string rare = EncounterTerminology.WeightedAdmitSources.First(code => !seen.Contains(code));

        // Act
        JsonObject one = Learn((kind, resource) => Edit(kind, resource, admitSource => admitSource["coding"]![0]!["code"] = rare));
        JsonObject none = Learn((kind, resource) => Edit(kind, resource, admitSource => admitSource.Parent!.AsObject().Remove("admitSource")));

        // Assert
        ShouldDifferInSuppressedCellsAlone(one, none, "topology");

        void Edit(ResourceKind kind, JsonObject resource, Action<JsonNode> edit)
        {
            if (kind == ResourceKind.HospitalEncounter && Id(resource) == stay)
            {
                edit(resource["hospitalization"]!["admitSource"]!);
            }
        }
    }

    [Fact]
    public void GivenAReferenceRangeOnOnePatientsResults_WhenLearned_ThenItIsNotWritten()
    {
        // Arrange: one patient's sodium results alone carry a range, of bounds no other number of the corpus has.
        string patient = $"Patient/{Ids(ResourceKind.Patient)[3]}";

        // Act
        JsonObject learned = Learn((kind, resource) =>
        {
            if (kind != ResourceKind.LabObservation || Code(resource) != "2951-2")
            {
                return;
            }

            if ((string)resource["subject"]!["reference"]! == patient)
            {
                resource["referenceRange"] = new JsonArray(new JsonObject { ["low"] = new JsonObject { ["value"] = 131.7 }, ["high"] = new JsonObject { ["value"] = 146.3 } });
            }
            else
            {
                resource.Remove("referenceRange");
            }
        });

        // Assert
        JsonObject sodium = learned["items"]!["lab"]!["2951-2"]!.AsObject();
        sodium.ContainsKey("referenceLow").ShouldBeFalse();
        sodium.ContainsKey("referenceHigh").ShouldBeFalse();
        learned.ToJsonString().ShouldNotContain("131.7");
        learned.ToJsonString().ShouldNotContain("146.3");
    }

    [Fact]
    public void GivenOnePatientsValuesWrittenMorePrecisely_WhenLearned_ThenTheItemsDecimalsAreTheOthers()
    {
        // Arrange: sodium is written whole but for one patient, whose results are well over a hundredth of it.
        string patient = EngineRuns.Parse(Run.Value, ResourceKind.LabObservation).Where(lab => Code(lab) == "2951-2")
            .GroupBy(lab => (string)lab["subject"]!["reference"]!).MaxBy(results => results.Count())!.Key;

        // Act
        JsonObject learned = Learn((kind, resource) =>
        {
            if (kind == ResourceKind.LabObservation && Code(resource) == "2951-2" && resource["valueQuantity"] is JsonObject quantity)
            {
                double value = Math.Round((double)quantity["value"]!);
                quantity["value"] = (string)resource["subject"]!["reference"]! == patient ? value + 0.125 : value;
            }
        });

        // Assert
        ((int)learned["items"]!["lab"]!["2951-2"]!["decimals"]!).ShouldBe(0);
    }

    [Fact]
    public void GivenACodeOfOnePatient_WhenLearned_ThenNoTotalTellsHowManyRecordsItHas()
    {
        // Arrange: one patient's many glucose results under a code of their own.
        string patient = EngineRuns.Parse(Run.Value, ResourceKind.LabObservation).Where(lab => Code(lab) == "2345-7")
            .GroupBy(lab => (string)lab["subject"]!["reference"]!).MaxBy(results => results.Count())!.Key;

        // Act
        JsonObject learned = Learn((kind, resource) =>
        {
            if (kind == ResourceKind.LabObservation && Code(resource) == "2345-7" && (string)resource["subject"]!["reference"]! == patient)
            {
                resource["code"]!["coding"]![0]!["code"] = "rare-1";
                resource["code"]!["coding"]![0]!["display"] = "Rare analyte";
            }
        });

        // Assert
        learned.ToJsonString().ShouldNotContain("rare-1");
        learned.ToJsonString().ShouldNotContain("Rare analyte");
        ((long)learned["support"]!["items"]![SuppressedCells]!).ShouldBeGreaterThan(0);
        learned["support"]!["items"]!.AsObject().ContainsKey("records").ShouldBeFalse();
        learned["support"]!.AsObject().ContainsKey("records").ShouldBeFalse();
        learned["support"]!.AsObject().ContainsKey("references").ShouldBeFalse();
    }

    [Fact]
    public void GivenEventsOfAGroupOnOnePatientAlone_WhenLearned_ThenItsCountsAreWithheld()
    {
        // Arrange: every stay counts its cultures, but only one patient's stays have any.
        string patient = EngineRuns.Parse(Run.Value, ResourceKind.MicrobiologyTestObservation).GroupBy(Subject).MaxBy(cultures => cultures.Count())!.Key;

        // Act
        JsonObject learned = LearnOnly((kind, resource) => kind != ResourceKind.MicrobiologyTestObservation || Subject(resource) == patient);

        // Assert
        learned["volumes"]!.AsObject().ContainsKey("microbiology").ShouldBeFalse(learned["volumes"]!["microbiology"]?.ToJsonString());
        learned["volumes"]!.AsObject().ContainsKey("diagnosis").ShouldBeTrue();
        learned["support"]!["volumes"]!["suppressedGroups"]!.AsArray().Select(group => (string)group!).ShouldContain("microbiology");
    }

    [Fact]
    public void GivenAFewReadmittedPatients_WhenLearned_ThenStaysPerPatientAreWithheld()
    {
        // Arrange: three patients keep their stays, everyone else the first alone.
        ILookup<string, string> stays = EngineRuns.Parse(Run.Value, ResourceKind.HospitalEncounter).ToLookup(Subject, Id);
        HashSet<string> readmitted = [.. stays.Where(patient => patient.Count() > 1).Select(patient => patient.Key).Take(3)];
        HashSet<string> dropped = [.. stays.Where(patient => !readmitted.Contains(patient.Key)).SelectMany(patient => patient.Skip(1))];
        readmitted.Count.ShouldBe(3);

        // Act
        JsonObject learned = LearnOnly((kind, resource) => kind != ResourceKind.HospitalEncounter || !dropped.Contains(Id(resource)));

        // Assert
        learned["topology"]!.AsObject().ContainsKey("staysPerPatient").ShouldBeFalse(learned["topology"]!["staysPerPatient"]?.ToJsonString());
        learned["topology"]!.AsObject().ContainsKey("losDays").ShouldBeTrue();
    }

    [Fact]
    public void GivenAFewPatientsWithSeveralDispensesOfAnOrder_WhenLearned_ThenDispensesPerOrderAreWithheld()
    {
        // Arrange: two patients keep every dispense of an order, everyone else the first alone.
        IGrouping<string, JsonObject>[] orders = [.. EngineRuns.Parse(Run.Value, ResourceKind.HospitalMedicationDispense).GroupBy(dispense => (string)dispense["authorizingPrescription"]![0]!["reference"]!)];
        HashSet<string> several = [.. orders.Where(order => order.Count() > 1).Select(order => Subject(order.First())).Distinct().Take(2)];
        HashSet<string> dropped = [.. orders.Where(order => !several.Contains(Subject(order.First()))).SelectMany(order => order.Skip(1)).Select(Id)];
        several.Count.ShouldBe(2);

        // Act
        JsonObject learned = LearnOnly((kind, resource) => kind != ResourceKind.HospitalMedicationDispense || !dropped.Contains(Id(resource)));

        // Assert
        JsonObject dispenses = learned["chains"]!["requestToDispense"]!.AsObject();
        dispenses.ContainsKey("children").ShouldBeFalse(dispenses.ToJsonString());
        dispenses.ContainsKey("share").ShouldBeTrue();
    }

    [Fact]
    public void GivenAnItemVaryingInOnePatientAlone_WhenLearned_ThenNothingTellsHowItVaries()
    {
        // Arrange: sodium is 140 in every result but one patient's.
        string patient = EngineRuns.Parse(Run.Value, ResourceKind.LabObservation).Where(lab => Code(lab) == "2951-2").GroupBy(Subject).MaxBy(results => results.Count())!.Key;

        // Act
        JsonObject learned = Learn((kind, resource) =>
        {
            if (kind == ResourceKind.LabObservation && Code(resource) == "2951-2" && resource["valueQuantity"] is JsonObject quantity)
            {
                quantity["value"] = Subject(resource) == patient ? 120 + (Id(resource)[0] % 7) : 140;
            }
        });

        // Assert
        learned["items"]!["lab"]!["2951-2"]!["values"]!["knots"]!.AsArray().Select(knot => (double)knot!).Distinct().ShouldBe([140]);
        learned["baselines"]!.AsObject().ContainsKey("2951-2").ShouldBeFalse();
        learned["panels"]!.AsObject().Where(panel => Model.Model.Panels[panel.Key].Items.Contains("2951-2")).ShouldAllBe(panel => panel.Value!["correlation"] == null);
    }

    [Fact]
    public void GivenOnePatientHoldingEveryStandardCoding_WhenLearned_ThenTheRateOfTheOthersIsWithheld()
    {
        // Arrange: one patient's many results are coded in LOINC, a single one of 15 others in another system, by a code of
        // its own, so that no code's own system is known and LOINC, the most common, is every code's.
        string patient = EngineRuns.Parse(Run.Value, ResourceKind.LabObservation).GroupBy(Subject).MaxBy(results => results.Count())!.Key;
        HashSet<string> seen = [];

        // Act
        JsonObject learned = Observed(
            Learner(),
            (kind, resource) =>
            {
                if (kind == ResourceKind.LabObservation && Subject(resource) != patient)
                {
                    resource["code"]!["coding"]![0]!["system"] = "http://example.org/labs";
                    resource["code"]!["coding"]![0]!["code"] = Subject(resource)["Patient/".Length..];
                }
            },
            (kind, resource) => kind != ResourceKind.LabObservation || Subject(resource) == patient || (seen.Count < 15 && seen.Add(Subject(resource)))).Complete();

        // Assert
        learned["messiness"]!["faults"]!["CodeSystemFallback"]?["LabObservation"].ShouldBeNull();
    }

    [Fact]
    public void GivenALearnerForVerification_WhenItsLayerIsPublished_ThenNoCountOfPatientsPerDrugLeavesWithIt()
    {
        // Act: the exact layer counts them, for a verifier in the same process.
        JsonObject exact = Observed(ForVerification(), (_, _) => { }).CompleteExact();
        JsonObject published = Observed(ForVerification(), (_, _) => { }).Complete();

        // Assert
        exact["support"]!["items"]!["formulary"]!["patients"]!["drug"]!.AsObject().ShouldNotBeEmpty();
        published["support"]!["items"]!["formulary"]!.AsObject().Select(entry => entry.Key).ShouldBe(["learned"]);

        static ModelLearner ForVerification() => ModelLearner.ForVerification(KindMap.ForEngine(Model), new LearnOptions(MinPatients), Model.Model);
    }

    // The layers are equal but for the count of withheld cells of the section, which the first has more of.
    private static void ShouldDifferInSuppressedCellsAlone(JsonObject one, JsonObject none, string section)
    {
        JsonObject support = one["support"]![section]!.AsObject();
        long withheld = (long)support[SuppressedCells]!;
        withheld.ShouldBe((long)none["support"]![section]![SuppressedCells]! + 1);
        support[SuppressedCells] = withheld - 1;
        one.ToJsonString().ShouldBe(none.ToJsonString());
    }

    private static IEnumerable<(string Path, double Value)> Numbers(JsonNode node, string path) => node switch
    {
        JsonObject members => members.Where(member => member.Value is not null).SelectMany(member => Numbers(member.Value!, $"{path}.{member.Key}")),
        JsonArray entries => entries.Where(entry => entry is not null).SelectMany(entry => Numbers(entry!, path)),
        _ when node.GetValueKind() == JsonValueKind.Number => [(path, (double)node)],
        _ => [],
    };

    private static string[] Ids(ResourceKind kind) => [.. EngineRuns.Parse(Run.Value, kind).Select(Id)];

    private static string Id(JsonObject resource) => (string)resource["id"]!;

    private static string Subject(JsonObject resource) => (string)resource["subject"]!["reference"]!;

    private static string Code(JsonObject resource) => (string)resource["code"]!["coding"]![0]!["code"]!;

    private static JsonObject Learn(Action<ResourceKind, JsonObject> edit) => Observed(Learner(), edit).Complete();

    // Learns from the records of the run that are kept.
    private static JsonObject LearnOnly(Func<ResourceKind, JsonObject, bool> keep) => Observed(Learner(), (_, _) => { }, keep).Complete();

    private static ModelLearner Learner() => new(KindMap.ForEngine(Model), new LearnOptions(MinPatients), Model.Model);

    private static ModelLearner Observed(ModelLearner learner, Action<ResourceKind, JsonObject> edit, Func<ResourceKind, JsonObject, bool>? keep = null)
    {
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            long line = 0;
            foreach (byte[] json in Run.Value.Get(info.Kind))
            {
                JsonObject resource = JsonNode.Parse(json)!.AsObject();
                if (keep?.Invoke(info.Kind, resource) == false)
                {
                    continue;
                }

                edit(info.Kind, resource);
                learner.Observe(new CorpusRecord($"{info.PathSegment}.ndjson", ++line, Encoding.UTF8.GetBytes(resource.ToJsonString())));
            }
        }

        return learner;
    }
}
