// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Learns <c>volumes.&lt;group&gt;.counts.&lt;bin&gt;</c>: for each group of <see cref="VolumeGroupDefinition.All"/>,
/// the distribution of its events per encounter of its <see cref="VolumeGroupDefinition.Scope"/> (hospital stay, ED
/// visit or ICU stay, from the <see cref="StayCensus"/>), in the LOS bin the engine draws that encounter's count from:
/// the stay's for hospital stays and the ED visits leading to them, the ICU stay's own duration for ICU stays. Every
/// such encounter contributes, those without an event as 0. Bins are <see cref="StayCensus.LosBins"/>. Not thread-safe.
/// </summary>
/// <remarks>
/// <para>An event is a resource of the group's <see cref="VolumeGroupDefinition.Kind"/> attributed to the encounter its
/// <c>encounter</c> (else <c>context</c>) reference names, counted by the group's <see cref="VolumeUnit"/>: each resource;
/// each distinct specimen the resources reference (lab draws, cultures); or, for rounds that chart every catalog item
/// once, the resources of the encounter's most-charted code. A record without the reference, or without the specimen or
/// coded <c>code</c> its unit needs, counts in <c>support.volumes.unattributedRecords</c>; an event on an encounter that
/// is not a timed encounter of the group's scope counts in <c>unmatchedEvents</c>; encounters whose bin is unknown
/// (an untimed period) contribute nothing and count in <c>unbinnedEncounters</c>.</para>
/// <para>Each (group, bin) is one cell resting on the distinct patients of its encounters, suppressed too when some of them
/// but too few have an event. A group is learned all or
/// nothing: learned counts are the events as observed, so a learned group writes every bin and <c>density: 1</c>, and
/// merged over any model is drawn as learned. When any bin is suppressed or rests on no patient, the group writes
/// nothing, so the base model's counts and density stay together (a learned bin beside a base bin would scale that one
/// by the wrong density); every bin of it resting on a patient counts as a suppressed cell and the group is listed in
/// <c>support.volumes.suppressedGroups</c>. A group none of whose records was observed is not learned either (a corpus
/// without the kind says nothing about its volume) and is listed in <c>groupsWithoutRecords</c>.
/// <c>maxResourcesPerPatient</c> is not learned. <c>support.volumes.encounters</c> counts the binned encounters of each
/// scope per bin (<see cref="EncountersProperty"/>, <see cref="ScopeName"/>), whatever any group learned, so verification
/// can judge a group the sample shows none of when every group of its scope is suppressed.</para>
/// <para>Memory: per event, one dictionary entry keyed by 64-bit hashes (about 24 to 40 bytes): per encounter for
/// resources, per (encounter, specimen) for specimens, per (encounter, code) for rounds. A repeated record counts again,
/// except as a specimen already counted. Every result depends only on the multiset of records.</para>
/// </remarks>
internal sealed class VolumeAnalyzer(StayCensus census) : IModelSectionAnalyzer
{
    private const int CountDecimals = 2;
    private const string EncounterType = "Encounter";
    private const string SpecimenType = "Specimen";
    private const ulong EventSeed = 0x766F_6C75_6D65_7321; // "volumes!"

    private const string Note =
        "Counts are the events observed per encounter, so a learned group has density 1. A group is learned only when every "
        + "bin passes suppression; otherwise it is listed in suppressedGroups and the base model's counts and density apply. "
        + "The engine never repeats a code within an encounter for conditions and home-medication statements, so their learned "
        + "counts are capped at the generating catalog's size.";

    // The index in VolumeGroupDefinition.All of the group each kind carries events of, -1 for none.
    private static readonly int[] GroupOfKind = BuildGroupOfKind();

    private readonly SectionSupport _support = new();
    private readonly GroupTally[] _tallies = [.. VolumeGroupDefinition.All.Select(group => new GroupTally(group.Unit))];
    private long _unattributedRecords;

    /// <summary>The <c>support.volumes</c> property holding the binned encounters per scope and bin.</summary>
    public const string EncountersProperty = "encounters";

    public string Section => "volumes";

    /// <summary>The JSON name of <paramref name="scope"/> under <see cref="EncountersProperty"/>.</summary>
    public static string ScopeName(VolumeScope scope) => scope switch
    {
        VolumeScope.HospitalStay => "hospitalStay",
        VolumeScope.EdVisit => "edVisit",
        _ => "icuStay",
    };

    public void Observe(ResourceKind kind, JsonElement resource)
    {
        int group = GroupOfKind[(int)kind];
        if (group < 0)
        {
            return;
        }

        _support.Count(resource);
        GroupTally tally = _tallies[group];
        tally.Records++;
        string? encounter = FhirReference.IdOf(resource, "encounter", EncounterType) ?? FhirReference.IdOf(resource, "context", EncounterType);
        if (encounter is not { Length: > 0 } || !tally.Observe(StayCensus.EncounterKey(encounter), resource))
        {
            _unattributedRecords++;
        }
    }

    public void Complete(JsonObject modelOut, LearnOptions options)
    {
        Dictionary<VolumeScope, List<Encounter>> encounters = Encounters();
        long unmatchedEvents = 0;
        long suppressedCells = 0;
        var section = new JsonObject();
        var withoutRecords = new JsonArray();
        var suppressedGroups = new JsonArray();
        var cellSupport = new CellSupport();
        for (int i = 0; i < _tallies.Length; i++)
        {
            VolumeGroupDefinition definition = VolumeGroupDefinition.All[i];
            GroupTally tally = _tallies[i];
            if (tally.Records == 0)
            {
                withoutRecords.Add(definition.Name);
                continue;
            }

            Dictionary<ulong, int> events = tally.Events();
            var cells = new SectionCells(options);
            var bins = StayCensus.LosBins.Keys.ToDictionary(bin => bin, _ => (Values: cells.NewSketch(), Patients: new HashSet<ulong>()), StringComparer.Ordinal);
            long matched = 0;
            foreach (Encounter encounter in encounters[definition.Scope])
            {
                if (encounter.Bin is not { } bin)
                {
                    continue;
                }

                int count = events.GetValueOrDefault(encounter.Key);
                matched += count;
                bins[bin].Values.Add(count, encounter.Patient);
                bins[bin].Patients.Add(encounter.Patient);
            }

            unmatchedEvents += events.Values.Sum(count => (long)count) - matched;
            foreach (string bin in StayCensus.LosBins.Keys)
            {
                cells.Quantiles(bin, bins[bin].Values, bins[bin].Patients.Count, CountDecimals, least: 0);
            }

            if (cells.Section.Count == StayCensus.LosBins.Count)
            {
                section[definition.Name] = new JsonObject { ["density"] = 1, ["counts"] = cells.Section };

                // Each encounter of the scope is one value of its bin.
                foreach ((string bin, (QuantileSketch values, HashSet<ulong> patients)) in bins)
                {
                    cellSupport.Add(CellSupport.PathOf(Section, definition.Name, "counts", bin), patients.Count, values.Count);
                }
            }
            else
            {
                // The group has records but is withheld: the bins that passed go with the rest, so every bin resting on a
                // patient is a suppressed cell.
                suppressedCells += bins.Values.Count(bin => bin.Patients.Count > 0);
                suppressedGroups.Add(definition.Name);
            }
        }

        if (section.Count > 0)
        {
            modelOut[Section] = section;
        }

        _support.Write(modelOut, Section, suppressedCells);
        cellSupport.Write(modelOut, Section);
        JsonNode support = modelOut[SectionSupport.SupportProperty]![Section]!;
        support["unattributedRecords"] = _unattributedRecords;
        support["unmatchedEvents"] = unmatchedEvents;
        support["unbinnedEncounters"] = encounters.Values.Sum(scope => scope.LongCount(encounter => encounter.Bin is null));
        support["groupsWithoutRecords"] = withoutRecords;
        support["suppressedGroups"] = suppressedGroups;
        support[EncountersProperty] = EncountersPerBin(encounters);
        support["note"] = Note;
    }

    private static JsonObject EncountersPerBin(Dictionary<VolumeScope, List<Encounter>> encounters)
    {
        var scopes = new JsonObject();
        foreach (VolumeScope scope in (VolumeScope[])[VolumeScope.HospitalStay, VolumeScope.EdVisit, VolumeScope.IcuStay])
        {
            var bins = new JsonObject();
            foreach (string bin in StayCensus.LosBins.Keys)
            {
                bins[bin] = encounters[scope].LongCount(encounter => encounter.Bin == bin);
            }

            scopes[ScopeName(scope)] = bins;
        }

        return scopes;
    }

    private static int[] BuildGroupOfKind()
    {
        int[] groups = [.. Enumerable.Repeat(-1, ResourceKinds.All.Count)];
        for (int i = 0; i < VolumeGroupDefinition.All.Count; i++)
        {
            groups[(int)VolumeGroupDefinition.All[i].Kind] = i;
        }

        return groups;
    }

    // The first coding of code with a string code, as a hash of its system and code.
    private static ulong? CodeOf(JsonElement resource)
    {
        if (!resource.TryGetProperty("code", out JsonElement concept) || concept.ValueKind != JsonValueKind.Object
            || !concept.TryGetProperty("coding", out JsonElement codings) || codings.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (JsonElement coding in codings.EnumerateArray())
        {
            if (coding.ValueKind == JsonValueKind.Object && FhirReference.StringProperty(coding, "code") is { } code)
            {
                return StableHash.Hash64($"{FhirReference.StringProperty(coding, "system")}|{code}", EventSeed);
            }
        }

        return null;
    }

    // Every encounter of each scope with the bin its count is drawn from; null when its length is unknown.
    private Dictionary<VolumeScope, List<Encounter>> Encounters()
    {
        var binner = new LosBinner(StayCensus.LosBins);
        Dictionary<ulong, string?> stayBins = [];
        Dictionary<VolumeScope, List<Encounter>> encounters = new()
        {
            [VolumeScope.HospitalStay] = [],
            [VolumeScope.EdVisit] = [],
            [VolumeScope.IcuStay] = [],
        };
        foreach (ReadOnlyMemory<CensusStay> stays in census.Patients)
        {
            foreach (CensusStay stay in stays.Span)
            {
                string? bin = stay.HospitalTimed ? binner.Bin(stay.LosDays) : null;
                stayBins[stay.Encounter] = bin;
                encounters[VolumeScope.HospitalStay].Add(new Encounter(stay.Encounter, stay.Patient, bin));
            }
        }

        foreach (CensusSegment segment in census.Segments)
        {
            if (segment.Kind == ResourceKind.EdEncounter)
            {
                encounters[VolumeScope.EdVisit].Add(new Encounter(segment.Encounter, segment.Patient, stayBins[segment.Stay]));
            }
            else
            {
                encounters[VolumeScope.IcuStay].Add(new Encounter(segment.Encounter, segment.Patient, segment.Timed ? binner.Bin(segment.Days) : null));
            }
        }

        return encounters;
    }

    private readonly record struct Encounter(ulong Key, ulong Patient, string? Bin);

    // One group's events, keyed as its unit counts them.
    private sealed class GroupTally(VolumeUnit unit)
    {
        private readonly Dictionary<ulong, int> _resources = [];
        private readonly HashSet<(ulong Encounter, ulong Specimen)> _specimens = [];
        private readonly Dictionary<(ulong Encounter, ulong Code), int> _codes = [];

        public long Records { get; set; }

        // False when the resource lacks what its unit is keyed by.
        public bool Observe(ulong encounter, JsonElement resource)
        {
            switch (unit)
            {
                case VolumeUnit.Resource:
                    _resources[encounter] = _resources.GetValueOrDefault(encounter) + 1;
                    return true;
                case VolumeUnit.Specimen:
                    if (FhirReference.IdOf(resource, "specimen", SpecimenType) is not { Length: > 0 } specimen)
                    {
                        return false;
                    }

                    _specimens.Add((encounter, StableHash.Hash64(specimen, EventSeed)));
                    return true;
                default:
                    if (CodeOf(resource) is not { } code)
                    {
                        return false;
                    }

                    (ulong, ulong) key = (encounter, code);
                    _codes[key] = _codes.GetValueOrDefault(key) + 1;
                    return true;
            }
        }

        // Events per encounter.
        public Dictionary<ulong, int> Events()
        {
            switch (unit)
            {
                case VolumeUnit.Resource:
                    return _resources;
                case VolumeUnit.Specimen:
                    Dictionary<ulong, int> draws = [];
                    foreach ((ulong encounter, _) in _specimens)
                    {
                        draws[encounter] = draws.GetValueOrDefault(encounter) + 1;
                    }

                    return draws;
                default:
                    Dictionary<ulong, int> rounds = [];
                    foreach (((ulong encounter, _), int count) in _codes)
                    {
                        rounds[encounter] = Math.Max(rounds.GetValueOrDefault(encounter), count);
                    }

                    return rounds;
            }
        }
    }
}
