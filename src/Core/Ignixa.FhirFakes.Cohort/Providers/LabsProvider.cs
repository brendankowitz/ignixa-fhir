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
/// Emits lab draws for each hospital stay: the draw count comes from <c>volumes.lab</c> for the stay's LOS
/// bin times its density; each draw is one blood specimen collected at a uniform instant within the stay,
/// runs one panel picked by <c>panels.*.weight</c>, and yields one observation per panel item, effective at
/// collection and referencing the hospital encounter. Values follow <c>fidelity.labs</c> (<see cref="ValueProcess"/>): the
/// panel is a draw's item group, correlated by <c>panels.*.correlation</c> under the <c>correlated</c> tier.
/// </summary>
/// <remarks>
/// <para>
/// Output is in draw-index order, not chronological: draw <c>d</c> keeps its draws whatever the count, so
/// thinning by density removes trailing draws without moving the rest; under the <c>independent</c> and <c>baseline</c>
/// tiers the remaining values are unchanged too. Under <c>correlated</c> an item's AR(1) chain runs over the stay's draws
/// that measure it in time order (collection instant, then draw index), so a value depends on the draws collected before
/// it and thinning changes values (never times, panels, ids or specimens). Consumers that need time order sort by
/// collection or effective time.
/// </para>
/// <para>
/// Standard shapes (FHIR R4 Observation; every share authored, see <c>default-model.sources.md</c>): a draw's results are
/// <c>issued</c> together, a uniform instant <see cref="TurnaroundMinSeconds"/> to <see cref="TurnaroundMaxSeconds"/> after
/// collection. A share (<see cref="RejectedSpecimenShare"/>) of draws is rejected by the laboratory: each of its results is
/// <c>cancelled</c>, never corrected, and written with <c>dataAbsentReason</c> <c>not-performed</c> and the note <see cref="RejectedSpecimenNote"/> instead of a
/// value and interpretation, unless a placeholder replaces the reason (the placeholder fault wins, as it does over a value).
/// </para>
/// <para>
/// Draws: <see cref="CountScope"/> at slot = stay ordinal; <see cref="TimeScope"/>, <see cref="PanelScope"/>,
/// <see cref="IssuedScope"/> and <see cref="RejectedScope"/> at <see cref="PatientContext.Slot"/>(stay, draw); item values
/// at the item's named scopes (<see cref="MeasuredItem"/>) and the same slot, baselines at slot 0.
/// Ids and identifiers: specimen <c>stay:{o}:lab:{d}</c>, observation <c>stay:{o}:lab:{d}:obs:{code}</c>; an observation's
/// duplicates (<see cref="GraphFaults"/>) follow it with the ids of that key plus <c>#dup</c> or <c>#dupid</c> and its identifier.
/// </para>
/// <para>
/// Overlay episodes (<see cref="Episode"/>) rescale the value of each result of a modulated item collected at or after the
/// episode's anchor within the stay by <see cref="EpisodeLab.Factor"/> (factors of several episodes multiply), then round it to
/// the item's decimals again; the interpretation follows the rescaled value. They make no draw.
/// </para>
/// </remarks>
internal sealed class LabsProvider : ICohortProvider
{
    /// <summary>The fewest seconds after collection a draw's results are issued.</summary>
    internal const long TurnaroundMinSeconds = 1800;

    /// <summary>The most seconds after collection a draw's results are issued.</summary>
    internal const long TurnaroundMaxSeconds = 14_400;

    /// <summary>The share of lab draws the laboratory rejects, leaving each result not performed.</summary>
    internal const double RejectedSpecimenShare = 0.005;

    /// <summary>The comment a result of a rejected draw carries.</summary>
    internal const string RejectedSpecimenNote = "Specimen rejected as unsuitable for testing; recollection requested.";

    private const ulong CountScope = 1;
    private const ulong TimeScope = 2;
    private const ulong PanelScope = 3;
    private const ulong IssuedScope = 4;
    private const ulong RejectedScope = 5;

    private const string SpecimenTypeCode = "BLD";
    private const string SpecimenTypeDisplay = "Whole blood";

    private static readonly CodedValue NotPerformed = new("not-performed", "Not Performed");

    private readonly SpecimenEmitter _specimenEmitter;
    private readonly LabObservationEmitter _observationEmitter;
    private readonly StayVolume? _volume;
    private readonly FidelityTier _tier;

    // Set exactly when _volume is: validation guarantees lab volumes come with a positively weighted panel.
    private readonly ICategoricalDistribution? _panelPicker;
    private readonly Dictionary<string, ItemGroup> _panels = new(StringComparer.Ordinal);

    // Per lab item, in ordinal code order: the panel whose correlation mixes its baseline, or a group of the item alone.
    private readonly ItemGroup[] _baselineGroups = [];
    private readonly int _largestPanel;

    // Per lab item, in item table order: the overlay episode trajectories applied to its results, or null for none.
    private readonly (Episode Episode, EpisodeLab Lab)[]?[] _trajectories = [];

    /// <param name="episodes">Overlay episodes whose lab trajectories modulate this provider's results; their items are in
    /// <c>items.lab</c> (<see cref="Operations.OverlaySelector"/> checks).</param>
    public LabsProvider(CohortShapes shapes, CohortModel model, IReadOnlyList<Episode> episodes)
    {
        LabShape shape = shapes.Lab;
        _specimenEmitter = new SpecimenEmitter(shape.SpecimenProfile, shape.SpecimenIdentifierSystem, shape.SpecimenTypeSystem);
        _observationEmitter = new LabObservationEmitter(shape, shapes.LocalCodeSystem);
        _tier = ValueProcess.ParseTier(model.Fidelity.Labs);
        _volume = StayVolume.Create(model, VolumeGroupDefinition.Lab);
        if (_volume is null)
        {
            return;
        }

        // Item table in the sorted catalog's order, so Index is a position here; the map only looks items up by code.
        MeasuredItem[] table =
        [
            .. model.Items.Lab.Select((entry, index) => MeasuredItem.Create(
                entry.Key, entry.Value, ModelPath.Property("$.items.lab", entry.Key), index, model.Baselines.GetValueOrDefault(entry.Key))),
        ];
        Dictionary<string, MeasuredItem> items = table.ToDictionary(item => item.Code, StringComparer.Ordinal);

        _baselineGroups = [.. table.Select(item => new ItemGroup([item], correlation: null))];
        _trajectories = new (Episode, EpisodeLab)[]?[table.Length];
        foreach (IGrouping<string, (Episode Episode, EpisodeLab Lab)> byItem in episodes
            .SelectMany(episode => episode.Labs.Select(lab => (episode, lab)))
            .GroupBy(entry => entry.lab.Item, StringComparer.Ordinal))
        {
            _trajectories[items[byItem.Key].Index] = [.. byItem];
        }

        foreach ((string name, PanelSpec panel) in model.Panels)
        {
            CorrelationFactor? correlation = panel.Correlation is { } matrix
                ? CorrelationFactor.Create(matrix, panel.Items.Count, ModelPath.Property("$.panels", name) + ".correlation")
                : null;
            var group = new ItemGroup([.. panel.Items.Select(code => items[code])], correlation);
            _panels[name] = group;
            _largestPanel = Math.Max(_largestPanel, panel.Items.Count);

            // Validation lets an item into at most one panel with a correlation.
            if (correlation is not null)
            {
                foreach (MeasuredItem item in group.Items)
                {
                    _baselineGroups[item.Index] = group;
                }
            }
        }

        Dictionary<string, double> weights = model.Panels.ToDictionary(panel => panel.Key, panel => panel.Value.Weight, StringComparer.Ordinal);
        _panelPicker = DistributionFactory.CreateCategorical(
            new DistributionSpec(DistributionFactory.CategoricalFamily, Value: null, Knots: null, weights, Components: null), "$.panels");
    }

    public int ProviderId => ProviderIds.Labs;

    public string Name => "labs";

    public void Generate(PatientContext patient, IResourceWriter writer)
    {
        if (_volume is null)
        {
            return;
        }

        foreach (StaySkeleton stay in patient.Skeleton.Stays)
        {
            int draws = _volume.Count(stay, patient.Uniform(ProviderId, CountScope, (ulong)stay.Ordinal));
            if (draws == 0)
            {
                continue;
            }

            string encounterId = EncountersProvider.HospitalEncounterId(patient, stay.Ordinal);
            var collectedAt = new long[draws];
            var panels = new ItemGroup[draws];
            for (int draw = 0; draw < draws; draw++)
            {
                ulong slot = PatientContext.Slot(stay.Ordinal, draw);
                collectedAt[draw] = StayVolume.Within(stay.AdmitEpoch, stay.DischargeEpoch, patient.Uniform(ProviderId, TimeScope, slot));
                panels[draw] = _panels[_panelPicker!.Pick(patient.Uniform(ProviderId, PanelScope, slot))];
            }

            var process = new ValueProcess(_tier, patient, ProviderId, stay.Ordinal, _baselineGroups, _largestPanel);
            process.Prepare(collectedAt, panels);
            for (int draw = 0; draw < draws; draw++)
            {
                long collected = collectedAt[draw];
                ItemGroup panel = panels[draw];
                ReadOnlySpan<ScaledDecimal> values = process.Values(draw, panel);
                ulong slot = PatientContext.Slot(stay.Ordinal, draw);
                long issued = StayVolume.Within(collected + TurnaroundMinSeconds, collected + TurnaroundMaxSeconds, patient.Uniform(ProviderId, IssuedScope, slot));
                bool rejected = patient.Uniform(ProviderId, RejectedScope, slot) < RejectedSpecimenShare;

                string specimenKey = string.Create(CultureInfo.InvariantCulture, $"stay:{stay.Ordinal}:lab:{draw}");
                string specimenId = patient.Id(ResourceKind.LabSpecimen, specimenKey);
                ResourceFaults specimenFaults = patient.Faults(ResourceKind.LabSpecimen, specimenKey, specimenId);
                var specimen = new SpecimenValues(
                    specimenId,
                    patient.Identifier(ResourceKind.LabSpecimen, [stay.Ordinal, draw]),
                    SpecimenTypeCode,
                    SpecimenTypeDisplay,
                    patient.PatientId,
                    collected,
                    LeafFaults.Time(in specimenFaults));
                _specimenEmitter.Write(in specimen, patient.Output);
                patient.Commit(ResourceKind.LabSpecimen, writer);

                for (int k = 0; k < values.Length; k++)
                {
                    MeasuredItem item = panel.Items[k];
                    ScaledDecimal value = Modulated(item, stay, collected, values[k]);
                    string observationKey = $"{specimenKey}:obs:{item.Code}";
                    string observationId = patient.Id(ResourceKind.LabObservation, observationKey);
                    var result = new LabResult(
                        item, patient.Identifier(ResourceKind.LabObservation, [stay.Ordinal, draw], item.Code), encounterId, specimenId, collected, issued, rejected);
                    ResourceFaults faults = patient.Faults(ResourceKind.LabObservation, observationKey, observationId);
                    DecimalLiteral? written = WriteObservation(patient, writer, in faults, observationId, in result, value, redrawn: false);

                    if (faults.Adds(FaultKind.ExactDuplicate))
                    {
                        string copyId = patient.Id(ResourceKind.LabObservation, observationKey + GraphFaults.ExactDuplicateSuffix);
                        WriteObservation(patient, writer, faults.Copy(FaultKind.ExactDuplicate, copyId), copyId, in result, value, redrawn: false);
                    }

                    if (faults.Adds(FaultKind.DuplicateIdentifier))
                    {
                        string copyId = patient.Id(ResourceKind.LabObservation, observationKey + GraphFaults.DuplicateIdentifierSuffix);
                        ScaledDecimal redrawn = GraphFaults.Redrawn(in faults, item, written);
                        WriteObservation(patient, writer, faults.Copy(FaultKind.DuplicateIdentifier, copyId), copyId, in result, redrawn, redrawn: true);
                    }
                }
            }
        }
    }

    // A result's value times the factor of every episode trajectory on its item whose anchor the stay has, rounded back to the
    // item's decimals; unchanged without one. Only the value moves: times, panels, ids and every draw stay as they were.
    private ScaledDecimal Modulated(MeasuredItem item, StaySkeleton stay, long collected, ScaledDecimal value)
    {
        if (_trajectories[item.Index] is not { } trajectories)
        {
            return value;
        }

        double factor = 1;
        foreach ((Episode episode, EpisodeLab lab) in trajectories)
        {
            if (episode.AnchorEpoch(stay) is { } anchor)
            {
                factor *= lab.Factor(collected - anchor);
            }
        }

        return factor == 1 ? value : ScaledDecimal.Round(value.ToDouble() * factor, value.Scale);
    }

    // Writes one result with its faults and returns the value it shows (null for a placeholder or a result not performed).
    // A re-drawn value (a duplicate identifier's) is written as it is: never a placeholder, never a faulted value.
    private DecimalLiteral? WriteObservation(
        PatientContext patient, IResourceWriter writer, in ResourceFaults faults, string id, in LabResult result, ScaledDecimal sampled, bool redrawn)
    {
        MeasuredItem item = result.Item;

        // A placeholder replaces the result, leaving nothing to interpret; units still label the reference range.
        bool placeholder = !redrawn && faults.Inject(FaultKind.PlaceholderText);
        bool notPerformed = !redrawn && !placeholder && result.Rejected;
        DecimalLiteral? value = placeholder || notPerformed ? null : redrawn ? sampled : LeafFaults.Value(in faults, item, sampled);
        bool hasQuantity = value is not null || item.ReferenceLow is not null || item.ReferenceHigh is not null;
        string display = LeafFaults.Text(in faults, item.Display);
        (string? unit, string? unitCode) = hasQuantity ? LeafFaults.Unit(in faults, item) : (item.Unit, item.UnitCode);
        var observation = new LabObservationValues(
            Id: id,
            IdentifierValue: result.IdentifierValue,
            Code: item.Code,
            Display: display,
            PatientId: patient.PatientId,
            EncounterId: result.EncounterId,
            SpecimenId: result.SpecimenId,
            EffectiveEpoch: result.Collected,
            Value: value,
            ValueString: placeholder ? FaultValues.Placeholder : null,
            Unit: unit,
            ReferenceLow: item.ReferenceLow,
            ReferenceHigh: item.ReferenceHigh,
            Interpretation: value is { } written ? item.Interpret(written.Value) : null,
            Note: notPerformed ? RejectedSpecimenNote : null,
            EffectivePrecision: LeafFaults.Time(in faults),
            CodeForm: LeafFaults.Code(in faults, freeText: false),
            UnitCode: unitCode,
            Status: result.Rejected && !redrawn ? ObservationStatus.Cancelled : faults.Inject(FaultKind.CorrectedStatus) ? ObservationStatus.Corrected : ObservationStatus.Final,
            Narrative: faults.Inject(FaultKind.BoilerplateNarrative),
            System: item.System,
            IssuedEpoch: result.Issued,
            DataAbsentReason: notPerformed ? NotPerformed : null);
        _observationEmitter.Write(in observation, patient.Output);
        patient.Commit(ResourceKind.LabObservation, writer);
        return value;
    }

    // What a draw's result of one item shares with its copies.
    private readonly record struct LabResult(
        MeasuredItem Item, string IdentifierValue, string EncounterId, string SpecimenId, long Collected, long Issued, bool Rejected);
}
