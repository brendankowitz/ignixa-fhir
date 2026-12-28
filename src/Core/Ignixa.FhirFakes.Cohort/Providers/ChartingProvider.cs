// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.DataQuality;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// Emits each stay's charting. Within the ICU stay: chart rounds (<c>volumes.chart</c>, each charting every
/// <c>items.chart</c> entry), output rounds (<c>volumes.output</c>, every <c>items.output</c> entry, category <c>exam</c>)
/// and datetime events (<c>volumes.datetimeEvent</c>, a code of <c>items.datetimeEvent</c> valued by the time it
/// happened, category <c>procedure</c>), referencing the ICU encounter. Within the ED visit: triage assessments
/// (<c>volumes.edTriage</c>, every <c>items.edTriage</c> entry, category <c>survey</c>) and vital-sign rounds
/// (<c>volumes.edVitalSigns</c>, every <c>items.edVitalSigns</c> entry, category <c>vital-signs</c>), referencing the ED
/// encounter. An absent volume group or an empty catalog emits nothing of its kind. Quantity values follow
/// <c>fidelity.charting</c> (<see cref="ValueProcess"/>): each round is its catalog's item group. Its blood
/// pressures are correlated and ordered in every tier (<see cref="BloodPressureGroup"/>); no other items are correlated (the
/// model has no correlation section for charting; <c>panels</c> are lab panels), so the <c>correlated</c> tier adds only AR(1)
/// chains over a segment's rounds, in time order (effective instant, then round index).
/// </summary>
/// <remarks>
/// <para>
/// ICU kinds are keyed by the bin of the ICU duration (<c>IcuEnd − IcuStart</c> in days, binned by the same
/// <see cref="LosBinner"/> over <c>topology.losBins</c> as hospital stays), not by the hospital stay's bin, so
/// charting scales with ICU time; ED kinds by the bin of the stay the visit leads to, like every ED volume. Both follow
/// <see cref="VolumeGroupDefinition"/>, which the learner counts observed rounds by.
/// </para>
/// <para>
/// Every round or event happens at a uniform instant within its segment; a datetime event is charted at such an instant
/// and happened at a uniform instant between the ICU start and its charting. Output is in round-index order, not
/// chronological: round <c>n</c> keeps its draws whatever the count, so thinning by density removes trailing rounds
/// without moving the rest; under the <c>independent</c> and <c>baseline</c> tiers the remaining values are unchanged too,
/// but under <c>correlated</c> a value depends on the rounds charted before it, so thinning changes quantity values (never
/// times or ids). Consumers that need time order sort by <c>effectiveDateTime</c>.
/// </para>
/// <para>
/// Standard shapes (FHIR R4 Observation; every share authored, see <c>default-model.sources.md</c>): each round, and each
/// datetime event, is <c>issued</c> once, a uniform instant <see cref="ValidationLagMinSeconds"/> to
/// <see cref="ValidationLagMaxSeconds"/> after it is charted, when the nurse validates it. A share
/// (<see cref="ReferenceRangeShare"/>) of ICU chart rounds carries each item's model reference range as
/// <c>referenceRange</c>, in the value's unit. A share (<see cref="HeartRhythmShare"/>) of ICU chart rounds also charts the
/// heart rhythm (LOINC 8884-9, category <c>exam</c>) as <c>valueString</c>, and every triage assessment the chief
/// complaint (LOINC 8661-1), unless the catalog itself has that code. A share (<see cref="EdVitalSignsNotPerformedShare"/>) of ED vital-sign results
/// is not performed: <c>cancelled</c>, with <c>dataAbsentReason</c> <c>not-performed</c> instead of a value. A text result carries
/// the status and duplicate faults its kind can carry, a duplicate identifier with a re-picked text; a result not performed
/// carries no value fault, and its duplicate identifier is a performed measurement.
/// </para>
/// <para>
/// Draws: each kind's count scope at slot = stay ordinal and its per-round scopes at
/// <see cref="PatientContext.Slot"/>(stay, round), the issued, range and text decisions included. ICU chart values use the
/// item's code as named scope (unchanged since the first engine), the other catalogs' values a catalog-qualified name such
/// as <c>edVitalSigns:8867-4</c>, so the ED and ICU heart rates draw independently; the <c>baseline</c> and
/// <c>correlated</c> tiers draw from those names prefixed <c>baseline:</c> and <c>latent:</c>, baselines at slot 0. Whether
/// an ED vital sign is performed draws from the named scope <c>absent:edVitalSigns:{code}</c>. Ids and identifiers:
/// <c>stay:{o}:chart:{n}:{code}</c>, <c>stay:{o}:output:{n}:{code}</c>, <c>stay:{o}:datetime:{n}</c>,
/// <c>stay:{o}:ed-triage:{n}:{code}</c>, <c>stay:{o}:ed-vitals:{n}:{code}</c>, a text result's under its own code; a
/// result's duplicates (<see cref="GraphFaults"/>) follow it with the ids of its key plus <c>#dup</c> or <c>#dupid</c> and
/// its identifier.
/// </para>
/// </remarks>
internal sealed class ChartingProvider : ICohortProvider
{
    /// <summary>The fewest seconds after charting a round or event is issued.</summary>
    internal const long ValidationLagMinSeconds = 60;

    /// <summary>The most seconds after charting a round or event is issued.</summary>
    internal const long ValidationLagMaxSeconds = 3600;

    /// <summary>The share of ICU chart rounds that carry their items' reference ranges.</summary>
    internal const double ReferenceRangeShare = 0.2;

    /// <summary>The share of ICU chart rounds that also chart the heart rhythm as text.</summary>
    internal const double HeartRhythmShare = 0.1;

    /// <summary>The share of ED vital-sign results that are not performed.</summary>
    internal const double EdVitalSignsNotPerformedShare = 0.02;

    private const ulong ChartCountScope = 1;
    private const ulong ChartTimeScope = 2;
    private const ulong OutputCountScope = 3;
    private const ulong OutputTimeScope = 4;
    private const ulong DatetimeCountScope = 5;
    private const ulong DatetimeCodeScope = 6;
    private const ulong DatetimeChartedScope = 7;
    private const ulong DatetimeValueScope = 8;
    private const ulong EdTriageCountScope = 9;
    private const ulong EdTriageTimeScope = 10;
    private const ulong EdVitalSignsCountScope = 11;
    private const ulong EdVitalSignsTimeScope = 12;
    private const ulong ChartIssuedScope = 13;
    private const ulong OutputIssuedScope = 14;
    private const ulong EdTriageIssuedScope = 15;
    private const ulong EdVitalSignsIssuedScope = 16;
    private const ulong DatetimeIssuedScope = 17;
    private const ulong ChartRangeScope = 18;
    private const ulong ChartRhythmScope = 19;
    private const ulong EdTriageComplaintScope = 20;

    // Authored, illustrative ICU rhythm mix: mostly sinus, atrial fibrillation in about one in seven.
    private static readonly (string Code, string Display, double Weight)[] HeartRhythmTexts =
    [
        ("Sinus rhythm", "Sinus rhythm", 0.55),
        ("Sinus tachycardia", "Sinus tachycardia", 0.18),
        ("Atrial fibrillation", "Atrial fibrillation", 0.14),
        ("Sinus bradycardia", "Sinus bradycardia", 0.07),
        ("Paced rhythm", "Paced rhythm", 0.04),
        ("Atrial flutter", "Atrial flutter", 0.02),
    ];

    // Authored, illustrative complaints of ED patients who are admitted.
    private static readonly (string Code, string Display, double Weight)[] ChiefComplaintTexts =
    [
        ("Shortness of breath", "Shortness of breath", 0.16),
        ("Chest pain", "Chest pain", 0.14),
        ("Abdominal pain", "Abdominal pain", 0.14),
        ("Fever", "Fever", 0.10),
        ("Weakness", "Weakness", 0.10),
        ("Altered mental status", "Altered mental status", 0.09),
        ("Fall", "Fall", 0.09),
        ("Syncope", "Syncope", 0.06),
        ("Nausea and vomiting", "Nausea and vomiting", 0.06),
        ("Headache", "Headache", 0.06),
    ];

    private static readonly CodedValue NotPerformed = new("not-performed", "Not Performed");

    private readonly Rounds? _chart;
    private readonly Rounds? _output;
    private readonly Rounds? _edTriage;
    private readonly Rounds? _edVitalSigns;
    private readonly DatetimeObservationEmitter _datetimeEmitter;
    private readonly StayVolume? _datetimeEvents;

    // Built exactly when its volume group is set: validation guarantees it then has a positively weighted code.
    private readonly CodedCatalog? _datetimeCodes;

    private readonly bool _edEndsBeforeAdmission;

    public ChartingProvider(CohortShapes shapes, CohortModel model)
    {
        ItemsSection items = model.Items;
        _edEndsBeforeAdmission = model.Quirks.AppliesEdEndsBeforeAdmission;
        var values = new RoundValues(ValueProcess.ParseTier(model.Fidelity.Charting), model.Baselines);
        _chart = Rounds.Create(
            ResourceKind.IcuChartObservation,
            shapes.Chart,
            StayVolume.Create(model, VolumeGroupDefinition.Chart),
            "chart",
            items.Chart,
            new RoundScopes(ChartCountScope, ChartTimeScope, ChartIssuedScope),
            "chart",
            qualifyScopes: false,
            values,
            new RoundShapes(
                new TextItem("8884-9", "Heart rate rhythm", HeartRhythmShare, ChartRhythmScope, HeartRhythmTexts, Category: "exam"),
                ReferenceRangeShare,
                ChartRangeScope,
                AbsentShare: 0));
        _output = Rounds.Create(
            ResourceKind.IcuOutputObservation,
            shapes.IcuOutput,
            StayVolume.Create(model, VolumeGroupDefinition.Output),
            "output",
            items.Output,
            new RoundScopes(OutputCountScope, OutputTimeScope, OutputIssuedScope),
            "output",
            qualifyScopes: true,
            values,
            RoundShapes.None);
        _edTriage = Rounds.Create(
            ResourceKind.EdObservation,
            shapes.EdTriage,
            StayVolume.Create(model, VolumeGroupDefinition.EdTriage),
            "edTriage",
            items.EdTriage,
            new RoundScopes(EdTriageCountScope, EdTriageTimeScope, EdTriageIssuedScope),
            "ed-triage",
            qualifyScopes: true,
            values,
            RoundShapes.None with
            {
                Text = new TextItem("8661-1", "Chief complaint - Reported", 1, EdTriageComplaintScope, ChiefComplaintTexts),
            });
        _edVitalSigns = Rounds.Create(
            ResourceKind.EdVitalSignsObservation,
            shapes.EdVitalSigns,
            StayVolume.Create(model, VolumeGroupDefinition.EdVitalSigns),
            "edVitalSigns",
            items.EdVitalSigns,
            new RoundScopes(EdVitalSignsCountScope, EdVitalSignsTimeScope, EdVitalSignsIssuedScope),
            "ed-vitals",
            qualifyScopes: true,
            values,
            RoundShapes.None with { AbsentShare = EdVitalSignsNotPerformedShare });

        _datetimeEmitter = new DatetimeObservationEmitter(shapes.IcuDatetime);
        _datetimeEvents = StayVolume.Create(model, VolumeGroupDefinition.DatetimeEvent);
        _datetimeCodes = _datetimeEvents is null ? null : CodedCatalog.Create(items.DatetimeEvent, "$.items.datetimeEvent");
    }

    /// <summary>The heart rhythms an ICU chart round may chart as text.</summary>
    internal static IReadOnlyList<string> HeartRhythms { get; } = [.. HeartRhythmTexts.Select(text => text.Display)];

    /// <summary>The chief complaints a triage assessment may record as text.</summary>
    internal static IReadOnlyList<string> ChiefComplaints { get; } = [.. ChiefComplaintTexts.Select(text => text.Display)];

    public int ProviderId => ProviderIds.Charting;

    public string Name => "charting";

    public void Generate(PatientContext patient, IResourceWriter writer)
    {
        foreach (StaySkeleton stay in patient.Skeleton.Stays)
        {
            if (stay.EdArrivalEpoch is { } edArrival && stay.EdDepartEpoch is { } edDepart && (_edTriage is not null || _edVitalSigns is not null))
            {
                string edEncounterId = EncountersProvider.EdEncounterId(patient, stay.Ordinal);
                long edEnd = EncountersProvider.EdEnd(patient, stay.Ordinal, edArrival, edDepart, _edEndsBeforeAdmission);
                _edTriage?.Write(patient, writer, ProviderId, stay, edArrival, edEnd, edEncounterId);
                _edVitalSigns?.Write(patient, writer, ProviderId, stay, edArrival, edEnd, edEncounterId);
            }

            if (stay.IcuStartEpoch is { } icuStart && stay.IcuEndEpoch is { } icuEnd && (_chart is not null || _output is not null || _datetimeEvents is not null))
            {
                string icuEncounterId = EncountersProvider.IcuEncounterId(patient, stay.Ordinal);
                _chart?.Write(patient, writer, ProviderId, stay, icuStart, icuEnd, icuEncounterId);
                _output?.Write(patient, writer, ProviderId, stay, icuStart, icuEnd, icuEncounterId);
                WriteDatetimeEvents(patient, writer, stay, icuStart, icuEnd, icuEncounterId);
            }
        }
    }

    // The instant a result charted at effective is issued for draw u.
    private static long Issued(long effective, double u) =>
        StayVolume.Within(effective + ValidationLagMinSeconds, effective + ValidationLagMaxSeconds, u);

    private void WriteDatetimeEvents(PatientContext patient, IResourceWriter writer, StaySkeleton stay, long icuStart, long icuEnd, string encounterId)
    {
        if (_datetimeEvents is null)
        {
            return;
        }

        CodedCatalog codes = _datetimeCodes!;
        int ordinal = stay.Ordinal;
        int count = _datetimeEvents.Count(stay, patient.Uniform(ProviderId, DatetimeCountScope, (ulong)ordinal));
        for (int n = 0; n < count; n++)
        {
            ulong slot = PatientContext.Slot(ordinal, n);
            int code = codes.Pick(patient.Uniform(ProviderId, DatetimeCodeScope, slot));
            long charted = StayVolume.Within(icuStart, icuEnd, patient.Uniform(ProviderId, DatetimeChartedScope, slot));
            string key = string.Create(CultureInfo.InvariantCulture, $"stay:{ordinal}:datetime:{n}");
            var values = new DatetimeObservationValues(
                Id: patient.Id(ResourceKind.IcuProcedureDatetimeObservation, key),
                IdentifierValue: patient.Identifier(ResourceKind.IcuProcedureDatetimeObservation, [ordinal, n]),
                Code: codes.Code(code),
                Display: codes.Display(code),
                PatientId: patient.PatientId,
                EncounterId: encounterId,
                EffectiveEpoch: charted,
                ValueEpoch: StayVolume.Within(icuStart, charted, patient.Uniform(ProviderId, DatetimeValueScope, slot)),
                System: codes.System(code),
                IssuedEpoch: Issued(charted, patient.Uniform(ProviderId, DatetimeIssuedScope, slot)));
            _datetimeEmitter.Write(in values, patient.Output);
            patient.Commit(ResourceKind.IcuProcedureDatetimeObservation, writer);
        }
    }

    // What every catalog's values are drawn under: the provider's tier and the model's baselines.
    private sealed record RoundValues(FidelityTier Tier, IReadOnlyDictionary<string, BaselineSpec> Baselines);

    // A kind's per-stay count scope and its per-round time and issued scopes.
    private readonly record struct RoundScopes(ulong Count, ulong Time, ulong Issued);

    // An authored text-valued item a round charts with the given share, drawn from its vocabulary by one draw of Scope, in
    // its own observation category (an observation-category code) or, when null, its kind's.
    private sealed record TextItem(string Code, string Display, double Share, ulong Scope, WeightedCodes Values, IReadOnlyList<string> Texts, string? Category)
    {
        public TextItem(
            string code, string display, double share, ulong scope, (string Code, string Display, double Weight)[] texts, string? Category = null)
            : this(code, display, share, scope, new WeightedCodes($"text item {code}", texts), [.. texts.Select(entry => entry.Display)], Category)
        {
        }

        // The text draw u picks, or the vocabulary's next one when it would repeat original, so a copy always differs.
        public string Redrawn(double u, string original)
        {
            string picked = Values.Pick(u).Display;
            if (picked != original)
            {
                return picked;
            }

            int index = 0;
            while (Texts[index] != original)
            {
                index++;
            }

            return Texts[(index + 1) % Texts.Count];
        }
    }

    // The standard shapes a kind adds around its values: an optional text item, the share of rounds carrying reference
    // ranges (decided by RangeScope), and the share of results not performed.
    private sealed record RoundShapes(TextItem? Text, double RangeShare, ulong RangeScope, double AbsentShare)
    {
        public static RoundShapes None { get; } = new(Text: null, RangeShare: 0, RangeScope: 0, AbsentShare: 0);
    }

    // One quantity-valued kind charted in rounds: each round happens at one instant and charts every item of its catalog.
    // The round is the items' group: under the correlated tier they chain by AR(1).
    private sealed class Rounds
    {
        private readonly ResourceKind _kind;
        private readonly ChartObservationEmitter _emitter;

        // Writes the text item: the kind's emitter, or one in the text item's own category.
        private readonly ChartObservationEmitter _textEmitter;
        private readonly StayVolume _volume;
        private readonly ItemGroup _items;
        private readonly ItemGroup[] _baselineGroups;
        private readonly FidelityTier _tier;
        private readonly RoundScopes _scopes;
        private readonly string _tag;
        private readonly RoundShapes _shapes;

        // Per item, the named scope deciding whether a result is performed; null when every result is.
        private readonly ulong[]? _absentScopes;

        // Which graph faults the catalogue lets this kind carry, so unrated forms are never asked for.
        private readonly bool _exactDuplicates;
        private readonly bool _duplicateIdentifiers;
        private readonly bool _corrected;

        private Rounds(
            ResourceKind kind,
            ChartShape shape,
            StayVolume volume,
            ItemGroup items,
            FidelityTier tier,
            RoundScopes scopes,
            string tag,
            RoundShapes shapes,
            ulong[]? absentScopes)
        {
            _kind = kind;
            _emitter = new ChartObservationEmitter(shape);
            _textEmitter = shapes.Text?.Category is { } category ? new ChartObservationEmitter(shape with { Category = category }) : _emitter;
            _volume = volume;
            _items = items;
            _baselineGroups = [.. Enumerable.Repeat(items, items.Items.Length)];
            _tier = tier;
            _scopes = scopes;
            _tag = tag;
            _shapes = shapes;
            _absentScopes = absentScopes;
            _exactDuplicates = FaultCatalogue.AppliesTo(FaultKind.ExactDuplicate, kind);
            _duplicateIdentifiers = FaultCatalogue.AppliesTo(FaultKind.DuplicateIdentifier, kind);
            _corrected = FaultCatalogue.AppliesTo(FaultKind.CorrectedStatus, kind);
        }

        // Null when the volume group is absent or the catalog empty. With qualifyScopes, item values draw from
        // "{catalog}:{code}" rather than the code, so catalogs sharing codes stay independent. A text item whose code the
        // catalog already has is left out: the catalog owns the code, and its ids.
        public static Rounds? Create(
            ResourceKind kind,
            ChartShape shape,
            StayVolume? volume,
            string catalog,
            IReadOnlyDictionary<string, ItemSpec> items,
            RoundScopes scopes,
            string tag,
            bool qualifyScopes,
            RoundValues values,
            RoundShapes shapes)
        {
            if (volume is null || items.Count == 0)
            {
                return null;
            }

            string catalogPath = ModelPath.Property("$.items", catalog);
            MeasuredItem[] measured =
            [
                .. items.Select((item, index) => MeasuredItem.Create(
                    item.Key,
                    item.Value,
                    ModelPath.Property(catalogPath, item.Key),
                    index,
                    values.Baselines.GetValueOrDefault(item.Key),
                    qualifyScopes ? $"{catalog}:{item.Key}" : null)),
            ];
            ulong[]? absentScopes = shapes.AbsentShare > 0 ? [.. measured.Select(item => PatientContext.NamedScope($"absent:{catalog}:{item.Code}"))] : null;
            RoundShapes kept = shapes.Text is { } text && items.ContainsKey(text.Code) ? shapes with { Text = null } : shapes;
            return new Rounds(kind, shape, volume, new ItemGroup(measured, correlation: null), values.Tier, scopes, tag, kept, absentScopes);
        }

        public void Write(PatientContext patient, IResourceWriter writer, int providerId, StaySkeleton stay, long from, long to, string encounterId)
        {
            int ordinal = stay.Ordinal;
            int rounds = _volume.Count(stay, patient.Uniform(providerId, _scopes.Count, (ulong)ordinal));
            if (rounds == 0)
            {
                return;
            }

            var effectiveAt = new long[rounds];
            for (int round = 0; round < rounds; round++)
            {
                effectiveAt[round] = StayVolume.Within(from, to, patient.Uniform(providerId, _scopes.Time, PatientContext.Slot(ordinal, round)));
            }

            var process = new ValueProcess(_tier, patient, providerId, ordinal, _baselineGroups, _baselineGroups.Length);
            process.Prepare(effectiveAt, _items);
            for (int round = 0; round < rounds; round++)
            {
                ulong slot = PatientContext.Slot(ordinal, round);
                long effective = effectiveAt[round];
                long issued = Issued(effective, patient.Uniform(providerId, _scopes.Issued, slot));
                bool ranged = _shapes.RangeShare > 0 && patient.Uniform(providerId, _shapes.RangeScope, slot) < _shapes.RangeShare;
                ReadOnlySpan<ScaledDecimal> sampled = process.Values(round, _items);
                for (int k = 0; k < sampled.Length; k++)
                {
                    MeasuredItem item = _items.Items[k];
                    bool absent = _absentScopes is not null && patient.Uniform(providerId, _absentScopes[k], slot) < _shapes.AbsentShare;
                    string key = string.Create(CultureInfo.InvariantCulture, $"stay:{ordinal}:{_tag}:{round}:{item.Code}");
                    string id = patient.Id(_kind, key);
                    var result = new ChartResult(item, patient.Identifier(_kind, [ordinal, round], item.Code), encounterId, effective, issued, ranged);
                    ResourceFaults faults = patient.Faults(_kind, key, id);
                    DecimalLiteral? written = WriteResult(patient, writer, in faults, id, in result, absent ? null : LeafFaults.Value(in faults, item, sampled[k]));

                    if (_exactDuplicates && faults.Adds(FaultKind.ExactDuplicate))
                    {
                        string copyId = patient.Id(_kind, key + GraphFaults.ExactDuplicateSuffix);
                        ResourceFaults copy = faults.Copy(FaultKind.ExactDuplicate, copyId);
                        WriteResult(patient, writer, in copy, copyId, in result, absent ? null : LeafFaults.Value(in copy, item, sampled[k]));
                    }

                    if (_duplicateIdentifiers && faults.Adds(FaultKind.DuplicateIdentifier))
                    {
                        string copyId = patient.Id(_kind, key + GraphFaults.DuplicateIdentifierSuffix);
                        ScaledDecimal redrawn = GraphFaults.Redrawn(in faults, item, written);
                        WriteResult(patient, writer, faults.Copy(FaultKind.DuplicateIdentifier, copyId), copyId, in result, redrawn);
                    }
                }

                if (_shapes.Text is { } text && patient.Uniform(providerId, text.Scope, slot) is var u && u < text.Share)
                {
                    WriteText(patient, writer, ordinal, round, text, text.Values.Pick(u / text.Share).Display, encounterId, effective, issued);
                }
            }
        }

        // Writes one result with its faults, the value already chosen (faulted, a duplicate identifier's re-drawn one, or
        // null for a result not performed), and returns that value.
        private DecimalLiteral? WriteResult(PatientContext patient, IResourceWriter writer, in ResourceFaults faults, string id, in ChartResult result, DecimalLiteral? value)
        {
            MeasuredItem item = result.Item;
            bool ranged = result.Ranged && (item.ReferenceLow.HasValue || item.ReferenceHigh.HasValue);

            // The unit labels whichever quantities are written; a result without a value or range has none to label.
            (string? unit, string? unitCode) = value.HasValue || ranged ? LeafFaults.Unit(in faults, item) : (item.Unit, item.UnitCode);
            var values = new ChartObservationValues(
                Id: id,
                IdentifierValue: result.IdentifierValue,
                Code: item.Code,
                Display: item.Display,
                PatientId: patient.PatientId,
                EncounterId: result.EncounterId,
                EffectiveEpoch: result.Effective,
                Value: value,
                Unit: unit,
                UnitCode: unitCode,
                Status: value is null ? ObservationStatus.Cancelled : Status(in faults),
                System: item.System,
                IssuedEpoch: result.Issued,
                DataAbsentReason: value.HasValue ? null : NotPerformed,
                ReferenceLow: ranged ? item.ReferenceLow : null,
                ReferenceHigh: ranged ? item.ReferenceHigh : null);
            _emitter.Write(in values, patient.Output);
            patient.Commit(_kind, writer);
            return value;
        }

        // The status of a performed result.
        private ObservationStatus Status(in ResourceFaults faults) =>
            _corrected && faults.Inject(FaultKind.CorrectedStatus) ? ObservationStatus.Corrected : ObservationStatus.Final;

        // Writes the round's text result, and the duplicates its kind can carry: an exact copy, and a duplicate identifier
        // whose text is re-picked by the fault's own draw (the next text of the vocabulary when it would repeat).
        private void WriteText(PatientContext patient, IResourceWriter writer, int ordinal, int round, TextItem text, string value, string encounterId, long effective, long issued)
        {
            string key = string.Create(CultureInfo.InvariantCulture, $"stay:{ordinal}:{_tag}:{round}:{text.Code}");
            string id = patient.Id(_kind, key);
            string identifier = patient.Identifier(_kind, [ordinal, round], text.Code);
            ResourceFaults faults = patient.Faults(_kind, key, id);
            Emit(in faults, id, value);
            if (_exactDuplicates && faults.Adds(FaultKind.ExactDuplicate))
            {
                string copyId = patient.Id(_kind, key + GraphFaults.ExactDuplicateSuffix);
                Emit(faults.Copy(FaultKind.ExactDuplicate, copyId), copyId, value);
            }

            if (_duplicateIdentifiers && faults.Adds(FaultKind.DuplicateIdentifier))
            {
                string copyId = patient.Id(_kind, key + GraphFaults.DuplicateIdentifierSuffix);
                Emit(faults.Copy(FaultKind.DuplicateIdentifier, copyId), copyId, text.Redrawn(faults.Draw(FaultKind.DuplicateIdentifier), value));
            }

            void Emit(in ResourceFaults faults, string resourceId, string written)
            {
                var values = new ChartObservationValues(
                    Id: resourceId,
                    IdentifierValue: identifier,
                    Code: text.Code,
                    Display: text.Display,
                    PatientId: patient.PatientId,
                    EncounterId: encounterId,
                    EffectiveEpoch: effective,
                    Value: null,
                    Unit: null,
                    Status: Status(in faults),
                    IssuedEpoch: issued,
                    ValueString: written);
                _textEmitter.Write(in values, patient.Output);
                patient.Commit(_kind, writer);
            }
        }
    }

    // What a round's result of one item shares with its copies.
    private readonly record struct ChartResult(MeasuredItem Item, string IdentifierValue, string EncounterId, long Effective, long Issued, bool Ranged);
}
