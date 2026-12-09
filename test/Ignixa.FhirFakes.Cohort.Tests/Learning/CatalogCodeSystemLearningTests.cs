// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.Cohort.Tests.Verification;
using Ignixa.FhirFakes.Cohort.Verification;
using Ignixa.FhirFakes.DataQuality;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// A corpus may code one catalog in several systems as a stable convention, each code always in its own: the learner
/// writes each learned code's dominant system on its entry, and counts a record as a code-system fallback only when its
/// system differs from its code's (or, for a code too thin to have one, from the systems its catalog uses), so the
/// learned fallback rate is the corpus's mis-coding rate, not its split.
/// </summary>
public class CatalogCodeSystemLearningTests
{
    private const ulong Seed = 42;
    private const int CorpusPatients = 300;
    private const string SystemA = "http://example.org/fhir/CodeSystem/local-a";
    private const string SystemB = "http://example.org/fhir/CodeSystem/local-b";
    private const string SystemC = "http://example.org/fhir/CodeSystem/local-c";
    private const string LocalCodeSystem = "http://ignixa.dev/fhir/cohort/CodeSystem/local";
    private const string ThinInB = "thin-b";
    private const string ThinInC = "thin-c";
    private const int ThinPatients = 3;

    // One record in fifty is coded in the other system.
    private const ulong MiscodedOneIn = 50;

    // Rates are written to six decimals.
    private const double RateRounding = 0.0000005;

    private static readonly ResourceKind[] Recoded = [ResourceKind.HospitalCondition, ResourceKind.EdCondition, ResourceKind.HospitalProcedure];

    private static readonly LearnOptions Options = new();

    private static readonly Lazy<EffectiveModel> LazyModel = new(() =>
        EngineRuns.Patched($$"""{ "canonicals": { "localCodeSystem": "{{LocalCodeSystem}}" } }"""));

    private static readonly Lazy<Corpus> LazyCorpus = new(() => BuildCorpus(Model));

    private static readonly Lazy<JsonObject> Learned = new(() => Learn(new ModelLearner(KindMap.ForEngine(Model), Options, Model.Model), LazyCorpus.Value.Records));

    private static EffectiveModel Model => LazyModel.Value;

    [Fact]
    public void GivenACatalogCodedInTwoLocalSystemsByCode_WhenLearned_ThenEachLearnedEntryCarriesItsCodesSystem()
    {
        // Arrange
        Corpus corpus = LazyCorpus.Value;

        // Act
        JsonObject learned = (JsonObject)Learned.Value.DeepClone();

        // Assert
        foreach (string catalog in (string[])["diagnosis", "procedure"])
        {
            JsonObject entries = learned["items"]![catalog]!.AsObject();
            corpus.KnownCodes[catalog].ShouldBeSubsetOf(entries.Select(entry => entry.Key), catalog);
            entries.Select(entry => entry.Key).ShouldNotContain(ThinInB);
            entries.Select(entry => entry.Key).ShouldNotContain(ThinInC);
            foreach ((string code, JsonNode? entry) in entries)
            {
                ((string?)entry!["system"]).ShouldBe(SystemOf(Model, catalog, code), $"{catalog}.{code}");
            }
        }
    }

    [Fact]
    public void GivenACatalogCodedInTwoLocalSystemsByCode_WhenLearned_ThenTheFallbackRateIsTheMiscodingRateNotTheSplit()
    {
        // Arrange
        Corpus corpus = LazyCorpus.Value;

        // Act
        JsonObject learned = (JsonObject)Learned.Value.DeepClone();

        // Assert
        foreach (ResourceKind kind in Recoded)
        {
            (long records, long minority, long expectedHits) = corpus.Counts[kind];
            ((double)minority / records).ShouldBeGreaterThan(0.25, $"{kind}: both systems carry a large share of the records");
            double rate = (double)learned["messiness"]!["faults"]!["CodeSystemFallback"]![ResourceKinds.Get(kind).Name]!;
            rate.ShouldBe((double)expectedHits / records, RateRounding, $"{kind}");
            rate.ShouldBeLessThan(0.05, $"{kind}");
        }
    }

    [Fact]
    public void GivenTheCorpusInReverseOrder_WhenLearned_ThenTheLayerIsIdentical()
    {
        // Arrange
        CorpusRecord[] reversed = [.. Enumerable.Reverse(LazyCorpus.Value.Records)];

        // Act
        JsonObject learned = Learn(new ModelLearner(KindMap.ForEngine(Model), Options, Model.Model), reversed);

        // Assert
        learned.ToJsonString().ShouldBe(Learned.Value.ToJsonString());
    }

    [Fact]
    public void GivenTheLearnedModel_WhenRun_ThenItsCodesCarryTheCorpusSystems()
    {
        // Arrange
        JsonObject layer = LearnedLayer.RelativeTo(Model.Merged, (JsonObject)Learned.Value.DeepClone()).Layer;
        EffectiveModel learned = ModelLoader.Load([new ModelLayer("base", Model.Merged), new ModelLayer("learned", layer)]);

        // Act
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(learned, Seed, 0, 60);

        // Assert
        foreach ((ResourceKind kind, string catalog) in ((ResourceKind, string)[])[(ResourceKind.HospitalCondition, "diagnosis"), (ResourceKind.HospitalProcedure, "procedure")])
        {
            (string Code, string? System)[] codings = [.. EngineRuns.Parse(writer, kind)
                .Select(resource => resource["code"]!["coding"]?[0])
                .Where(coding => coding is not null)
                .Select(coding => ((string)coding!["code"]!, (string?)coding["system"]))];
            codings.ShouldAllBe(coding => coding.System == SystemOf(Model, catalog, coding.Code) || coding.System == LocalCodeSystem, $"{kind}");
            codings.Select(coding => coding.System).ShouldContain(SystemA, $"{kind}");
            codings.Select(coding => coding.System).ShouldContain(SystemB, $"{kind}");
        }
    }

    [Fact]
    public void GivenAThinCodeInASystemOnlyTheModelDeclares_WhenASampleIsLearnedForVerification_ThenItIsNoFallback()
    {
        // Arrange: the model declares a never-drawn diagnosis in a system no other code uses; a few records carry it.
        EffectiveModel model = VerifierSamples.Patched(
            Model, $$"""{ "items": { "diagnosis": { "{{ThinInC}}": { "display": "Thin", "weight": 0, "system": "{{SystemC}}" } } } }""");
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, 100);
        HashSet<string> patients = [];
        List<CorpusRecord> records = [.. Records(writer, (kind, _, resource) =>
        {
            if (kind == ResourceKind.HospitalCondition && patients.Count < ThinPatients && patients.Add((string)resource["subject"]!["reference"]!))
            {
                Recode(resource, ThinInC, SystemC);
            }
        })];

        // Act
        JsonObject verifying = Learn(ModelLearner.ForVerification(KindMap.ForEngine(model), Options, model.Model), records);
        JsonObject corpus = Learn(new ModelLearner(KindMap.ForEngine(model), Options, model.Model), records);

        // Assert: verifying, the code's system is the one the model declares; learning a corpus, a model's declarations do
        // not hold, so its records are fallbacks, a cell too thin to write.
        ((double?)verifying["messiness"]!["faults"]!["CodeSystemFallback"]![ResourceKinds.Get(ResourceKind.HospitalCondition).Name]).ShouldBe(0);
        corpus["messiness"]!["faults"]!["CodeSystemFallback"]![ResourceKinds.Get(ResourceKind.HospitalCondition).Name].ShouldBeNull();
    }

    [Fact]
    public void GivenAModelWithPerCodeSystems_WhenASampleIsLearnedForVerificationAndVerified_ThenTheFallbackRatesMatchTheModel()
    {
        // Arrange: every coded fault at 0.1, its diagnoses and procedures split between two systems by code.
        EffectiveModel model = EngineRuns.FaultPatched(SplitPatch(EngineRuns.FaultGoldenModel));

        // Act
        (JsonObject learned, _) = VerifierSamples.LearnInProcess(model, model, 150, Seed);
        VerificationReport report = ModelVerifier.Verify(model, learned);

        // Assert: rates near the model's 0.1, where the census writes one (a kind's hits may rest on too few patients).
        foreach (ResourceKind kind in FaultCatalogue.Get(FaultKind.CodeSystemFallback).AppliesTo)
        {
            if (learned["messiness"]!["faults"]!["CodeSystemFallback"]![ResourceKinds.Get(kind).Name] is not null || kind is ResourceKind.HospitalCondition or ResourceKind.HospitalProcedure)
            {
                Rate(learned, kind).ShouldBeLessThan(0.2, $"{kind}");
            }
        }

        report.Checks.Where(check => check.Path.StartsWith("$.messiness.faults.CodeSystemFallback", StringComparison.Ordinal))
            .ShouldAllBe(check => check.Status != CheckStatus.Fail);
    }

    [Fact]
    public void GivenACorpusInEachCatalogsStandardSystem_WhenLearned_ThenNoEntryNamesASystem()
    {
        // Arrange: a run of the model, every code in its catalog's standard system but the fallbacks, in the local one.
        EffectiveModel model = EngineRuns.FaultGoldenModel;
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, 100);

        // Act
        JsonObject learned = Learn(new ModelLearner(KindMap.ForEngine(model), new LearnOptions(MinPatientsPerCell: 1), model.Model), Records(writer, (_, _, _) => { }));

        // Assert
        JsonObject items = learned["items"]!.AsObject();
        items.Count.ShouldBeGreaterThan(10);
        items.SelectMany(catalog => catalog.Value!.AsObject()).ShouldAllBe(entry => !entry.Value!.AsObject().ContainsKey("system"));
    }

    private static double Rate(JsonObject learned, ResourceKind kind) =>
        (double)learned["messiness"]!["faults"]!["CodeSystemFallback"]![ResourceKinds.Get(kind).Name]!;

    // The system a code of the split model's catalog is coded in: alternating by the code's ordinal rank in its catalog.
    private static string SystemOf(EffectiveModel model, string catalog, string code)
    {
        int rank = model.Model.Items.CodedCatalogs().Single(entry => entry.Name == catalog).Catalog.Keys.Order(StringComparer.Ordinal).ToList().IndexOf(code);
        rank.ShouldBeGreaterThanOrEqualTo(0, $"{catalog}.{code}");
        return rank % 2 == 0 ? SystemA : SystemB;
    }

    private static string SplitPatch(EffectiveModel model)
    {
        var items = new JsonObject();
        foreach (string catalog in (string[])["diagnosis", "procedure", "edProcedure", "icuProcedure"])
        {
            var patch = new JsonObject();
            foreach (string code in model.Model.Items.CodedCatalogs().Single(entry => entry.Name == catalog).Catalog.Keys)
            {
                patch[code] = new JsonObject { ["system"] = SystemOf(model, catalog, code) };
            }

            items[catalog] = patch;
        }

        return new JsonObject { ["items"] = items }.ToJsonString();
    }

    // A clean run of the model with its conditions and hospital procedures recoded: each code in its own system by code, one
    // record in MiscodedOneIn in the other system, and a few hospital diagnoses of distinct patients recoded to a thin code
    // in system B (a system of the catalog: no fallback) and a thin code in system C (no known code's: a fallback).
    private static Corpus BuildCorpus(EffectiveModel model)
    {
        InMemoryResourceWriter writer = EngineRuns.GenerateRun(model, Seed, 0, CorpusPatients);
        HashSet<string> thinB = [];
        HashSet<string> thinC = [];

        // Per kind and code: its records and, per system, its patients.
        Dictionary<ResourceKind, List<(string Code, string System, string Patient)>> coded = Recoded.ToDictionary(kind => kind, _ => new List<(string, string, string)>());
        List<CorpusRecord> records = [.. Records(writer, (kind, line, resource) =>
        {
            if (!Recoded.Contains(kind))
            {
                return;
            }

            string patient = (string)resource["subject"]!["reference"]!;
            string code = (string)resource["code"]!["coding"]![0]!["code"]!;
            string catalog = kind == ResourceKind.HospitalProcedure ? "procedure" : "diagnosis";
            string system = SystemOf(model, catalog, code);
            if (kind == ResourceKind.HospitalCondition && thinB.Count < ThinPatients && thinB.Add(patient))
            {
                (code, system) = (ThinInB, SystemB);
            }
            else if (kind == ResourceKind.HospitalCondition && thinB.Count == ThinPatients && !thinB.Contains(patient) && thinC.Count < ThinPatients && thinC.Add(patient))
            {
                (code, system) = (ThinInC, SystemC);
            }
            else if (StableHash.Mix(((ulong)kind << 32) | (uint)line) % MiscodedOneIn == 0)
            {
                system = system == SystemA ? SystemB : SystemA;
            }

            Recode(resource, code, system);
            coded[kind].Add((code, system, patient));
        })];

        // A code is known to the learner when the patients of its most common system reach the threshold; its other
        // systems' records are fallbacks. A thin code's record is a fallback only in a system no known code uses.
        Dictionary<ResourceKind, (long, long, long)> counts = [];
        Dictionary<string, HashSet<string>> known = new(StringComparer.Ordinal) { ["diagnosis"] = [], ["procedure"] = [] };
        foreach (ResourceKind kind in Recoded)
        {
            string catalog = kind == ResourceKind.HospitalProcedure ? "procedure" : "diagnosis";
            List<(string Code, string System, string Patient)> rows = coded[kind];
            Dictionary<string, string> dominant = [];
            foreach (IGrouping<string, (string Code, string System, string Patient)> code in rows.GroupBy(row => row.Code))
            {
                (string system, int patients) = code.GroupBy(row => row.System)
                    .Select(group => (group.Key, Patients: group.Select(row => row.Patient).Distinct().Count()))
                    .OrderByDescending(group => code.Count(row => row.System == group.Key)).First();
                if (patients >= Options.MinPatientsPerCell)
                {
                    dominant[code.Key] = system;
                    known[catalog].Add(code.Key);
                }
            }

            HashSet<string> catalogSystems = [.. dominant.Values];
            long hits = rows.Count(row => dominant.TryGetValue(row.Code, out string? system) ? row.System != system : !catalogSystems.Contains(row.System));
            long minority = rows.Count(row => row.System == SystemB);
            counts[kind] = (rows.Count, Math.Min(minority, rows.Count - minority), hits);
        }

        return new Corpus([.. records], counts, known.ToDictionary(entry => entry.Key, entry => (IReadOnlyCollection<string>)entry.Value, StringComparer.Ordinal));
    }

    private static void Recode(JsonObject resource, string code, string system)
    {
        JsonNode coding = resource["code"]!["coding"]![0]!;
        coding["code"] = code;
        coding["system"] = system;
    }

    // Every record of every kind as a corpus line, each edited first (with its 1-based line number in its kind).
    private static IEnumerable<CorpusRecord> Records(InMemoryResourceWriter writer, Action<ResourceKind, int, JsonObject> edit) =>
        ResourceKinds.All.SelectMany(info => writer.Get(info.Kind).Select((json, index) =>
        {
            JsonObject resource = JsonNode.Parse(json)!.AsObject();
            edit(info.Kind, index + 1, resource);
            return new CorpusRecord($"{info.PathSegment}.ndjson", index + 1, Encoding.UTF8.GetBytes(resource.ToJsonString()));
        }));

    private static JsonObject Learn(ModelLearner learner, IEnumerable<CorpusRecord> records)
    {
        foreach (CorpusRecord record in records)
        {
            learner.Observe(record);
        }

        return learner.Complete();
    }

    private sealed record Corpus(
        CorpusRecord[] Records,
        IReadOnlyDictionary<ResourceKind, (long Records, long Minority, long ExpectedHits)> Counts,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>> KnownCodes);
}
