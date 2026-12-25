// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Learns a cohort model layer from a corpus streamed one record at a time: resolves each record's kind with a
/// <see cref="KindMap"/>, hands resolved records to the section analyzers in their fixed registration order, and on
/// <see cref="Complete"/> writes <c>modelVersion</c>, <c>flavor</c>, each analyzer's section and a <c>support</c> record
/// for the corpus and for every section. Never buffers records. Not thread-safe.
/// </summary>
/// <remarks>
/// <para>The result is a model layer, meant to be merged over the base model the learner was created for (the default
/// model unless given; <c>ModelLoader.Load([base, learned])</c>): sections the learner does not learn keep their base
/// values. Panels are re-weighted over the base model's panel definitions when those explain the corpus's lab draws, else
/// derived from the corpus's co-drawn codes and set to replace the base panels.</para>
/// <para>The corpus <c>support</c> record is <c>{basis: "learned", minPatientsPerCell, patients}</c> beside every section's.
/// Every number in the layer rests on at least <see cref="LearnOptions.MinPatientsPerCell"/> patients, and no count in it
/// lets a suppressed group be derived: patients are rounded down to a multiple of that minimum and every other count of
/// records or patients is left out. Records whose kind does not resolve are ignored. The output depends only on the multiset
/// of records, never their order, and every object's keys are ordinal-sorted.</para>
/// <para>Catalogued faults are counted, never learned as data: an exact copy of an earlier record (but for its id) is
/// counted and otherwise ignored; sentinel and implausible values are dropped and float noise is snapped back before values are learned; a unit
/// is learned by its UCUM code when it has a known one. The <c>messiness</c> section holds the fault rates and the
/// unclassified oddities. Every member of a duplicate-identifier group is learned, so volumes and chains carry a surplus
/// of about the duplicate-identifier rate.</para>
/// </remarks>
public sealed class ModelLearner
{
    private const string ModelVersionProperty = "modelVersion";
    private const string FlavorProperty = "flavor";
    private const string BasisProperty = "basis";
    private const string LearnedBasis = "learned";
    private const string MinPatientsPerCellProperty = "minPatientsPerCell";
    private const string UnresolvedRecordsProperty = "unresolvedRecords";
    private const string UnresolvedRecordsByResourceTypeProperty = "unresolvedRecordsByResourceType";
    private const string ReferencesProperty = "references";
    private const string TotalProperty = "total";
    private const string ResolvedProperty = "resolved";

    // Names the frame writes at the top level or in support; an analyzer section may claim none of them.
    private static readonly string[] ReservedSections =
    [
        ModelVersionProperty,
        FlavorProperty,
        SectionSupport.SupportProperty,
        BasisProperty,
        MinPatientsPerCellProperty,
        SectionSupport.PatientsProperty,
        SectionSupport.RecordsProperty,
        UnresolvedRecordsProperty,
        UnresolvedRecordsByResourceTypeProperty,
        ReferencesProperty,
    ];

    private static readonly byte[] Utf8ByteOrderMark = [0xEF, 0xBB, 0xBF];

    private readonly KindMap _kinds;
    private readonly LearnOptions _options;
    private readonly IModelSectionAnalyzer[] _analyzers;
    private readonly StayCensus? _census;
    private readonly FaultCensus _faults;
    private readonly SectionSupport _corpus = new();
    private readonly ReferencePathCensus _references = new();
    private readonly SortedDictionary<string, long> _unresolvedByResourceType = new(StringComparer.Ordinal);
    private long _unresolvedRecords;
    private string? _lastSourceName;
    private string _lastFileStem = string.Empty;
    private State _state;

    /// <summary>
    /// Creates a learner with the built-in analyzers, whose layer is meant to be merged over the shipped default model
    /// (<see cref="ModelLoader.LoadDefault"/>): panels are re-weighted over its panel definitions or derived to replace them.
    /// </summary>
    public ModelLearner(KindMap kinds, LearnOptions options)
        : this(kinds, options, ModelLoader.LoadDefault().Model)
    {
    }

    /// <summary>
    /// Creates a learner with the built-in analyzers, whose layer is meant to be merged over <paramref name="baseModel"/>:
    /// panels are re-weighted over its panel definitions (names and item lists), so the learned correlation matrices fit
    /// it, or, when those do not explain the corpus's lab draws, derived from the corpus and set to replace them.
    /// </summary>
    public ModelLearner(KindMap kinds, LearnOptions options, CohortModel baseModel)
        : this(kinds, options, baseModel ?? throw new ArgumentNullException(nameof(baseModel)), forVerification: false)
    {
    }

    /// <summary>
    /// Creates a learner with <paramref name="analyzers"/>, which observe and complete in list order. No stay census is
    /// kept: only the built-in analyzers read one. Copies are still withheld from the analyzers, by
    /// <paramref name="faults"/> (which analyzers given here may share) or a census of the learner's own.
    /// </summary>
    /// <exception cref="ArgumentException">Two analyzers claim one section, or a section is empty or reserved by the
    /// frame (<c>modelVersion</c>, <c>flavor</c>, <c>support</c> or a corpus support property).</exception>
    internal ModelLearner(KindMap kinds, LearnOptions options, IReadOnlyList<IModelSectionAnalyzer> analyzers, FaultCensus? faults = null)
        : this(kinds, options, analyzers, census: null, faults ?? FaultsFor(options))
    {
    }

    private ModelLearner(KindMap kinds, LearnOptions options, CohortModel baseModel, bool forVerification)
        : this(kinds, options, new StayCensus(), FaultsFor(options, baseModel, forVerification), baseModel, forVerification)
    {
    }

    private ModelLearner(KindMap kinds, LearnOptions options, StayCensus census, FaultCensus faults, CohortModel baseModel, bool forVerification)
        : this(kinds, options, BuiltInAnalyzers(census, faults, options, baseModel, forVerification), census, faults)
    {
    }

    private ModelLearner(KindMap kinds, LearnOptions options, IReadOnlyList<IModelSectionAnalyzer> analyzers, StayCensus? census, FaultCensus faults)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(analyzers);
        HashSet<string> sections = new(StringComparer.Ordinal);
        foreach (IModelSectionAnalyzer analyzer in analyzers)
        {
            ArgumentNullException.ThrowIfNull(analyzer, nameof(analyzers));
            string section = analyzer.Section;
            if (string.IsNullOrEmpty(section) || ReservedSections.Contains(section, StringComparer.Ordinal))
            {
                throw new ArgumentException($"Section '{section}' is empty or reserved by the learner.", nameof(analyzers));
            }

            if (!sections.Add(section))
            {
                throw new ArgumentException($"Two analyzers claim section '{section}'.", nameof(analyzers));
            }
        }

        _kinds = kinds;
        _options = options;
        _analyzers = [.. analyzers];
        _census = census;
        _faults = faults;
    }

    private enum State
    {
        Open,
        Faulted,
        Completed,
    }

    /// <summary>
    /// Observes one corpus record. The record's bytes are only read during the call.
    /// </summary>
    /// <exception cref="InvalidDataException">The record is not a JSON object with a FHIR <c>resourceType</c> and, when
    /// present, a <c>meta.profile</c> array of strings, or an analyzer or census rejected it with a data error
    /// (<see cref="InvalidDataException"/>, <see cref="JsonException"/> or <see cref="FormatException"/>); the message starts
    /// with <c>&lt;source&gt;:&lt;line&gt;: </c>. A record rejected before reaching the analyzers leaves the learner unchanged;
    /// one an analyzer rejected faults the learner.</exception>
    /// <exception cref="LearnerInternalException">An analyzer or census failed with any other exception, a defect of the
    /// learner rather than of the record; the learner faults.</exception>
    /// <exception cref="InvalidOperationException">The learner has completed or faulted.</exception>
    public void Observe(CorpusRecord record)
    {
        ThrowUnlessOpen();
        ArgumentNullException.ThrowIfNull(record.SourceName, nameof(record));
        ReadOnlyMemory<byte> json = record.Json;
        if (json.Span.StartsWith(Utf8ByteOrderMark))
        {
            json = json[Utf8ByteOrderMark.Length..];
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw Invalid(record, $"The line is not valid JSON: {exception.Message}", exception);
        }

        using (document)
        {
            JsonElement resource = document.RootElement;
            string resourceType = ResourceTypeOf(record, resource);
            bool resolved = TryResolve(record, resourceType, resource, out ResourceKind kind);

            // Every record is a possible reference target, whether or not its kind resolves.
            try
            {
                _references.Observe(resource);
            }
            catch (Exception exception)
            {
                throw Fault(record, "the reference census", exception);
            }

            ulong? patient = PatientKeys.TryGet(resource, out ulong key) ? key : null;
            _corpus.Count(patient);
            if (!resolved)
            {
                _unresolvedRecords++;
                _unresolvedByResourceType[resourceType] = _unresolvedByResourceType.GetValueOrDefault(resourceType) + 1;
                return;
            }

            // A copy of an earlier record is counted as a fault, never as data.
            bool original;
            try
            {
                original = _faults.Observe(kind, resource, patient);
            }
            catch (Exception exception)
            {
                throw Fault(record, "the fault census", exception);
            }

            if (!original)
            {
                return;
            }

            // The built-in analyzers read the census only when completing, after it has seen every record.
            try
            {
                _census?.Observe(kind, resource);
            }
            catch (Exception exception)
            {
                throw Fault(record, "the stay census", exception);
            }

            foreach (IModelSectionAnalyzer analyzer in _analyzers)
            {
                try
                {
                    analyzer.Observe(kind, resource);
                }
                catch (Exception exception)
                {
                    throw Fault(record, $"analyzer '{analyzer.Section}'", exception);
                }
            }
        }
    }

    /// <summary>
    /// Completes every analyzer in registration order and returns the learned model layer, with every object's keys
    /// ordinal-sorted and only publishable support. Call once.
    /// </summary>
    /// <exception cref="InvalidDataException">An analyzer failed while completing with a data error (<see cref="InvalidDataException"/>,
    /// <see cref="JsonException"/> or <see cref="FormatException"/>). The message names the analyzer and carries the
    /// analyzer's own message only when it threw <see cref="InvalidDataException"/>; otherwise it gives just the exception's
    /// type, because that exception's message may quote corpus values. The learner faults.</exception>
    /// <exception cref="LearnerInternalException">An analyzer failed while completing with any other exception: a defect of
    /// the learner, not of the corpus. The learner faults.</exception>
    /// <exception cref="InvalidOperationException">The learner has already completed or faulted; or an analyzer broke its
    /// output contract (did not record its section's support, wrote outside its section or wrote a non-finite number), also
    /// a defect of the learner, after which the learner faults.</exception>
    public JsonObject Complete() => PublishedSupport.Of(CompleteExact());

    /// <summary>
    /// As <see cref="Complete"/>, with the exact counts in <c>support</c> a verifier needs: each cell's patients and records,
    /// the records of every oddity, and <c>{records, references, unresolvedRecords, unresolvedRecordsByResourceType}</c> of the
    /// corpus, where <c>references</c> counts <c>{"&lt;path&gt;": {total, resolved}}</c> over every record, resolved or not.
    /// They disclose groups the layer suppresses, so this layer is never written out.
    /// </summary>
    internal JsonObject CompleteExact()
    {
        ThrowUnlessOpen();
        try
        {
            var model = new JsonObject();
            JsonObject support = CorpusSupport();
            foreach (IModelSectionAnalyzer analyzer in _analyzers)
            {
                // Each analyzer writes into its own object, so it can neither see nor overwrite another's output.
                var output = new JsonObject();
                try
                {
                    analyzer.Complete(output, _options);
                }
                catch (Exception exception)
                {
                    // As in Observe, an arbitrary message may quote corpus values, so only its type is reported.
                    throw exception switch
                    {
                        InvalidDataException => new InvalidDataException($"analyzer '{analyzer.Section}': {exception.Message}", exception),
                        _ when IsDataError(exception) => new InvalidDataException($"analyzer '{analyzer.Section}' failed while completing ({exception.GetType().Name}).", exception),
                        _ => new LearnerInternalException($"analyzer '{analyzer.Section}' completing", exception),
                    };
                }

                (JsonNode? section, JsonObject sectionSupport) = TakeOutput(output, analyzer.Section);
                if (section is not null)
                {
                    model[analyzer.Section] = section;
                }

                support[analyzer.Section] = sectionSupport;
            }

            model[ModelVersionProperty] = ModelValidator.SupportedModelVersion;
            model[FlavorProperty] = CohortInfo.FlavorName;
            model[SectionSupport.SupportProperty] = support;

            // Reparsed so callers get plain JSON values, exactly as if they had read the layer from a file.
            var learned = (JsonObject)JsonNode.Parse(Sorted(model)!.ToJsonString())!;
            _state = State.Completed;
            return learned;
        }
        catch
        {
            _state = State.Faulted;
            throw;
        }
    }

    /// <summary>
    /// Creates a learner for a sample verified against <paramref name="expected"/> (<see cref="Verification.ModelVerifier"/>):
    /// as the public constructor, except that panels are only ever weighed over the expected model's panels, never
    /// derived, so a sample whose draws fall mostly on thin panels still yields panels named and composed as the model's,
    /// that a code too thin for the fault census to know its own system is held to the one the model declares for it, that
    /// ICU stays and doses are taken as recorded, cut by the discharge as the engine cuts them, not as drawn, and that the
    /// exact support counts the patients with each drug and each of the model's compounds.
    /// </summary>
    internal static ModelLearner ForVerification(KindMap kinds, LearnOptions options, CohortModel expected) =>
        new(kinds, options, expected ?? throw new ArgumentNullException(nameof(expected)), forVerification: true);

    // The section analyzers, in the order they observe and complete; the order is part of the learned output's contract.
    private static IReadOnlyList<IModelSectionAnalyzer> BuiltInAnalyzers(StayCensus census, FaultCensus faults, LearnOptions options, CohortModel baseModel, bool forVerification)
    {
        var items = new ItemAnalyzer(options, faults, forVerification ? baseModel.Items.Compound : null);
        return
        [
            new PopulationAnalyzer(census),
            new TimelineAnalyzer(census),
            new TopologyAnalyzer(census, asObserved: forVerification),
            new VolumeAnalyzer(census),
            items,
            new ChainAnalyzer(forVerification ? null : new DoseCuts(census, items, baseModel.Items.Drug)),
            new PanelAnalyzer(baseModel.Panels, faults, items, derivePanels: !forVerification),
            new BaselineAnalyzer(faults),
            new MessinessAnalyzer(faults),
        ];
    }

    private static FaultCensus FaultsFor(LearnOptions options) => new(options);

    // The census for a layer over baseModel, which knows the local code system its engine writes fallbacks in. Verifying a
    // sample of baseModel, the census also holds a code too thin to know its own system to the one the model declares,
    // which the engine wrote; a corpus's codes owe nothing to a base model's declarations.
    private static FaultCensus FaultsFor(LearnOptions options, CohortModel baseModel, bool forVerification)
    {
        return new FaultCensus(
            options, baseModel.Canonicals.GetValueOrDefault(CohortShapes.LocalCodeSystemKey), declared: forVerification ? baseModel.Items : null);
    }

    private static string ResourceTypeOf(CorpusRecord record, JsonElement resource)
    {
        if (resource.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(record, $"Expected a JSON object (a FHIR resource) but found {resource.ValueKind}.");
        }

        return resource.TryGetProperty("resourceType", out JsonElement type)
            && type.ValueKind == JsonValueKind.String
            && type.GetString() is { } name
            && FhirReference.IsResourceTypeName(name)
                ? name
                : throw Invalid(record, "The resource has no resourceType naming a FHIR resource type.");
    }

    // Returns copies of output[section] (absent when the analyzer learned nothing) and output.support[section], and
    // rejects anything else the analyzer wrote.
    private static (JsonNode? Section, JsonObject Support) TakeOutput(JsonObject output, string section)
    {
        foreach ((string key, _) in output)
        {
            if (key != section && key != SectionSupport.SupportProperty)
            {
                throw new InvalidOperationException(
                    $"The analyzer for section '{section}' wrote '{key}'; it may write only '{section}' and support.{section}.");
            }
        }

        JsonObject? support = output[SectionSupport.SupportProperty] as JsonObject;
        foreach ((string key, _) in support ?? new JsonObject())
        {
            if (key != section)
            {
                throw new InvalidOperationException(
                    $"The analyzer for section '{section}' wrote support.{key}; it may write only support.{section}.");
            }
        }

        bool recorded = support?[section] is JsonObject entry
            && IsCount(entry[SectionSupport.PatientsProperty])
            && IsCount(entry[SectionSupport.RecordsProperty])
            && IsCount(entry[SectionSupport.SuppressedCellsProperty]);
        if (!recorded)
        {
            throw new InvalidOperationException(
                $"The analyzer for section '{section}' did not record support.{section} as {{patients, records, suppressedCells}}.");
        }

        // A learned model must never carry NaN or an infinity, which JSON cannot even write.
        RejectNonFinite(output, ModelPath.Root, section);
        return (output[section]?.DeepClone(), (JsonObject)support![section]!.DeepClone());

        // Analyzers may write any CLR number, so the check reads the JSON text: digits only is a non-negative integer.
        static bool IsCount(JsonNode? node) =>
            node is JsonValue value
            && value.GetValueKind() == JsonValueKind.Number
            && long.TryParse(value.ToJsonString(), NumberStyles.None, CultureInfo.InvariantCulture, out _);
    }

    private static void RejectNonFinite(JsonNode? node, string path, string section)
    {
        switch (node)
        {
            case JsonObject jsonObject:
                foreach ((string name, JsonNode? value) in jsonObject)
                {
                    RejectNonFinite(value, ModelPath.Property(path, name), section);
                }

                break;
            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    RejectNonFinite(array[i], ModelPath.Index(path, i), section);
                }

                break;
            case JsonValue value when (value.TryGetValue(out double number) && !double.IsFinite(number))
                || (value.TryGetValue(out float single) && !float.IsFinite(single)):
                throw new InvalidOperationException($"The analyzer for section '{section}' wrote a non-finite number at {path}.");
        }
    }

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject jsonObject => new JsonObject(
            jsonObject.OrderBy(property => property.Key, StringComparer.Ordinal)
                .Select(property => KeyValuePair.Create(property.Key, Sorted(property.Value)))),
        JsonArray array => new JsonArray([.. array.Select(Sorted)]),
        _ => node?.DeepClone(),
    };

    private static InvalidDataException Invalid(CorpusRecord record, string message, Exception? inner = null) =>
        new($"{record.SourceName}:{record.LineNumber}: {message}", inner);

    // Data errors (the corpus is wrong) as opposed to internal ones (the learner is wrong).
    private static bool IsDataError(Exception exception) => exception is InvalidDataException or JsonException or FormatException;

    // Earlier observers have counted the record and later ones have not, so the learner is inconsistent and faults. A data
    // error is the record's, located at its line; any other exception is the learner's own defect. Unlike
    // InvalidDataException, an arbitrary message may quote corpus values, so only its type is reported; the original stays
    // as the inner exception.
    private Exception Fault(CorpusRecord record, string observer, Exception exception)
    {
        _state = State.Faulted;
        return exception switch
        {
            InvalidDataException => Invalid(record, exception.Message, exception),
            _ when IsDataError(exception) => Invalid(record, $"{observer} failed ({exception.GetType().Name}).", exception),
            _ => new LearnerInternalException($"{observer} observing {record.SourceName}:{record.LineNumber}", exception),
        };
    }

    private bool TryResolve(CorpusRecord record, string resourceType, JsonElement resource, out ResourceKind kind)
    {
        bool resolved = false;
        kind = default;
        if (resource.TryGetProperty("meta", out JsonElement meta))
        {
            if (meta.ValueKind != JsonValueKind.Object)
            {
                throw Invalid(record, "meta must be an object.");
            }

            if (meta.TryGetProperty("profile", out JsonElement profiles))
            {
                if (profiles.ValueKind != JsonValueKind.Array)
                {
                    throw Invalid(record, "meta.profile must be an array of canonical URLs.");
                }

                // The first mapped profile in array order wins; every entry is still checked.
                foreach (JsonElement profile in profiles.EnumerateArray())
                {
                    if (profile.ValueKind != JsonValueKind.String)
                    {
                        throw Invalid(record, "meta.profile must be an array of canonical URLs.");
                    }

                    if (!resolved && _kinds.TryResolve(resourceType, profile.GetString(), sourceFileStem: null, out ResourceKind byProfile))
                    {
                        resolved = true;
                        kind = byProfile;
                    }
                }
            }
        }

        return resolved || _kinds.TryResolve(resourceType, profile: null, FileStemOf(record.SourceName), out kind);
    }

    // Records arrive file by file, so the stem is computed once per source rather than per record.
    private string FileStemOf(string sourceName)
    {
        if (!string.Equals(sourceName, _lastSourceName, StringComparison.Ordinal))
        {
            _lastFileStem = KindMap.FileStemOf(sourceName);
            _lastSourceName = sourceName;
        }

        return _lastFileStem;
    }

    private JsonObject CorpusSupport()
    {
        var byResourceType = new JsonObject();
        foreach ((string resourceType, long count) in _unresolvedByResourceType)
        {
            byResourceType[resourceType] = count;
        }

        return new JsonObject
        {
            [BasisProperty] = LearnedBasis,
            [MinPatientsPerCellProperty] = _options.MinPatientsPerCell,
            [SectionSupport.PatientsProperty] = _corpus.Patients,
            [SectionSupport.RecordsProperty] = _corpus.Records,
            [UnresolvedRecordsProperty] = _unresolvedRecords,
            [UnresolvedRecordsByResourceTypeProperty] = byResourceType,
            [ReferencesProperty] = ReferencesJson(),
        };
    }

    private JsonObject ReferencesJson()
    {
        var paths = new JsonObject();
        foreach ((string path, (long total, long resolved)) in _references.Paths)
        {
            paths[path] = new JsonObject { [TotalProperty] = total, [ResolvedProperty] = resolved };
        }

        return paths;
    }

    private void ThrowUnlessOpen()
    {
        if (_state != State.Open)
        {
            throw new InvalidOperationException($"The learner has {(_state == State.Completed ? "completed" : "faulted")}; create a new one.");
        }
    }
}
