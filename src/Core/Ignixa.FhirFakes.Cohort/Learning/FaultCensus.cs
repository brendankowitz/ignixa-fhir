// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Providers;
using Ignixa.FhirFakes.DataQuality;
using Ignixa.FhirFakes.Determinism;
using Ignixa.FhirFakes.Terminology;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Finds the catalogued faults (<see cref="FaultCatalogue"/>) in a corpus from how each shows in a resource's bytes, and
/// counts what looks messy but no catalogued fault explains. The learner feeds it every resolved record before any
/// analyzer and withholds the exact copies it finds from them; the value analyzers ask it, once every record is seen,
/// which readings are implausible (<see cref="PlausibleBound"/>); <see cref="MessinessAnalyzer"/> writes its counts.
/// Detection reads catalogue semantics only, never a corpus-specific string. Every count, and so every rate, depends only
/// on the multiset of records. Not thread-safe.
/// </summary>
/// <remarks>
/// <para>A fault is counted on a kind's examined records that could show it (its <em>trials</em>), so its rate is the
/// probability the engine injects it with: where two faults compete for one field the loser is not a trial wherever the
/// winner shows. Per fault:</para>
/// <list type="bullet">
/// <item><b>ExactDuplicate, DuplicateIdentifier</b>: a duplicate group is the records of one kind and patient sharing
/// their first business identifier and first code (so the results of one order or accession number never collide). A
/// group of n records with k distinct contents (bytes but the <c>id</c>) holds n − k exact copies and k − 1
/// duplicate-identifier copies in any order; trials are groups. An exact copy of a kind ExactDuplicate applies to is
/// withheld from every analyzer and every other fault: it repeats a record's bytes and faults, and only its id, which
/// nothing references and no analyzer reads, tells it apart, so withholding either record is the same. Every member of a
/// duplicate-identifier group is examined and reaches the analyzers: the engine's copy carries a cleanly re-drawn value
/// (a draw from the item's distribution, so tables stay unbiased) and repeats its original's other faults, so the copies
/// are taken out of the value faults' and the placeholder's trials, and the volumes and chains the analyzers learn count
/// them, a surplus of about the duplicate-identifier rate. A kind's identifiers are trusted only when at most
/// <see cref="MaxDuplicateShare"/> of its identified records are copies and no group exceeds
/// <see cref="MaxDuplicateGroup"/> records; otherwise (an identifier shared by many records) its copies are unclassified
/// and no duplicate rate is learned.</item>
/// <item><b>SentinelValue</b>: <c>valueQuantity.value</c> equal to <see cref="FaultValues.SentinelValue"/>; trials are records
/// with a value. The value and unit faults read the quantities of the kinds they apply to (lab and charting results) only:
/// elsewhere, such as a susceptibility's minimum inhibitory concentration, a quantity is no measurement and is not read.</item>
/// <item><b>ImplausibleValue</b>: per item (kind and first code), the values above the deepest gap of
/// <see cref="ImplausibleGap"/> among its <see cref="TrackedMagnitudes"/> largest magnitudes, when they are at least
/// <see cref="MinImplausibleValues"/> values but under <see cref="MaxImplausibleShare"/> of the item, and the rest holds at
/// least <see cref="MinPlausibleValues"/> distinct values and the minimum of patients with its largest magnitude within
/// <see cref="PlausibleTail"/> of its 1st and 99th percentiles. Trials are non-sentinel values.</item>
/// <item><b>FloatNoise</b>: a value written with <see cref="FhirQuantity.NoiseDigits"/> or more significant digits;
/// trials are non-zero values neither sentinel nor implausible.</item>
/// <item><b>MissingUnit, UnitVariant</b>: the unit of the record's quantities (<see cref="FhirQuantity.TryUnit"/>): absent,
/// or a variant spelling (<see cref="UnitVariants.IsVariantOf"/>) of its known UCUM code (any other text beside a known
/// code is acceptable) or, without one, of the item's most common unit. Trials are records with a quantity, and for a
/// variant those with a unit.</item>
/// <item><b>PlaceholderText</b>: <c>valueString</c> or the code's display or text equal to
/// <see cref="FaultValues.Placeholder"/>; trials are every record.</item>
/// <item><b>TrailingWhitespace</b>: the code's display (or text, without a coding) ending in whitespace; trials are
/// records with one that is not a placeholder.</item>
/// <item><b>FreeTextCode</b>: a code (<c>code</c> or <c>medicationCodeableConcept</c>) with text and no coding; trials
/// are records with the element.</item>
/// <item><b>CodeSystemFallback</b>: a first coding whose system is not its code's (keyed by the first coding's code): a
/// known code's dominant system (the whitelisted one most of its codings use, ordinal on a tie); else, for a code of the
/// record's catalog in the catalogs the census is given (the expected model's, verifying a sample of it), the declared
/// system (its entry's <c>system</c> or the catalog's standard one); else any of the element's systems: its most common
/// one, every recognised public terminology holding at least <see cref="MinStandardShare"/> of its codings and every
/// known code's system. A catalog coded in several systems by code is thus no fallback, only a code coded outside its own
/// system. The base model's local code system (the census's <c>localCodeSystem</c>) is never standard. Trials are coded
/// records.</item>
/// <item><b>ReducedDatePrecision</b>: an event time (such as <c>effectiveDateTime</c> or a period's bounds) written
/// without a time; trials are records with one.</item>
/// <item><b>DroppedOptionalLink</b>: a hospital encounter without <c>hospitalization.dischargeDisposition</c>.</item>
/// <item><b>CorrectedStatus</b>: <c>status</c> <c>corrected</c>; trials are records not <c>cancelled</c>, as a result never
/// performed is never corrected. <b>BoilerplateNarrative</b>: a <c>text.div</c>.</item>
/// <item>A narrative on a kind BoilerplateNarrative does not apply to is the kind's shape where most of its records carry
/// one (a compound Medication describes its mix), and an oddity where most do not.</item>
/// </list>
/// <para>Unclassified: any of the above on a kind the fault does not apply to (duplicates there are counted, never
/// withheld), duplicates of untrusted identifiers, a unit text without a UCUM code that is neither its item's unit nor a
/// variant of it, a text-only code on a kind whose element is coded in most records, and a narrative on a kind whose
/// records mostly carry none, each counted by
/// <c>&lt;kind&gt;.&lt;element path&gt;</c> (paths, never values). Nothing unclassified is learned as a fault.</para>
/// <para>Memory: the <see cref="DuplicateIndex"/>, about one 12-byte entry per record with an identifier (16 to 24 bytes
/// with the table's slack), capped by <see cref="LearnOptions.MaxDuplicateIndexEntries"/>; per measured item a
/// <see cref="QuantileSketch"/>, its <see cref="TrackedMagnitudes"/> largest values and its unit spellings; per coded
/// element and code its systems; and per fault and kind one set of the patient keys of its trials (at most the corpus's
/// patients, so tens of megabytes for a million patients).</para>
/// </remarks>
internal sealed class FaultCensus
{
    /// <summary>
    /// How many times larger than every magnitude below it (at least 1) an implausible reading is. The engine writes
    /// <see cref="ImplausibleReading.Factor"/> (10) times its distribution's reach r, rounded to the item's last unit u,
    /// while a value is at most r + u/2; 10r − u/2 ≥ 7(r + u/2) for every r ≥ 1.33u, and below that the reach's floor of 1
    /// keeps the margin, so 7 never misses an engine reading while sparing tails up to seven times their next value.
    /// </summary>
    public const double ImplausibleGap = 7;

    /// <summary>
    /// The fewest values beyond the gap that are implausible: a single far value cannot be told from a heavy tail's
    /// largest (a lognormal of σ = 2 has its largest of 200 values seven times beyond the next in about 5% of samples),
    /// while two such values almost never are (about 0.2%). The engine's readings repeat one value per item, so a sample
    /// holding one alone leaves it a value: a small downward bias on thin samples.
    /// </summary>
    public const int MinImplausibleValues = 2;

    /// <summary>The largest share of an item's values that may be implausible: a majority is the item, not a fault.</summary>
    public const double MaxImplausibleShare = 0.5;

    /// <summary>
    /// The fewest distinct values the rest of an item must hold for any of its values to be implausible: a binary or
    /// three-level item ({0, 5}) is never cut, a five-level ordinal scale can be.
    /// </summary>
    public const int MinPlausibleValues = 5;

    /// <summary>How far beyond its robust reach (1st and 99th percentiles) the rest's largest magnitude may lie.</summary>
    public const double PlausibleTail = 3;

    /// <summary>
    /// The largest share of a kind's identified records that may be copies for its business identifiers to be trusted as
    /// identifying records; above it duplicates are unclassified. The engine, which adds at most an exact and a
    /// duplicate-identifier copy per record, reaches two thirds only with both rates at 1.
    /// </summary>
    public const double MaxDuplicateShare = 2.0 / 3;

    /// <summary>The most records one duplicate group may hold for its kind's business identifiers to be trusted (the engine's hold at most three).</summary>
    public const int MaxDuplicateGroup = 8;

    /// <summary>The share of an element's codings a public terminology needs to be standard for it beside the modal system.</summary>
    public const double MinStandardShare = 0.05;

    /// <summary>The largest distinct values kept per item, among which implausible readings are found.</summary>
    public const int TrackedMagnitudes = 8;

    private const ulong IdentitySeed = 0x6964_656E_7469_7479; // "identity"
    private const ulong ContentSeed = 0x636F_6E74_656E_7473; // "contents"
    private const ulong CodeSeed = 0x6974_656D_636F_6465; // "itemcode"
    private const string Hl7TerminologyPrefix = "http://terminology.hl7.org/CodeSystem/";

    private const string CancelledStatus = "cancelled";

    // The code elements, by their index in _elements' rows.
    private const int CodeElement = 0;
    private const int MedicationCodeElement = 1;

    private static readonly string[] ElementNames = ["code", "medicationCodeableConcept"];

    // Indexed by kind: whether its quantities are measurements the value and unit faults read (FaultCatalogue.IsMeasured).
    private static readonly bool[] MeasuredKinds = ResourceKinds.All.Aggregate(
        new bool[ResourceKinds.All.Count],
        (measured, info) =>
        {
            measured[(int)info.Kind] = FaultCatalogue.IsMeasured(info.Kind);
            return measured;
        });

    // The top-level properties the census reads, found in one pass over a record. Event times are written as a date where
    // a dateTime belongs; a period's are its start and end, a collection's its collectedDateTime.
    private static readonly FrozenDictionary<string, (string Path, Field Field)> FieldsByName = new (string Name, Field Field)[]
    {
        ("id", Field.Id),
        ("identifier", Field.Identifier),
        ("status", Field.Status),
        ("text", Field.Text),
        ("code", Field.Code),
        ("medicationCodeableConcept", Field.MedicationCode),
        ("valueString", Field.ValueString),
        ("valueQuantity", Field.ValueQuantity),
        ("referenceRange", Field.ReferenceRange),
        ("hospitalization", Field.Hospitalization),
        ("effectiveDateTime", Field.Time),
        ("effectivePeriod", Field.Period),
        ("performedDateTime", Field.Time),
        ("performedPeriod", Field.Period),
        ("authoredOn", Field.Time),
        ("whenPrepared", Field.Time),
        ("whenHandedOver", Field.Time),
        ("dateAsserted", Field.Time),
        ("collection", Field.Collection),
        ("issued", Field.Time),
        ("recordedDate", Field.Time),
        ("onsetDateTime", Field.Time),
        ("period", Field.Period),
    }.ToFrozenDictionary(entry => entry.Name, entry => (entry.Name, entry.Field), StringComparer.Ordinal);

    // The catalog whose code each code element of a kind carries, for the systems the census's given catalogs declare.
    private static readonly (ResourceKind Kind, int Element, string Catalog)[] CatalogElements =
    [
        .. ItemsSection.MeasuredCatalogKinds.Select(catalog => (catalog.Kind, CodeElement, catalog.Name)),
        (ResourceKind.IcuProcedureDatetimeObservation, CodeElement, "datetimeEvent"),
        (ResourceKind.HospitalCondition, CodeElement, "diagnosis"),
        (ResourceKind.EdCondition, CodeElement, "diagnosis"),
        (ResourceKind.HospitalProcedure, CodeElement, "procedure"),
        (ResourceKind.EdProcedure, CodeElement, "edProcedure"),
        (ResourceKind.IcuProcedure, CodeElement, "icuProcedure"),
        (ResourceKind.MicrobiologyTestObservation, CodeElement, "microTest"),
        (ResourceKind.MicrobiologySusceptibilityObservation, CodeElement, "antibiotic"),
        (ResourceKind.MedicationCatalogEntry, CodeElement, "drug"),
        (ResourceKind.EdMedicationStatement, MedicationCodeElement, "homeMedication"),
        (ResourceKind.MedicationRequest, MedicationCodeElement, "drug"),
        (ResourceKind.HospitalMedicationDispense, MedicationCodeElement, "drug"),
        (ResourceKind.EdMedicationDispense, MedicationCodeElement, "drug"),
        (ResourceKind.HospitalMedicationAdministration, MedicationCodeElement, "drug"),
        (ResourceKind.IcuMedicationAdministration, MedicationCodeElement, "drug"),
    ];

    // Public terminologies a coded element may draw on: any of them is standard where the element uses it.
    private static readonly FrozenSet<string> Terminologies = new[]
    {
        CodeSystems.Loinc,
        CodeSystems.SnomedCt,
        CodeSystems.RxNorm,
        "http://hl7.org/fhir/sid/ndc",
        CodeSystems.Icd10,
        CodeSystems.Icd10Cm,
        "http://hl7.org/fhir/sid/icd-9-cm",
        CodeSystems.Icd10Pcs,
        "http://www.cms.gov/Medicare/Coding/ICD9",
        "http://www.ama-assn.org/go/cpt",
        CodeSystems.Ucum,
    }.ToFrozenSet(StringComparer.Ordinal);

    private readonly int _minPatients;

    // Indexed [fault][kind]: the fault on the kind, null where the catalogue does not apply it.
    private readonly Cell?[][] _cells;

    // Indexed [kind][element]: the code element's systems by code and its coded and text-only records.
    private readonly Element[][] _elements;

    // Indexed [kind][element]: the system the given catalogs declare for each code of the element's catalog, null for none.
    private readonly IReadOnlyDictionary<string, string>?[][] _declared;

    // Indexed by kind: the records with a business identifier, and of them the exact copies and the further distinct
    // contents of their groups (duplicate-identifier copies). Counts, so independent of record order.
    private readonly long[] _identified = new long[ResourceKinds.All.Count];
    private readonly long[] _exactCopies = new long[ResourceKinds.All.Count];
    private readonly long[] _identifierCopies = new long[ResourceKinds.All.Count];
    private readonly uint[] _largestGroup = new uint[ResourceKinds.All.Count];

    // Indexed by kind, for the kinds BoilerplateNarrative does not apply to: the records with a narrative and without one.
    private readonly long[] _narratives = new long[ResourceKinds.All.Count];
    private readonly long[] _withoutNarrative = new long[ResourceKinds.All.Count];
    private readonly DuplicateIndex _duplicates;
    private readonly HashSet<ulong> _patients = [];
    private readonly Dictionary<(ResourceKind Kind, string Code), Item> _items = [];
    private readonly SortedDictionary<string, long> _unclassified = new(StringComparer.Ordinal);
    private readonly string? _localCodeSystem;
    private ulong? _lastPatient;
    private bool _finished;

    /// <summary>
    /// Creates a census for <paramref name="options"/>: patient counts for suppression saturate at its
    /// <see cref="LearnOptions.MinPatientsPerCell"/>, and its duplicate index is capped at
    /// <see cref="LearnOptions.MaxDuplicateIndexEntries"/>.
    /// </summary>
    /// <param name="options">The learner's hygiene policy.</param>
    /// <param name="localCodeSystem">The base model's local code system (<c>canonicals.localCodeSystem</c>), the one its
    /// engine writes <see cref="FaultKind.CodeSystemFallback"/> codes in: a coding in it is always a fallback, however
    /// common, so a sample of the model is measured at any rate. Null when the base model has none.</param>
    /// <param name="declared">The catalogs whose codes' systems hold for codes too thin for the census to know their own:
    /// the expected model's when verifying a sample of it, so the sample is measured by the systems its engine wrote; null
    /// for a corpus, whose codes owe nothing to a model's declarations.</param>
    public FaultCensus(LearnOptions options, string? localCodeSystem = null, ItemsSection? declared = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        int minPatients = options.MinPatientsPerCell;
        _minPatients = minPatients;
        _localCodeSystem = localCodeSystem;
        _declared = Declared(declared);
        _duplicates = new DuplicateIndex(options.MaxDuplicateIndexEntries);
        _cells = [.. FaultCatalogue.All.Select(_ => new Cell?[ResourceKinds.All.Count])];
        _elements = [.. ResourceKinds.All.Select(_ => ElementNames.Select(_ => new Element()).ToArray())];
        foreach (FaultEntry fault in FaultCatalogue.All)
        {
            foreach (ResourceKind kind in fault.AppliesTo)
            {
                _cells[(int)fault.Kind][(int)kind] = new Cell(minPatients);
            }
        }
    }

    /// <summary>The base model's local code system, never a code's own (see the constructor); null when it has none.</summary>
    public string? LocalCodeSystem => _localCodeSystem;

    /// <summary>The records examined: every record but the withheld exact copies.</summary>
    public long Records { get; private set; }

    /// <summary>The exact copies of a kind <see cref="FaultKind.ExactDuplicate"/> applies to, withheld from the analyzers.</summary>
    public long Copies { get; private set; }

    /// <summary>The distinct patients of the examined records.</summary>
    public int Patients => _patients.Count;

    /// <summary>
    /// Observes one resolved record and returns whether the analyzers should see it: false for an exact copy of a kind
    /// <see cref="FaultKind.ExactDuplicate"/> applies to, whose bytes and faults repeat an earlier record's apart from its
    /// id (which no analyzer reads, as nothing references such a record), so withholding either is the same.
    /// </summary>
    /// <param name="kind">The record's resolved kind.</param>
    /// <param name="resource">The record.</param>
    /// <param name="patient">Its <see cref="PatientKeys"/> key, or null when it names no patient.</param>
    /// <exception cref="InvalidOperationException">The census has been read (<see cref="PlausibleBound"/>,
    /// <see cref="Cells"/> or <see cref="Unclassified"/>).</exception>
    public bool Observe(ResourceKind kind, JsonElement resource, ulong? patient)
    {
        if (_finished)
        {
            throw new InvalidOperationException("The fault census has been read; it observes no more records.");
        }

        Fields fields = Fields.Read(resource);

        // Items and duplicate groups are keyed as the item analyzers key items: by the first coding with a code.
        string code = FhirCoding.TryFirstOf(fields.Code, out string first, out _) ? first : string.Empty;
        switch (Duplicate(kind, resource, in fields, code, patient))
        {
            case DuplicateIndex.Outcome.RepeatedContent when _cells[(int)FaultKind.ExactDuplicate][(int)kind] is { } exact:
                exact.Hit(patient);
                Copies++;
                return false;
            case DuplicateIndex.Outcome.NewContent:
                // Every member of a duplicate-identifier group is examined and reaches the analyzers: a copy's re-drawn
                // value is a draw from the item's distribution, so which member is first does not matter.
                _cells[(int)FaultKind.DuplicateIdentifier][(int)kind]?.Hit(patient);
                break;
            case DuplicateIndex.Outcome.NewGroup:
                Trial(FaultKind.ExactDuplicate, kind, patient, hit: false);
                Trial(FaultKind.DuplicateIdentifier, kind, patient, hit: false);
                break;
        }

        Records++;
        if (patient is { } known && patient != _lastPatient)
        {
            // Records of one patient mostly come together, so this skips most of the set's lookups.
            _patients.Add(known);
            _lastPatient = patient;
        }

        ObserveStatusAndNarrative(kind, in fields, patient);
        bool placeholder = ObserveCode(kind, fields.Code, CodeElement, code, patient);
        placeholder |= ObserveCode(kind, fields.MedicationCode, MedicationCodeElement, firstCode: null, patient);
        bool placeholderValue = fields.ValueString.ValueKind == JsonValueKind.String && fields.ValueString.ValueEquals(FaultValues.Placeholder);
        if (!Trial(FaultKind.PlaceholderText, kind, patient, placeholder || placeholderValue) && placeholderValue)
        {
            Unclassify(kind, "valueString");
        }

        // Quantities are measurements only on the measured kinds; a susceptibility's MIC, a step of a two-fold dilution
        // series, would read as implausible wherever its steps are sparse.
        Item? item = MeasuredKinds[(int)kind] && (fields.ValueQuantity.ValueKind == JsonValueKind.Object || fields.ReferenceRange.ValueKind == JsonValueKind.Array) ? ItemOf(kind, code) : null;
        if (item is not null)
        {
            ObserveUnit(kind, in fields, item, patient);
            ObserveValue(kind, in fields, item, patient);
        }

        if (fields.Timed && !Trial(FaultKind.ReducedDatePrecision, kind, patient, fields.Reduced is not null) && fields.Reduced is not null)
        {
            Unclassify(kind, fields.Reduced);
        }

        if (_cells[(int)FaultKind.DroppedOptionalLink][(int)kind] is not null)
        {
            bool linked = fields.Hospitalization.ValueKind == JsonValueKind.Object && fields.Hospitalization.TryGetProperty("dischargeDisposition", out _);
            Trial(FaultKind.DroppedOptionalLink, kind, patient, hit: !linked);
        }

        return true;
    }

    /// <summary>
    /// The largest plausible magnitude of the item <paramref name="code"/> of <paramref name="kind"/> when some of its
    /// values are implausible (larger in magnitude), else null. Read once every record is observed.
    /// </summary>
    public double? PlausibleBound(ResourceKind kind, string code)
    {
        Finish();
        return _items.TryGetValue((kind, code), out Item? item) ? item.Bound : null;
    }

    /// <summary>
    /// Every catalogued fault on every kind it applies to whose kind has trials, in catalogue then kind order: its trials,
    /// hits, distinct patients of the trials, and patients with a hit and with a miss (both capped at the minimum).
    /// Implausible readings count patients with a miss among all their trials, an upper bound; the rest of an item's values
    /// rests on the minimum of patients wherever it has any (<see cref="Item.ImplausibleFrom"/>).
    /// </summary>
    public IEnumerable<(FaultKind Fault, ResourceKind Kind, long Trials, long Hits, int Patients, int PatientsWithHit, int PatientsWithMiss)> Cells()
    {
        Finish();
        foreach (FaultEntry fault in FaultCatalogue.All)
        {
            foreach (ResourceKind kind in fault.AppliesTo)
            {
                Cell cell = _cells[(int)fault.Kind][(int)kind]!;
                if (cell.Trials > 0)
                {
                    yield return (fault.Kind, kind, cell.Trials, Math.Min(cell.Hits, cell.Trials), cell.Patients.Count, cell.PatientsWithHit.Count, cell.PatientsWithMiss.Count);
                }
            }
        }
    }

    /// <summary>The records of each unclassified oddity by <c>&lt;kind&gt;.&lt;element path&gt;</c>, ordinal by path.</summary>
    public IReadOnlyDictionary<string, long> Unclassified()
    {
        Finish();
        return _unclassified;
    }

    // A fingerprint of the bytes of the resource but its id's value: what an exact duplicate repeats.
    private static ulong ContentHash(JsonElement resource, JsonElement id)
    {
        ReadOnlySpan<byte> whole = JsonMarshal.GetRawUtf8Value(resource);
        if (id.ValueKind == JsonValueKind.Undefined || !whole.Overlaps(JsonMarshal.GetRawUtf8Value(id), out int offset))
        {
            return Fingerprint(whole, ContentSeed);
        }

        int end = offset + JsonMarshal.GetRawUtf8Value(id).Length;
        return Fingerprint(whole[end..], Fingerprint(whole[..offset], ContentSeed));
    }

    // A 64-bit fingerprint for telling records apart, not a stable or keyed hash: four independent lanes of the xxHash64
    // round (multiply, rotate, multiply) over 32-byte blocks, then the SplitMix64 finalizer over the lanes and the tail.
    // Several times faster than StableHash over a whole record, and as well spread for the duplicate index.
    private static ulong Fingerprint(ReadOnlySpan<byte> bytes, ulong seed)
    {
        const ulong Prime1 = 0x9E3779B185EBCA87;
        const ulong Prime2 = 0xC2B2AE3D27D4EB4F;
        ulong a = seed + Prime1;
        ulong b = seed + Prime2;
        ulong c = seed;
        ulong d = seed - Prime1;
        ulong length = (ulong)bytes.Length;
        while (bytes.Length >= 4 * sizeof(ulong))
        {
            a = BitOperations.RotateLeft(a + (BinaryPrimitives.ReadUInt64LittleEndian(bytes) * Prime2), 31) * Prime1;
            b = BitOperations.RotateLeft(b + (BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]) * Prime2), 31) * Prime1;
            c = BitOperations.RotateLeft(c + (BinaryPrimitives.ReadUInt64LittleEndian(bytes[16..]) * Prime2), 31) * Prime1;
            d = BitOperations.RotateLeft(d + (BinaryPrimitives.ReadUInt64LittleEndian(bytes[24..]) * Prime2), 31) * Prime1;
            bytes = bytes[(4 * sizeof(ulong))..];
        }

        ulong hash = StableHash.Mix(a ^ length) ^ StableHash.Mix(b + Prime1) ^ StableHash.Mix(c + Prime2) ^ StableHash.Mix(d - Prime2);
        while (bytes.Length >= sizeof(ulong))
        {
            hash = StableHash.Mix(hash ^ BinaryPrimitives.ReadUInt64LittleEndian(bytes));
            bytes = bytes[sizeof(ulong)..];
        }

        ulong tail = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            tail |= (ulong)bytes[i] << (8 * i);
        }

        return StableHash.Mix(hash ^ tail ^ ((ulong)bytes.Length << 56));
    }

    // Whether a JSON string ends in whitespace. Its raw text ending in a printable ASCII character other than a space,
    // unescaped, rules that out without decoding it; anything else is decoded.
    private static bool EndsInWhitespace(JsonElement text)
    {
        ReadOnlySpan<byte> raw = JsonMarshal.GetRawUtf8Value(text);
        if (raw.Length >= 3 && raw[^2] is > (byte)' ' and < 0x7F && raw[^3] != (byte)'\\')
        {
            return false;
        }

        string value = text.GetString()!;
        return value.Length > 0 && char.IsWhiteSpace(value[^1]);
    }

    // The string-valued property of an object, else Undefined.
    private static JsonElement StringElement(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value
            : default;

    // How the record relates to the earlier records of its duplicate group (kind, patient, first business identifier and
    // first code), counting it for the kind; null when it has no identifier. The patient is part of the identifier's
    // reference, and the code keeps the results of one order or accession number apart.
    private DuplicateIndex.Outcome? Duplicate(ResourceKind kind, JsonElement resource, in Fields fields, string code, ulong? patient)
    {
        JsonElement identifiers = fields.Identifier;
        if (identifiers.ValueKind != JsonValueKind.Array || identifiers.GetArrayLength() == 0 || identifiers[0].ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        ulong identity = StableHash.Hash64(JsonMarshal.GetRawUtf8Value(identifiers[0]), StableHash.Mix((patient ?? 0) ^ (IdentitySeed + (ulong)kind)));
        identity = StableHash.Mix(identity ^ StableHash.Hash64(code, CodeSeed));
        ulong content = ContentHash(resource, fields.Id);
        (DuplicateIndex.Outcome outcome, uint size) = _duplicates.Observe(identity, (uint)(content ^ (content >> 32)));
        _identified[(int)kind]++;
        _largestGroup[(int)kind] = Math.Max(_largestGroup[(int)kind], size);
        if (outcome == DuplicateIndex.Outcome.RepeatedContent)
        {
            _exactCopies[(int)kind]++;
        }
        else if (outcome == DuplicateIndex.Outcome.NewContent)
        {
            _identifierCopies[(int)kind]++;
        }

        return outcome;
    }

    private void ObserveStatusAndNarrative(ResourceKind kind, in Fields fields, ulong? patient)
    {
        bool stated = fields.Status.ValueKind == JsonValueKind.String;
        bool corrected = stated && fields.Status.ValueEquals(FaultValues.CorrectedStatus);
        bool cancelled = stated && fields.Status.ValueEquals(CancelledStatus);
        if (!cancelled && !Trial(FaultKind.CorrectedStatus, kind, patient, corrected) && corrected)
        {
            Unclassify(kind, "status");
        }

        bool narrative = StringElement(fields.Text, "div").ValueKind == JsonValueKind.String;
        if (!Trial(FaultKind.BoilerplateNarrative, kind, patient, narrative))
        {
            _narratives[(int)kind] += narrative ? 1 : 0;
            _withoutNarrative[(int)kind] += narrative ? 0 : 1;
        }
    }

    // Observes one code element and returns whether it shows the placeholder. firstCode is the element's first coding with
    // a code, when already read.
    private bool ObserveCode(ResourceKind kind, JsonElement concept, int index, string? firstCode, ulong? patient)
    {
        if (concept.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        JsonElement coding = default;
        bool coded = concept.TryGetProperty("coding", out JsonElement codings) && codings.ValueKind == JsonValueKind.Array
            && codings.GetArrayLength() > 0 && (coding = codings[0]).ValueKind == JsonValueKind.Object;
        JsonElement text = StringElement(concept, "text");
        bool textOnly = !coded && text.ValueKind == JsonValueKind.String && !text.ValueEquals(string.Empty);
        Element element = _elements[(int)kind][index];
        if (!Trial(FaultKind.FreeTextCode, kind, patient, textOnly))
        {
            element.TextOnly += textOnly ? 1 : 0;
            element.Coded += coded ? 1 : 0;
        }

        if (coded)
        {
            element.AddSystem(StringElement(coding, "code"), firstCode, StringElement(coding, "system"), patient, _minPatients);
            _cells[(int)FaultKind.CodeSystemFallback][(int)kind]?.Trial(patient);
        }

        JsonElement shown = coded ? StringElement(coding, "display") : text;
        if (shown.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        if (shown.ValueEquals(FaultValues.Placeholder))
        {
            if (_cells[(int)FaultKind.PlaceholderText][(int)kind] is null)
            {
                Unclassify(kind, ShownPath(index, coded));
            }

            return true;
        }

        bool trailing = EndsInWhitespace(shown);
        if (!Trial(FaultKind.TrailingWhitespace, kind, patient, trailing) && trailing)
        {
            Unclassify(kind, ShownPath(index, coded));
        }

        return false;

        static string ShownPath(int index, bool coded) => $"{ElementNames[index]}.{(coded ? "coding.display" : "text")}";
    }

    private void ObserveUnit(ResourceKind kind, in Fields fields, Item item, ulong? patient)
    {
        if (!FhirQuantity.TryUnit(fields.ValueQuantity, fields.ReferenceRange, out string? text, out string? ucum))
        {
            return;
        }

        bool missing = text is not { Length: > 0 };
        if (!Trial(FaultKind.MissingUnit, kind, patient, missing) && missing)
        {
            Unclassify(kind, "valueQuantity.unit");
        }

        if (missing)
        {
            return;
        }

        item.CountUnit(FhirQuantity.UnitKey(text, ucum)!);
        if (ucum is null)
        {
            // Without a code the item's own unit, its most common one, is known only once every record is seen.
            item.AddUncoded(text!, patient);
            _cells[(int)FaultKind.UnitVariant][(int)kind]?.Trial(patient);
            return;
        }

        // With a known UCUM code the code names the unit, so any other text (a display form such as mmHg beside mm[Hg]) is
        // acceptable; only a variant spelling of the code is the fault.
        bool variant = UnitVariants.IsVariantOf(text!, ucum);
        if (!Trial(FaultKind.UnitVariant, kind, patient, variant) && variant)
        {
            Unclassify(kind, "valueQuantity.unit");
        }
    }

    private void ObserveValue(ResourceKind kind, in Fields fields, Item item, ulong? patient)
    {
        if (!FhirQuantity.TryMeasurement(fields.ValueQuantity, out double value, out bool sentinel, out bool noisy))
        {
            return;
        }

        if (!Trial(FaultKind.SentinelValue, kind, patient, sentinel) && sentinel)
        {
            Unclassify(kind, "valueQuantity.value");
        }

        if (sentinel)
        {
            return;
        }

        item.AddValue(value, patient);
        if (_cells[(int)FaultKind.ImplausibleValue][(int)kind] is { } implausible)
        {
            // Hits are known only once every value is seen; until then every trial counts as a possible miss.
            implausible.Trial(patient);
            implausible.Miss(patient);
        }

        if (value != 0 && !Trial(FaultKind.FloatNoise, kind, patient, noisy) && noisy)
        {
            Unclassify(kind, "valueQuantity.value");
        }
    }

    // Counts a trial of the fault on the kind and returns true when the catalogue applies it there; false (nothing
    // counted) otherwise, so the caller can count the oddity as unclassified.
    private bool Trial(FaultKind fault, ResourceKind kind, ulong? patient, bool hit)
    {
        if (_cells[(int)fault][(int)kind] is not { } cell)
        {
            return false;
        }

        cell.Trial(patient);
        if (hit)
        {
            cell.Hit(patient);
        }
        else
        {
            cell.Miss(patient);
        }

        return true;
    }

    private void Unclassify(ResourceKind kind, string path, long count = 1)
    {
        string key = $"{ResourceKinds.Get(kind).Name}.{path}";
        _unclassified[key] = _unclassified.GetValueOrDefault(key) + count;
    }

    private Item ItemOf(ResourceKind kind, string code)
    {
        if (!_items.TryGetValue((kind, code), out Item? item))
        {
            item = new Item(_minPatients);
            _items.Add((kind, code), item);
        }

        return item;
    }

    // Resolves what only every record together decides: implausible readings, unit variants without a UCUM code, code
    // system fallbacks, minority text-only codes and minority narratives. Idempotent; the census observes nothing afterwards.
    private void Finish()
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            FinishDuplicates(info.Kind);
        }

        // Keys in a fixed order, so unclassified counts never depend on dictionary order (they are sums, but stay tidy).
        foreach (((ResourceKind kind, _), Item item) in _items.OrderBy(entry => entry.Key.Kind).ThenBy(entry => entry.Key.Code, StringComparer.Ordinal))
        {
            FinishValues(kind, item);
            FinishUnits(kind, item);
        }

        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            for (int index = 0; index < ElementNames.Length; index++)
            {
                Element element = _elements[(int)info.Kind][index];
                FinishSystems(info.Kind, index, element);
                if (element.TextOnly > 0 && element.Coded > element.TextOnly)
                {
                    Unclassify(info.Kind, ElementNames[index], element.TextOnly);
                }
            }

            long narratives = _narratives[(int)info.Kind];
            if (narratives > 0 && _withoutNarrative[(int)info.Kind] > narratives)
            {
                Unclassify(info.Kind, "text", narratives);
            }
        }
    }

    // A kind's duplicate counts become rates only when its business identifiers identify records: when at most
    // MaxDuplicateShare of its identified records are copies and no group holds more than MaxDuplicateGroup records.
    // Otherwise (an order or placeholder number shared by many records) the copies are counted as unclassified and no
    // duplicate rate is learned; exact copies stay withheld, as their bytes repeat an earlier record's whatever the
    // identifier means. With trusted identifiers, each
    // duplicate-identifier copy was examined as a record that could show no value fault and no placeholder (the engine
    // re-draws its value cleanly), so it is taken out of those faults' trials.
    private void FinishDuplicates(ResourceKind kind)
    {
        long identified = _identified[(int)kind];
        long exact = _exactCopies[(int)kind];
        long copies = _identifierCopies[(int)kind];
        if (exact + copies == 0)
        {
            return;
        }

        bool trusted = exact + copies <= identified * MaxDuplicateShare && _largestGroup[(int)kind] <= MaxDuplicateGroup;
        Cell? exactCell = _cells[(int)FaultKind.ExactDuplicate][(int)kind];
        Cell? identifierCell = _cells[(int)FaultKind.DuplicateIdentifier][(int)kind];
        long unclassified = (trusted && exactCell is not null ? 0 : exact) + (trusted && identifierCell is not null ? 0 : copies);
        if (unclassified > 0)
        {
            Unclassify(kind, "identifier", unclassified);
        }

        if (!trusted)
        {
            exactCell?.Clear();
            identifierCell?.Clear();
            return;
        }

        if (identifierCell is not null)
        {
            foreach (FaultKind fault in (FaultKind[])[FaultKind.SentinelValue, FaultKind.ImplausibleValue, FaultKind.FloatNoise, FaultKind.PlaceholderText])
            {
                _cells[(int)fault][(int)kind]?.Untrial(copies);
            }
        }
    }

    private void FinishValues(ResourceKind kind, Item item)
    {
        if (item.ImplausibleFrom() is not { } index)
        {
            return;
        }

        IReadOnlyList<Item.Magnitude> top = item.Top;
        item.Bound = Math.Abs(top[index + 1].Value);
        long implausible = 0;
        Cell? cell = _cells[(int)FaultKind.ImplausibleValue][(int)kind];
        for (int i = 0; i <= index; i++)
        {
            implausible += top[i].Count;
            cell?.AddHits(top[i].Count, top[i].Patients);
        }

        if (cell is null)
        {
            Unclassify(kind, "valueQuantity.value", implausible);
        }

        // Implausible readings were counted as float noise trials (they are never noisy), which they cannot be.
        _cells[(int)FaultKind.FloatNoise][(int)kind]?.Untrial(implausible);
    }

    private void FinishUnits(ResourceKind kind, Item item)
    {
        if (item.Uncoded.Count == 0)
        {
            return;
        }

        // The item's unit is its most common one (a UCUM code or, without one, a text), the first ordinally on a tie.
        string unit = item.Units.OrderByDescending(entry => entry.Value).ThenBy(entry => entry.Key, StringComparer.Ordinal).First().Key;
        Cell? cell = _cells[(int)FaultKind.UnitVariant][(int)kind];
        foreach ((string text, (long count, PatientCounter patients)) in item.Uncoded.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (text != unit && cell is not null && UnitVariants.IsVariantOf(text, unit))
            {
                cell.AddHits(count, patients);
                continue;
            }

            cell?.AddMisses(patients);
            if (text != unit)
            {
                Unclassify(kind, "valueQuantity.unit", count);
            }
        }
    }

    // A coding is standard when its system is its code's own: a known code's dominant one; else the one the given catalogs
    // declare for the code; else any the element uses, so a thin code of a catalog split across systems by code is no
    // fallback. The element's systems are its most common one (a public terminology first on a tie, then ordinally), every
    // public terminology holding at least MinStandardShare of its codings (so a stray coding of one is no fallback) and
    // every known code's system. The base model's local code system is never standard: it is where the engine writes
    // fallbacks, and is never a code's dominant system however often it is used.
    private void FinishSystems(ResourceKind kind, int index, Element element)
    {
        if (element.Codes.Count == 0)
        {
            return;
        }

        bool Eligible(string system) => !string.Equals(system, _localCodeSystem, StringComparison.Ordinal);

        // Codes and systems in ordinal order, so every tie and unclassified key is independent of record order.
        KeyValuePair<string, TextTally<string>>[] codes = [.. element.Codes.OrderBy(entry => entry.Key, StringComparer.Ordinal)];
        Dictionary<string, string> dominant = new(StringComparer.Ordinal);
        SortedDictionary<string, long> systems = new(StringComparer.Ordinal);
        long codings = 0;
        foreach ((string code, TextTally<string> tally) in codes)
        {
            if (code.Length > 0 && tally.TryBest(out string? own, Eligible))
            {
                dominant.Add(code, own);
            }

            foreach ((string system, long count, _) in tally.Entries())
            {
                codings += count;
                if (Eligible(system))
                {
                    systems[system] = systems.GetValueOrDefault(system) + count;
                }
            }
        }

        HashSet<string> elementSystems = new(dominant.Values, StringComparer.Ordinal);
        elementSystems.UnionWith(systems.Where(entry => IsTerminology(entry.Key) && entry.Value >= codings * MinStandardShare).Select(entry => entry.Key));
        if (systems.Count > 0)
        {
            elementSystems.Add(systems.OrderByDescending(entry => entry.Value).ThenBy(entry => IsTerminology(entry.Key) ? 0 : 1).First().Key);
        }

        IReadOnlyDictionary<string, string>? declared = _declared[(int)kind][index];
        Cell? cell = _cells[(int)FaultKind.CodeSystemFallback][(int)kind];
        foreach ((string code, TextTally<string> tally) in codes)
        {
            string? own = dominant.TryGetValue(code, out string? known) ? known : declared?.GetValueOrDefault(code);
            foreach ((string system, long count, PatientCounter patients) in tally.Entries())
            {
                if (Eligible(system) && (own is null ? elementSystems.Contains(system) : string.Equals(system, own, StringComparison.Ordinal)))
                {
                    cell?.AddMisses(patients);
                    continue;
                }

                if (cell is not null)
                {
                    cell.AddHits(count, patients);
                }
                else
                {
                    Unclassify(kind, $"{ElementNames[index]}.coding.system", count);
                }
            }
        }
    }

    // Per kind and code element, the system the given catalogs declare for each code of the element's catalog.
    private static IReadOnlyDictionary<string, string>?[][] Declared(ItemsSection? items)
    {
        IReadOnlyDictionary<string, string>?[][] declared = [.. ResourceKinds.All.Select(_ => new IReadOnlyDictionary<string, string>?[ElementNames.Length])];
        if (items is null)
        {
            return declared;
        }

        Dictionary<string, IReadOnlyDictionary<string, string>> byCatalog = items.CodeSystems().ToDictionary(
            catalog => catalog.Name,
            catalog => (IReadOnlyDictionary<string, string>)catalog.Systems.ToDictionary(
                entry => entry.Key, entry => entry.Value ?? CatalogSystems.StandardOf(catalog.Name), StringComparer.Ordinal),
            StringComparer.Ordinal);
        foreach ((ResourceKind kind, int element, string catalog) in CatalogElements)
        {
            declared[(int)kind][element] = byCatalog[catalog];
        }

        return declared;
    }
    private static bool IsTerminology(string system) =>
        Terminologies.Contains(system) || system.StartsWith(Hl7TerminologyPrefix, StringComparison.Ordinal);

    private enum Field
    {
        Id,
        Identifier,
        Status,
        Text,
        Code,
        MedicationCode,
        ValueString,
        ValueQuantity,
        ReferenceRange,
        Hospitalization,
        Time,
        Period,
        Collection,
    }

    // The top-level properties of one record the census reads (Undefined when absent), and its event times.
    private struct Fields
    {
        public JsonElement Id;
        public JsonElement Identifier;
        public JsonElement Status;
        public JsonElement Text;
        public JsonElement Code;
        public JsonElement MedicationCode;
        public JsonElement ValueString;
        public JsonElement ValueQuantity;
        public JsonElement ReferenceRange;
        public JsonElement Hospitalization;

        // Whether the record has an event time, and the path of the first written as a date alone.
        public bool Timed;
        public string? Reduced;

        public static Fields Read(JsonElement resource)
        {
            var fields = default(Fields);
            foreach (JsonProperty property in resource.EnumerateObject())
            {
                if (!FieldsByName.TryGetValue(property.Name, out (string Path, Field Field) entry))
                {
                    continue;
                }

                (string path, Field field) = entry;
                JsonElement value = property.Value;
                switch (field)
                {
                    case Field.Id:
                        fields.Id = value;
                        break;
                    case Field.Identifier:
                        fields.Identifier = value;
                        break;
                    case Field.Status:
                        fields.Status = value;
                        break;
                    case Field.Text:
                        fields.Text = value;
                        break;
                    case Field.Code:
                        fields.Code = value;
                        break;
                    case Field.MedicationCode:
                        fields.MedicationCode = value;
                        break;
                    case Field.ValueString:
                        fields.ValueString = value;
                        break;
                    case Field.ValueQuantity:
                        fields.ValueQuantity = value;
                        break;
                    case Field.ReferenceRange:
                        fields.ReferenceRange = value;
                        break;
                    case Field.Hospitalization:
                        fields.Hospitalization = value;
                        break;
                    case Field.Time:
                        fields.Time(value, path);
                        break;
                    case Field.Period:
                        fields.Time(value, "start", path);
                        fields.Time(value, "end", path);
                        break;
                    default:
                        fields.Time(value, "collectedDateTime", path);
                        break;
                }
            }

            return fields;
        }

        private void Time(JsonElement parent, string property, string path)
        {
            if (parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(property, out JsonElement value))
            {
                Time(value, $"{path}.{property}");
            }
        }

        private void Time(JsonElement value, string path)
        {
            if (value.ValueKind != JsonValueKind.String)
            {
                return;
            }

            Timed = true;
            if (Reduced is null && !JsonMarshal.GetRawUtf8Value(value).Contains((byte)'T'))
            {
                Reduced = path;
            }
        }
    }

    // One fault on one kind: its trials and hits with their patients.
    private sealed class Cell(int minPatients)
    {
        public long Trials { get; private set; }

        public long Hits { get; private set; }

        public HashSet<ulong> Patients { get; } = [];

        public PatientCounter PatientsWithHit { get; } = new(minPatients);

        public PatientCounter PatientsWithMiss { get; } = new(minPatients);

        private ulong? _lastPatient;

        public void Trial(ulong? patient)
        {
            Trials++;
            if (patient is { } key && patient != _lastPatient)
            {
                Patients.Add(key);
                _lastPatient = patient;
            }
        }

        public void Untrial(long count) => Trials = Math.Max(0, Trials - count);

        // Forgets every trial and hit, so the cell is not written.
        public void Clear() => Trials = Hits = 0;

        public void Hit(ulong? patient)
        {
            Hits++;
            if (patient is { } key)
            {
                PatientsWithHit.Add(key);
            }
        }

        public void AddHits(long count, PatientCounter patients)
        {
            Hits += count;
            PatientsWithHit.UnionWith(patients);
        }

        public void AddMisses(PatientCounter patients) => PatientsWithMiss.UnionWith(patients);

        public void Miss(ulong? patient)
        {
            if (patient is { } key)
            {
                PatientsWithMiss.Add(key);
            }
        }
    }

    // One measured item (kind and first code): a sketch of its values, its largest values and its unit spellings.
    private sealed class Item(int minPatients)
    {
        private readonly List<Magnitude> _top = [];

        // Every non-sentinel value, for the robust checks of ImplausibleFrom.
        public QuantileSketch Values { get; } = new(QuantileSketch.DefaultCapacity, minPatients);

        // Largest magnitude first; distinct values, so v and -v are two entries.
        public IReadOnlyList<Magnitude> Top => _top;

        // Every unit by its key (a known UCUM code, else the text), and the texts without a code with their patients.
        public Dictionary<string, long> Units { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, (long Count, PatientCounter Patients)> Uncoded { get; } = new(StringComparer.Ordinal);

        public double? Bound { get; set; }

        public void AddValue(double value, ulong? patient)
        {
            value += 0.0;
            if (patient is { } key)
            {
                Values.Add(value, key);
            }
            else
            {
                Values.Add(value);
            }

            double magnitude = Math.Abs(value);
            int at = 0;
            while (at < _top.Count && (Math.Abs(_top[at].Value) > magnitude || (Math.Abs(_top[at].Value) == magnitude && _top[at].Value > value)))
            {
                at++;
            }

            if (at < _top.Count && _top[at].Value == value)
            {
                _top[at].Add(patient);
                return;
            }

            if (at == TrackedMagnitudes)
            {
                return;
            }

            var entry = new Magnitude(value, minPatients);
            entry.Add(patient);
            _top.Insert(at, entry);
            if (_top.Count > TrackedMagnitudes)
            {
                _top.RemoveAt(TrackedMagnitudes);
            }
        }

        public void CountUnit(string key) => Units[key] = Units.GetValueOrDefault(key) + 1;

        public void AddUncoded(string text, ulong? patient)
        {
            (long count, PatientCounter patients) = Uncoded.TryGetValue(text, out (long, PatientCounter) entry) ? entry : (0, new PatientCounter(minPatients));
            if (patient is { } key)
            {
                patients.Add(key);
            }

            Uncoded[text] = (count + 1, patients);
        }

        // The index of the last implausible entry of Top (everything at or before it is implausible), or null. Candidates
        // are the entries above the deepest gap of ImplausibleGap between neighbouring magnitudes (at least 1), and they
        // are implausible only when they repeat and the rest is a well-supported distribution they lie far beyond: the
        // candidates are at least MinImplausibleValues values but a minority (under MaxImplausibleShare), the rest holds at least MinPlausibleValues distinct values
        // and minPatients patients, and the rest's largest magnitude is not itself an isolated tail value, lying within
        // PlausibleTail of the rest's robust reach (its 1st and 99th percentiles' larger magnitude, at least 1). A small
        // or discrete item ({0, 5}) or a sparse heavy tail is never cut.
        public int? ImplausibleFrom()
        {
            int? deepest = null;
            for (int i = 0; i + 1 < _top.Count; i++)
            {
                if (Math.Abs(_top[i].Value) >= ImplausibleGap * Math.Max(1, Math.Abs(_top[i + 1].Value)))
                {
                    deepest = i;
                }
            }

            if (deepest is not { } index)
            {
                return null;
            }

            long candidates = _top.Take(index + 1).Sum(entry => entry.Count);
            double plausibleMax = Math.Abs(_top[index + 1].Value);
            QuantileSketch rest = Values.WithinMagnitude(plausibleMax);
            double reach = Math.Max(1, Math.Max(Math.Abs(rest.Quantile(0.01)), Math.Abs(rest.Quantile(0.99))));
            bool supported = candidates >= MinImplausibleValues
                && candidates < Values.Count * MaxImplausibleShare
                && rest.BucketCount >= MinPlausibleValues
                && rest.DistinctPatients >= minPatients
                && plausibleMax <= PlausibleTail * reach;
            return supported ? index : null;
        }

        public sealed class Magnitude(double value, int minPatients)
        {
            public double Value { get; } = value;

            public long Count { get; private set; }

            public PatientCounter Patients { get; } = new(minPatients);

            public void Add(ulong? patient)
            {
                Count++;
                if (patient is { } key)
                {
                    Patients.Add(key);
                }
            }
        }
    }

    // One code element of one kind: its coded and text-only records and, per code of its first coding, that coding's
    // systems (either the empty string when the coding has none).
    private sealed class Element
    {
        // The last code and system counted: codings of one element often repeat them, so their text is decoded only when it
        // changes.
        private string? _lastCode;
        private string? _lastSystem;

        public long Coded { get; set; }

        public long TextOnly { get; set; }

        public Dictionary<string, TextTally<string>> Codes { get; } = new(StringComparer.Ordinal);

        // decodedCode is the element's first coding with a code when already read: the first coding's own whenever it has one.
        public void AddSystem(JsonElement code, string? decodedCode, JsonElement system, ulong? patient, int minPatients)
        {
            string key = code.ValueKind != JsonValueKind.String || code.ValueEquals(string.Empty) ? string.Empty
                : decodedCode is { Length: > 0 } ? decodedCode
                : _lastCode is not null && code.ValueEquals(_lastCode) ? _lastCode
                : code.GetString()!;
            _lastCode = key;
            string text = system.ValueKind != JsonValueKind.String ? string.Empty
                : _lastSystem is not null && system.ValueEquals(_lastSystem) ? _lastSystem
                : system.GetString()!;
            _lastSystem = text;
            if (!Codes.TryGetValue(key, out TextTally<string>? systems))
            {
                systems = new TextTally<string>(minPatients, StringComparer.Ordinal);
                Codes.Add(key, systems);
            }

            systems.Add(text, patient);
        }
    }
}
