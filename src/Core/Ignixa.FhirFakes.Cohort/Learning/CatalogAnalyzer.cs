// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Learns the coded catalogs of <c>items</c> for <see cref="ItemAnalyzer"/>, which owns the section: each catalog's codes
/// with their displays and pick weights, per-test culture positivity and specimen type, and per-antibiotic resistant and
/// intermediate shares. Not thread-safe.
/// </summary>
/// <remarks>
/// <para>Sources, keyed by the first coding with a code: <c>diagnosis</c> from hospital and ED conditions' <c>code</c>;
/// <c>procedure</c>, <c>edProcedure</c> and <c>icuProcedure</c> from their procedures' <c>code</c>;
/// <c>datetimeEvent</c> from ICU datetime observations' <c>code</c>; <c>homeMedication</c> from ED medication
/// statements' <c>medicationCodeableConcept</c>; <c>microTest</c> from cultures' <c>code</c>; <c>organism</c> from organism
/// observations' <c>valueCodeableConcept</c>; <c>antibiotic</c> from susceptibilities' <c>code</c>; <c>drug</c> from
/// the formulary picks (medication requests, ED dispenses, ICU administrations; hospital dispenses and administrations
/// follow their request and are not picks) by <c>medicationCodeableConcept</c> or the coded Medication their
/// <c>medicationReference</c> names. A record without a code counts in <c>support.items.uncodedRecords</c>.</para>
/// <para>Each entry is written whole or not at all, so the layer loads over any model: it needs its code to rest on
/// <see cref="LearnOptions.MinPatientsPerCell"/> patients and a whitelisted display (the most observed one resting on
/// that many), plus, for a test, a whitelisted specimen type and display (from the Specimen its culture references) and,
/// for an antibiotic, resistant and intermediate shares that are not suppressed. Anything short of that is one suppressed
/// cell. An entry's <c>system</c> is its code's dominant system (<see cref="TryLearnedSystem"/>), written when it is not the
/// catalog's standard one (<see cref="CatalogSystems"/>); a code whose systems are too thin to name one is a suppressed
/// cell too. Weights
/// are shares of the written entries' picks (rounded to <see cref="SectionCells.ShareDecimals"/>). Catalogs whose
/// codes never repeat within a parent (diagnoses per encounter, home medications per ED visit, organisms per culture,
/// antibiotics per organism) are weighted by <see cref="DistinctPickWeights"/>; a pick without its parent reference
/// counts in <c>unlinkedRecords</c> and only in frequencies.</para>
/// <para>A test's <c>positivity</c> is the share of its cultures that at least one organism is <c>derivedFrom</c>; an
/// antibiotic's <c>resistant</c> and <c>intermediate</c> are the shares of its R and I interpretations among R, I and S
/// (others count in <c>uninterpretedSusceptibilities</c>); each is a share cell suppressed as
/// <see cref="SectionCells.Share"/> says. Entries stay whole: a suppressed positivity is written as an explicit
/// <c>null</c> (the model's "use <c>chains.testToOrganism.share</c>"), and a suppressed resistant or intermediate share
/// withholds the antibiotic's entry, since a missing intermediate would read as 0. A culture counts as grown when any
/// organism observation is <c>derivedFrom</c> it, coded or not.</para>
/// <para>The formulary is learned all or nothing: the model keys compounds by an authored name a corpus does not
/// carry, so a pick resolving to an uncoded (compound) Medication leaves <c>drug</c> unlearned, with
/// <c>support.items.formulary.compoundPicks</c> counting such picks; a reference to a Medication the corpus lacks counts in
/// <c>unresolvedPicks</c>. Given a model's compounds, as for a verifier, a pick coding one inline (by its own code or,
/// without one, its text) counts as a compound's too, and <c>formulary.patients</c> gives, whether or not the formulary was
/// learned, the patients with a pick of each <c>drug</c> code and each <c>compound</c> by name, capped at
/// <see cref="LearnOptions.MinPatientsPerCell"/>.</para>
/// <para>Merged over a model, a learned catalog replaces the weights of its own codes only: a code the corpus lacks (or
/// that is suppressed) keeps the model's entry and weight, on the model's scale.</para>
/// <para>Memory: per catalog, and per test and antibiotic outcome tally, a set of distinct patients (for
/// <c>support.items.cells</c>); per code, capped patient counters and one entry per display and per system; per parent of a distinct-pick catalog, its
/// code indices; per culture, per Medication and per specimen, a hash and a few counts. Every result depends only on the
/// multiset of records.</para>
/// </remarks>
internal sealed class CatalogAnalyzer
{
    /// <summary>The <c>support.items</c> property counting each catalog's codes seen but not written.</summary>
    public const string WithheldCodesProperty = "withheldCodes";

    /// <summary>The <c>support.items</c> property on the formulary picks.</summary>
    public const string FormularyProperty = "formulary";

    /// <summary>The formulary property counting the picks of compounds, which keep the formulary from being learned.</summary>
    public const string CompoundPicksProperty = "compoundPicks";

    private const ulong LinkSeed = 0x6361_7461_6C6F_6773; // "catalogs"
    private const string EncounterType = "Encounter";
    private const string ObservationType = "Observation";
    private const string Resistant = "R";
    private const string Intermediate = "I";
    private const string Positive = "positive";
    private const string Negative = "negative";

    private readonly int _minPatients;
    private readonly string? _localCodeSystem;
    private readonly CodedTally _diagnosis;
    private readonly CodedTally _procedure;
    private readonly CodedTally _edProcedure;
    private readonly CodedTally _icuProcedure;
    private readonly CodedTally _datetimeEvent;
    private readonly CodedTally _homeMedication;
    private readonly CodedTally _microTest;
    private readonly CodedTally _organism;
    private readonly CodedTally _antibiotic;
    private readonly CodedTally _drug;

    private readonly Dictionary<ulong, Culture> _cultures = [];
    // Specimen types orders ties by code, then display, ordinally.
    private static readonly Comparer<(string Code, string Display)> SpecimenOrder = Comparer<(string Code, string Display)>.Create(
        (x, y) => string.CompareOrdinal(x.Code, y.Code) is var byCode and not 0 ? byCode : string.CompareOrdinal(x.Display, y.Display));

    private readonly Dictionary<ulong, (string Code, string Display)> _specimenTypes = [];
    private readonly HashSet<ulong> _culturesWithOrganisms = [];
    // Indexed by kind: whether the coded catalogs read it.
    private static readonly bool[] ReadsKind = Read(
    [
        ResourceKind.HospitalCondition, ResourceKind.EdCondition, ResourceKind.HospitalProcedure, ResourceKind.EdProcedure,
        ResourceKind.IcuProcedure, ResourceKind.IcuProcedureDatetimeObservation, ResourceKind.EdMedicationStatement,
        ResourceKind.MicrobiologyOrganismObservation, ResourceKind.MicrobiologySusceptibilityObservation,
        ResourceKind.MicrobiologyTestObservation, ResourceKind.MicrobiologySpecimen, ResourceKind.MedicationCatalogEntry,
        ResourceKind.CompoundMedication, ResourceKind.MedicationRequest, ResourceKind.EdMedicationDispense,
        ResourceKind.IcuMedicationAdministration,
    ]);

    private static readonly string[] SusceptibilityOutcomes = [Resistant, Intermediate, "S"];
    private static readonly string[] CultureOutcomes = [Positive, Negative];

    private readonly Dictionary<string, OutcomeTally> _interpretations = new(StringComparer.Ordinal);
    private readonly Dictionary<ulong, (string? Code, string? Display, string System)> _medications = [];
    private readonly Dictionary<ulong, (long Picks, PatientCounter Patients)> _medicationPicks = [];

    // The compounds a verifier looks for, or null; and for them, each uncoded Medication's ingredients and the patients with
    // a pick by the text of a compound without a code.
    private readonly IReadOnlyDictionary<string, CompoundSpec>? _compounds;
    private readonly Dictionary<ulong, ulong[]> _ingredients = [];
    private readonly Dictionary<string, (long Picks, PatientCounter Patients)> _textPicks = new(StringComparer.Ordinal);
    private long _unlinkedRecords;
    private long _uninterpretedSusceptibilities;

    /// <param name="options">The learner's hygiene policy.</param>
    /// <param name="localCodeSystem">The base model's local code system, where its engine writes code-system fallbacks:
    /// never a code's own system, so its codings are not tallied.</param>
    /// <param name="compounds">The compounds of the model a sample is verified against, by name; null to learn a corpus.</param>
    public CatalogAnalyzer(LearnOptions options, string? localCodeSystem = null, IReadOnlyDictionary<string, CompoundSpec>? compounds = null)
    {
        _minPatients = options.MinPatientsPerCell;
        _compounds = compounds;
        foreach (CompoundSpec compound in compounds?.Values.Where(compound => compound.Code is null) ?? [])
        {
            _textPicks[compound.Display] = (0, new PatientCounter(_minPatients));
        }

        _localCodeSystem = localCodeSystem;
        _diagnosis = new CodedTally(_minPatients, distinct: true);
        _procedure = new CodedTally(_minPatients, distinct: false);
        _edProcedure = new CodedTally(_minPatients, distinct: false);
        _icuProcedure = new CodedTally(_minPatients, distinct: false);
        _datetimeEvent = new CodedTally(_minPatients, distinct: false);
        _homeMedication = new CodedTally(_minPatients, distinct: true);
        _microTest = new CodedTally(_minPatients, distinct: false);
        _organism = new CodedTally(_minPatients, distinct: true);
        _antibiotic = new CodedTally(_minPatients, distinct: true);
        _drug = new CodedTally(_minPatients, distinct: false);
    }

    /// <summary>Records of the kinds read here without the code their catalog is keyed by.</summary>
    public long UncodedRecords { get; private set; }

    /// <summary>Observes one resource; returns whether its kind is one the coded catalogs read.</summary>
    public bool Observe(ResourceKind kind, JsonElement resource)
    {
        if (!ReadsKind[(int)kind])
        {
            return false;
        }

        ulong? patient = PatientKeys.TryGet(resource, out ulong key) ? key : null;
        switch (kind)
        {
            case ResourceKind.HospitalCondition or ResourceKind.EdCondition:
                Pick(_diagnosis, resource, "code", patient, Link(FhirReference.IdOf(resource, "encounter", EncounterType)));
                return true;
            case ResourceKind.HospitalProcedure:
                Pick(_procedure, resource, "code", patient, parent: null);
                return true;
            case ResourceKind.EdProcedure:
                Pick(_edProcedure, resource, "code", patient, parent: null);
                return true;
            case ResourceKind.IcuProcedure:
                Pick(_icuProcedure, resource, "code", patient, parent: null);
                return true;
            case ResourceKind.IcuProcedureDatetimeObservation:
                Pick(_datetimeEvent, resource, "code", patient, parent: null);
                return true;
            case ResourceKind.EdMedicationStatement:
                Pick(_homeMedication, resource, "medicationCodeableConcept", patient, Link(FhirReference.IdOf(resource, "context", EncounterType)));
                return true;
            case ResourceKind.MicrobiologyOrganismObservation:
                // The culture grew something whether or not the organism is coded, so positivity counts it either way.
                ulong? culture = Link(FhirReference.FirstIdOf(resource, "derivedFrom", ObservationType));
                if (culture is { } grown)
                {
                    _culturesWithOrganisms.Add(grown);
                }

                Pick(_organism, resource, "valueCodeableConcept", patient, culture);
                return true;
            case ResourceKind.MicrobiologySusceptibilityObservation:
                ObserveSusceptibility(resource, patient);
                return true;
            case ResourceKind.MicrobiologyTestObservation:
                ObserveCulture(resource, patient);
                return true;
            case ResourceKind.MicrobiologySpecimen:
                if (Link(FhirReference.StringProperty(resource, "id")) is { } specimen && FhirCoding.TryFirst(resource, "type", out string type, out string? typeDisplay) && typeDisplay is not null)
                {
                    _specimenTypes[specimen] = (type, typeDisplay);
                }

                return true;
            case ResourceKind.MedicationCatalogEntry or ResourceKind.CompoundMedication:
                if (Link(FhirReference.StringProperty(resource, "id")) is { } medication)
                {
                    bool coded = FhirCoding.TryFirst(resource, "code", out string drug, out string? drugDisplay, out string drugSystem);
                    _medications[medication] = coded ? (drug, drugDisplay, drugSystem) : (null, null, string.Empty);
                    if (!coded && _compounds is not null)
                    {
                        _ingredients[medication] = IngredientsOf(resource);
                    }
                }

                return true;
            default:
                ObserveFormularyPick(resource, patient);
                return true;
        }
    }

    /// <summary>
    /// Gets the system a learned entry names from its code's <paramref name="systems"/> (the local code system never
    /// tallied): <see langword="null"/> when the code's codings name none or its dominant system (the whitelisted one most
    /// of them use, ordinal on a tie) is absent or <paramref name="standard"/>; false when no system is whitelisted or the
    /// dominant one is not an absolute URI, so the entry is a suppressed cell.
    /// </summary>
    public static bool TryLearnedSystem(TextTally<string> systems, string standard, out string? system)
    {
        system = null;
        if (systems.Count == 0)
        {
            return true;
        }

        if (!systems.TryBest(out string? dominant) || (dominant.Length > 0 && !ModelValidator.IsAbsoluteUri(dominant)))
        {
            return false;
        }

        system = dominant.Length == 0 || dominant == standard ? null : dominant;
        return true;
    }

    /// <summary>
    /// Writes each catalog with an entry to <paramref name="items"/>, counts suppressed cells in
    /// <paramref name="cells"/>, records what every written catalog, positivity and resistance share rests on in
    /// <paramref name="cellSupport"/>, and writes this part's support counters to <paramref name="support"/>.
    /// </summary>
    public void Complete(JsonObject items, SectionCells cells, CellSupport cellSupport, JsonObject support)
    {
        var withheldCodes = new JsonObject();
        Write(items, withheldCodes, "diagnosis", _diagnosis, cells, cellSupport);
        Write(items, withheldCodes, "procedure", _procedure, cells, cellSupport);
        Write(items, withheldCodes, "edProcedure", _edProcedure, cells, cellSupport);
        Write(items, withheldCodes, "icuProcedure", _icuProcedure, cells, cellSupport);
        Write(items, withheldCodes, "datetimeEvent", _datetimeEvent, cells, cellSupport);
        Write(items, withheldCodes, "homeMedication", _homeMedication, cells, cellSupport);
        Write(items, withheldCodes, "organism", _organism, cells, cellSupport);
        WriteMicroTests(items, withheldCodes, cells, cellSupport);
        Write(items, withheldCodes, "antibiotic", _antibiotic, cells, cellSupport, (code, entry) => Resistance(cells, cellSupport, code, entry));
        (long compoundPicks, long unresolvedPicks) = ResolveFormulary();
        bool formularyLearned = compoundPicks == 0 && Write(items, withheldCodes, "drug", _drug, cells, cellSupport);

        support[WithheldCodesProperty] = withheldCodes;
        support["unlinkedRecords"] = _unlinkedRecords + _diagnosis.Unlinked + _homeMedication.Unlinked + _organism.Unlinked + _antibiotic.Unlinked;
        support["uninterpretedSusceptibilities"] = _uninterpretedSusceptibilities;
        support[FormularyProperty] = new JsonObject
        {
            ["learned"] = formularyLearned,
            [CompoundPicksProperty] = compoundPicks,
            ["unresolvedPicks"] = unresolvedPicks,
        };
        if (_compounds is not null)
        {
            support[FormularyProperty]![SectionSupport.PatientsProperty] = FormularyPatients(_compounds);
        }
    }

    private static bool[] Read(ResourceKind[] kinds)
    {
        var read = new bool[ResourceKinds.All.Count];
        foreach (ResourceKind kind in kinds)
        {
            read[(int)kind] = true;
        }

        return read;
    }

    private static ulong? Link(string? id) => id is { Length: > 0 } ? StableHash.Hash64(id, LinkSeed) : null;

    // Writes items[name] with the entries that pass, recording the catalog's patients, the picks of its entries and the
    // codes left out; returns whether any passed.
    private static bool Write(JsonObject items, JsonObject withheldCodes, string name, CodedTally tally, SectionCells cells, CellSupport cellSupport, Func<string, JsonObject, bool>? complete = null)
    {
        (string[] codes, double[] shares) = tally.Shares();
        var entries = new List<(string Code, double Share, JsonObject Entry)>();
        for (int i = 0; i < codes.Length; i++)
        {
            CodeTally code = tally[codes[i]];
            if (!cells.Admit(code.Patients.Count))
            {
                continue;
            }

            // A code, display or system the model would refuse is left out as any other that cannot be named.
            if (!ModelValidator.IsCode(codes[i]) || !code.Displays.TryBest(out string? display, ModelValidator.IsText) || !TryLearnedSystem(code.Systems, CatalogSystems.StandardOf(name), out string? system))
            {
                cells.Suppress();
                continue;
            }

            var entry = new JsonObject { ["display"] = display };
            if (system is not null)
            {
                entry["system"] = system;
            }

            if (complete is null || complete(codes[i], entry))
            {
                entries.Add((codes[i], shares[i], entry));
            }
        }

        // Summed in ordinal code order, so the bits never depend on record order.
        double total = 0;
        foreach ((_, double share, _) in entries)
        {
            total += share;
        }

        withheldCodes[name] = codes.Length - entries.Count;
        if (!(total > 0))
        {
            return false;
        }

        var catalog = new JsonObject();
        long picks = 0;
        foreach ((string code, double share, JsonObject entry) in entries)
        {
            entry["weight"] = SectionCells.Round(share / total, SectionCells.ShareDecimals);
            catalog[code] = entry;
            picks += tally[code].Observations;
        }

        items[name] = catalog;
        cellSupport.Add(CellSupport.PathOf("items", name), tally.Patients.Count, picks);
        return true;
    }

    private void Pick(CodedTally tally, JsonElement resource, string property, ulong? patient, ulong? parent)
    {
        if (!FhirCoding.TryFirst(resource, property, out string code, out string? display, out string system))
        {
            UncodedRecords++;
            return;
        }

        tally.Observe(code, display, Tallied(system), patient, parent);
    }

    // The system a code's tally counts: none for the local code system, whose codings are fallbacks, not the code's own.
    private string? Tallied(string system) => string.Equals(system, _localCodeSystem, StringComparison.Ordinal) ? null : system;

    private void ObserveSusceptibility(JsonElement resource, ulong? patient)
    {
        if (!FhirCoding.TryFirst(resource, "code", out string code, out string? display, out string system))
        {
            UncodedRecords++;
            return;
        }

        _antibiotic.Observe(code, display, Tallied(system), patient, Link(FhirReference.FirstIdOf(resource, "derivedFrom", ObservationType)));
        string? result = resource.TryGetProperty("interpretation", out JsonElement interpretations)
            && interpretations.ValueKind == JsonValueKind.Array && interpretations.GetArrayLength() > 0
            && FhirCoding.TryFirstOf(interpretations[0], out string value, out _)
                ? value
                : null;
        if (result is null || !SusceptibilityOutcomes.Contains(result, StringComparer.Ordinal))
        {
            _uninterpretedSusceptibilities++;
            return;
        }

        if (!_interpretations.TryGetValue(code, out OutcomeTally? counts))
        {
            counts = new OutcomeTally(_minPatients, SusceptibilityOutcomes);
            _interpretations.Add(code, counts);
        }

        counts.Observe(result, patient);
    }

    private void ObserveCulture(JsonElement resource, ulong? patient)
    {
        if (!FhirCoding.TryFirst(resource, "code", out string code, out string? display, out string system))
        {
            UncodedRecords++;
            return;
        }

        _microTest.Observe(code, display, Tallied(system), patient, parent: null);
        if (Link(FhirReference.StringProperty(resource, "id")) is not { } culture)
        {
            _unlinkedRecords++;
            return;
        }

        _cultures[culture] = new Culture(code, patient, Link(FhirReference.IdOf(resource, "specimen", "Specimen")));
    }

    private void ObserveFormularyPick(JsonElement resource, ulong? patient)
    {
        if (FhirCoding.TryFirst(resource, "medicationCodeableConcept", out string code, out string? display, out string system))
        {
            _drug.Observe(code, display, Tallied(system), patient, parent: null);
            return;
        }

        if (Link(FhirReference.IdOf(resource, "medicationReference", "Medication")) is not { } medication)
        {
            UncodedRecords++;
            if (_textPicks.Count > 0 && resource.TryGetProperty("medicationCodeableConcept", out JsonElement concept) && concept.ValueKind == JsonValueKind.Object
                && FhirReference.StringProperty(concept, "text") is { } text && _textPicks.TryGetValue(text, out (long Picks, PatientCounter Patients) named))
            {
                _textPicks[text] = (named.Picks + 1, named.Patients);
                if (patient is { } holder)
                {
                    named.Patients.Add(holder);
                }
            }

            return;
        }

        (long picks, PatientCounter patients) = _medicationPicks.TryGetValue(medication, out (long, PatientCounter) entry)
            ? entry
            : (0, new PatientCounter(_minPatients));
        if (patient is { } key)
        {
            patients.Add(key);
            _drug.Patients.Add(key);
        }

        _medicationPicks[medication] = (picks + 1, patients);
    }

    private static ulong[] IngredientsOf(JsonElement medication) =>
        medication.TryGetProperty("ingredient", out JsonElement ingredients) && ingredients.ValueKind == JsonValueKind.Array
            ? [.. ingredients.EnumerateArray().Where(ingredient => ingredient.ValueKind == JsonValueKind.Object)
                .Select(ingredient => Link(FhirReference.IdOf(ingredient, "itemReference", "Medication"))).OfType<ulong>()]
            : [];

    // The capped patients with a pick of each drug code and of each of the compounds, after ResolveFormulary.
    private JsonObject FormularyPatients(IReadOnlyDictionary<string, CompoundSpec> compounds)
    {
        // By ingredient codes, as the model tells its compounds apart: the patients with a pick of such a Medication.
        var byIngredients = new Dictionary<string, PatientCounter>(StringComparer.Ordinal);
        foreach ((ulong medication, ulong[] ingredients) in _ingredients)
        {
            if (_medicationPicks.TryGetValue(medication, out (long Picks, PatientCounter Patients) entry))
            {
                string key = CompoundSpec.SetKey(ingredients.Select(ingredient => _medications.GetValueOrDefault(ingredient).Code ?? string.Empty));
                Counter(byIngredients, key).UnionWith(entry.Patients);
            }
        }

        var drugPatients = new JsonObject(_drug.Codes.Select(code => KeyValuePair.Create(code, (JsonNode?)_drug[code].Patients.Count)));
        var compoundPatients = new JsonObject();
        foreach ((string name, CompoundSpec compound) in compounds)
        {
            var patients = new PatientCounter(_minPatients);
            patients.UnionWith(Counter(byIngredients, compound.IngredientSetKey));
            if (compound.Code is null)
            {
                patients.UnionWith(_textPicks[compound.Display].Patients);
            }
            else if (_drug.Codes.Contains(compound.Code))
            {
                patients.UnionWith(_drug[compound.Code].Patients);
            }

            compoundPatients[name] = patients.Count;
        }

        return new JsonObject { ["drug"] = drugPatients, ["compound"] = compoundPatients };

        PatientCounter Counter(Dictionary<string, PatientCounter> counters, string key)
        {
            if (!counters.TryGetValue(key, out PatientCounter? counter))
            {
                counter = new PatientCounter(_minPatients);
                counters.Add(key, counter);
            }

            return counter;
        }
    }

    // Folds the picks of coded Medications into the drug tally; returns the picks of compounds and of unknown Medications.
    private (long CompoundPicks, long UnresolvedPicks) ResolveFormulary()
    {
        long compounds = _textPicks.Values.Sum(text => text.Picks)
            + (_compounds?.Values.Where(compound => compound.Code is not null && _drug.Codes.Contains(compound.Code)).Sum(compound => _drug[compound.Code!].Observations) ?? 0);
        long unresolved = 0;
        foreach ((ulong medication, (long picks, PatientCounter patients)) in _medicationPicks)
        {
            if (!_medications.TryGetValue(medication, out (string? Code, string? Display, string System) drug))
            {
                unresolved += picks;
            }
            else if (drug.Code is null)
            {
                compounds += picks;
            }
            else
            {
                _drug.Add(drug.Code, drug.Display, Tallied(drug.System), picks, patients);
            }
        }

        return (compounds, unresolved);
    }

    private void WriteMicroTests(JsonObject items, JsonObject withheldCodes, SectionCells cells, CellSupport cellSupport)
    {
        // Per test code: its cultures' specimen types, and its positivity counts.
        Dictionary<string, (TextTally<(string Code, string Display)> Specimens, OutcomeTally Positivity)> tests = new(StringComparer.Ordinal);
        foreach ((ulong id, Culture culture) in _cultures)
        {
            if (!tests.TryGetValue(culture.Code, out (TextTally<(string Code, string Display)> Specimens, OutcomeTally Positivity) test))
            {
                test = (new TextTally<(string Code, string Display)>(_minPatients, SpecimenOrder), new OutcomeTally(_minPatients, CultureOutcomes));
                tests.Add(culture.Code, test);
            }

            if (culture.Specimen is { } specimen && _specimenTypes.TryGetValue(specimen, out (string Code, string Display) type))
            {
                test.Specimens.Add(type, culture.Patient);
            }

            test.Positivity.Observe(_culturesWithOrganisms.Contains(id) ? Positive : Negative, culture.Patient);
        }

        Write(items, withheldCodes, "microTest", _microTest, cells, cellSupport, (code, entry) =>
        {
            if (!tests.TryGetValue(code, out (TextTally<(string Code, string Display)> Specimens, OutcomeTally Positivity) test)
                || !test.Specimens.TryBest(out (string Code, string Display) specimen, type => ModelValidator.IsCode(type.Code) && ModelValidator.IsText(type.Display)))
            {
                cells.Suppress();
                return false;
            }

            entry["specimenType"] = specimen.Code;
            entry["specimenDisplay"] = specimen.Display;

            // A suppressed positivity is written as null (the test then follows chains.testToOrganism.share), so the
            // entry still replaces the model's whole.
            entry["positivity"] = test.Positivity.Share(cells, Positive, _microTest[code].Patients.Count);
            if (entry["positivity"] is not null)
            {
                cellSupport.Add(CellSupport.PathOf("items", "microTest", code, "positivity"), test.Positivity.Patients, test.Positivity.Trials);
            }

            return true;
        });
    }

    private bool Resistance(SectionCells cells, CellSupport cellSupport, string code, JsonObject entry)
    {
        int patients = _antibiotic[code].Patients.Count;
        if (!_interpretations.TryGetValue(code, out OutcomeTally? counts) || counts.Share(cells, Resistant, patients) is not { } resistant)
        {
            return false;
        }

        // Intermediate has no "not learned" value (null would mean 0), so a suppressed one withholds the whole entry.
        if (counts.Share(cells, Intermediate, patients) is not { } intermediate)
        {
            return false;
        }

        entry["resistant"] = resistant;
        entry["intermediate"] = intermediate;
        cellSupport.Add(CellSupport.PathOf("items", "antibiotic", code, "resistant"), counts.Patients, counts.Trials);
        cellSupport.Add(CellSupport.PathOf("items", "antibiotic", code, "intermediate"), counts.Patients, counts.Trials);
        return true;
    }

    private readonly record struct Culture(string Code, ulong? Patient, ulong? Specimen);

    // Trials of a closed set of outcomes: per outcome its count, the patients with it and the patients with another one.
    private sealed class OutcomeTally
    {
        private readonly string[] _outcomes;
        private readonly long[] _counts;
        private readonly PatientCounter[] _with;
        private readonly PatientCounter[] _without;
        private readonly HashSet<ulong> _patients = [];
        private long _trials;

        public OutcomeTally(int minPatients, string[] outcomes)
        {
            _outcomes = outcomes;
            _counts = new long[outcomes.Length];
            _with = [.. outcomes.Select(_ => new PatientCounter(minPatients))];
            _without = [.. outcomes.Select(_ => new PatientCounter(minPatients))];
        }

        // The trials and their distinct patients.
        public long Trials => _trials;

        public int Patients => _patients.Count;

        public void Observe(string outcome, ulong? patient)
        {
            _trials++;
            if (patient is { } trialPatient)
            {
                _patients.Add(trialPatient);
            }

            for (int i = 0; i < _outcomes.Length; i++)
            {
                bool hit = _outcomes[i] == outcome;
                _counts[i] += hit ? 1 : 0;
                if (patient is { } key)
                {
                    (hit ? _with[i] : _without[i]).Add(key);
                }
            }
        }

        // The outcome's share of the trials, suppressed as SectionCells.ShareValue says.
        public double? Share(SectionCells cells, string outcome, int patients)
        {
            int i = Array.IndexOf(_outcomes, outcome);
            return cells.ShareValue(_counts[i], _trials, patients, _with[i].Count, _without[i].Count);
        }
    }

    // One code's picks: observations, capped patients, displays and systems (the empty string for a coding without one).
    private sealed class CodeTally(int minPatients)
    {
        public long Observations { get; set; }

        public PatientCounter Patients { get; } = new(minPatients);

        public TextTally<string> Displays { get; } = new(minPatients, StringComparer.Ordinal);

        public TextTally<string> Systems { get; } = new(minPatients, StringComparer.Ordinal);
    }

    // One catalog's codes and, when its codes never repeat within a parent, each parent's distinct codes.
    private sealed class CodedTally(int minPatients, bool distinct)
    {
        private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
        private readonly List<string> _codes = [];
        private readonly List<CodeTally> _tallies = [];
        private readonly Dictionary<ulong, List<int>> _sets = [];

        public long Unlinked { get; private set; }

        // The catalog's distinct patients, every code's together.
        public HashSet<ulong> Patients { get; } = [];

        public IReadOnlyCollection<string> Codes => _index.Keys;

        public CodeTally this[string code] => _tallies[_index[code]];

        public void Observe(string code, string? display, string? system, ulong? patient, ulong? parent)
        {
            int index = IndexOf(code);
            CodeTally tally = _tallies[index];
            tally.Observations++;
            if (patient is { } key)
            {
                tally.Patients.Add(key);
                Patients.Add(key);
            }

            if (display is not null)
            {
                tally.Displays.Add(display, patient);
            }

            if (system is not null)
            {
                tally.Systems.Add(system, patient);
            }

            if (!distinct)
            {
                return;
            }

            if (parent is not { } link)
            {
                Unlinked++;
                return;
            }

            if (!_sets.TryGetValue(link, out List<int>? set))
            {
                set = [];
                _sets.Add(link, set);
            }

            if (!set.Contains(index))
            {
                set.Add(index);
            }
        }

        public void Add(string code, string? display, string? system, long observations, PatientCounter patients)
        {
            CodeTally tally = _tallies[IndexOf(code)];
            tally.Observations += observations;
            tally.Patients.UnionWith(patients);
            if (display is not null)
            {
                tally.Displays.Add(display, observations, patients);
            }

            if (system is not null)
            {
                tally.Systems.Add(system, observations, patients);
            }
        }

        // The codes in ordinal order with their estimated pick shares.
        public (string[] Codes, double[] Shares) Shares()
        {
            string[] codes = [.. _codes.Order(StringComparer.Ordinal)];
            if (!distinct)
            {
                long total = _tallies.Sum(tally => tally.Observations);
                return (codes, [.. codes.Select(code => (double)this[code].Observations / total)]);
            }

            var rank = new int[_codes.Count];
            for (int r = 0; r < codes.Length; r++)
            {
                rank[_index[codes[r]]] = r;
            }

            return (codes, DistinctPickWeights.Estimate(codes.Length, _sets.Values.Select(set => (IReadOnlyCollection<int>)[.. set.Select(index => rank[index])])));
        }

        private int IndexOf(string code)
        {
            if (!_index.TryGetValue(code, out int index))
            {
                index = _codes.Count;
                _index.Add(code, index);
                _codes.Add(code);
                _tallies.Add(new CodeTally(minPatients));
            }

            return index;
        }
    }
}
