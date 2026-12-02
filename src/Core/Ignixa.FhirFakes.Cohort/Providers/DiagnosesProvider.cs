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

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// Emits each stay's coded diagnoses and procedures: hospital conditions (<c>volumes.diagnosis</c>) and ED conditions
/// (<c>volumes.edDiagnosis</c>) coded from <c>items.diagnosis</c>; hospital procedures (<c>volumes.procedure</c>,
/// <c>items.procedure</c>) and ED procedures (<c>volumes.edProcedure</c>, <c>items.edProcedure</c>) performed at a
/// uniform instant within their encounter; and ICU procedure events (<c>volumes.procedureEvent</c>,
/// <c>items.icuProcedure</c>) performed over a period within the ICU stay. Each resource references the encounter of
/// its kind. An absent volume group emits nothing. Codes are marginal: independent of the patient and of each other,
/// apart from a condition never repeating a code within its encounter. A procedure code's catalog entry may name a SNOMED CT
/// <c>category</c> and <c>bodySite</c>, written on every procedure of that code; they make no draw.
/// </summary>
/// <remarks>
/// <para>
/// Counts: hospital and ED kinds by the hospital stay's LOS bin (an ED visit is binned by the stay it leads to); ICU
/// procedure events by the ICU segment's LOS bin, like charting. A condition's code is distinct within its encounter,
/// so an encounter has at most as many conditions as there are positively weighted codes; procedures may repeat a
/// code. Event <c>n</c> keeps its draws whatever the count, so lowering a density drops trailing events without
/// changing the rest (a condition's code also depends on the codes before it, which are kept).
/// </para>
/// <para>
/// Every resource's identifier value is its encounter's identifier value, a hyphen and the 1-based sequence of the
/// resource within its encounter and kind, so <c>-1</c> marks the principal diagnosis or procedure without an extension.
/// An overlay episode's condition (see <see cref="Episode"/>) is written after the stay's drawn hospital conditions, recorded
/// at the episode's anchor, with local key <see cref="Episode.ConditionKey"/> and identifier value
/// <c>{encounter identifier}-{overlay}-{episode + 1}</c>, which never equals a drawn one since overlay names start with a letter.
/// It is skipped when the hospital encounter already records its code (drawn, or from an earlier episode), so codes stay
/// distinct within an encounter; deciding that makes no draw.
/// </para>
/// <para>
/// Draws: each kind's count scope at slot = stay ordinal; its code and time scopes at
/// <see cref="PatientContext.Slot"/>(stay, n). ICU procedures start at a uniform instant within the ICU stay and end
/// at a uniform instant between their start and the ICU stay's end. With the <c>midnightProcedureTimes</c> quirk
/// (<see cref="QuirksSection"/>), a hospital procedure's drawn instant is padded to local midnight of its day, which may
/// precede admission; ED and ICU procedures keep theirs. The padding makes no draw. ED procedures fall within the ED visit
/// as written (<see cref="EncountersProvider.EdEnd"/>). Ids: <c>stay:{o}:dx:{n}</c>,
/// <c>stay:{o}:ed-dx:{n}</c>, <c>stay:{o}:px:{n}</c>, <c>stay:{o}:ed-px:{n}</c>, <c>stay:{o}:icu-px:{n}</c>.
/// </para>
/// </remarks>
internal sealed class DiagnosesProvider : ICohortProvider
{
    private const ulong HospitalConditionCountScope = 1;
    private const ulong HospitalConditionCodeScope = 2;
    private const ulong EdConditionCountScope = 3;
    private const ulong EdConditionCodeScope = 4;
    private const ulong HospitalProcedureCountScope = 5;
    private const ulong HospitalProcedureCodeScope = 6;
    private const ulong HospitalProcedureTimeScope = 7;
    private const ulong EdProcedureCountScope = 8;
    private const ulong EdProcedureCodeScope = 9;
    private const ulong EdProcedureTimeScope = 10;
    private const ulong IcuProcedureCountScope = 11;
    private const ulong IcuProcedureCodeScope = 12;
    private const ulong IcuProcedureStartScope = 13;
    private const ulong IcuProcedureEndScope = 14;

    private readonly ConditionEmitter _hospitalConditionEmitter;
    private readonly ConditionEmitter _edConditionEmitter;
    private readonly ProcedureEmitter _hospitalProcedureEmitter;
    private readonly ProcedureEmitter _edProcedureEmitter;
    private readonly ProcedureEmitter _icuProcedureEmitter;

    private readonly StayVolume? _hospitalConditions;
    private readonly StayVolume? _edConditions;
    private readonly StayVolume? _hospitalProcedures;
    private readonly StayVolume? _edProcedures;
    private readonly StayVolume? _icuProcedures;

    // Each catalog is built exactly when a volume group using it is set: validation guarantees it then has a
    // positively weighted code.
    private readonly CodedCatalog? _diagnosisCodes;
    private readonly CodedCatalog? _procedureCodes;
    private readonly CodedCatalog? _edProcedureCodes;
    private readonly CodedCatalog? _icuProcedureCodes;

    // Overlay episodes forced on every patient this provider generates, each with its condition's display and system (null
    // for ICD-10-CM, as for a code items.diagnosis lacks), and its code's index in _diagnosisCodes (-1 when that catalog is
    // absent or lacks the code, so no drawn condition can carry it).
    private readonly (Episode Episode, string Display, string? System, int CodeIndex)[] _episodes;

    private readonly bool _midnightProcedureTimes;
    private readonly bool _edEndsBeforeAdmission;

    /// <param name="episodes">Overlay episodes whose conditions every stay with the episode's anchor records; their codes
    /// are in <c>items.diagnosis</c> or they carry a display (<see cref="Operations.OverlaySelector"/> checks).</param>
    public DiagnosesProvider(CohortShapes shapes, CohortModel model, IReadOnlyList<Episode> episodes)
    {
        _hospitalConditionEmitter = new ConditionEmitter(shapes.HospitalCondition, shapes.LocalCodeSystem);
        _edConditionEmitter = new ConditionEmitter(shapes.EdCondition, shapes.LocalCodeSystem);
        _hospitalProcedureEmitter = new ProcedureEmitter(shapes.HospitalProcedure, shapes.LocalCodeSystem);
        _edProcedureEmitter = new ProcedureEmitter(shapes.EdProcedure, shapes.LocalCodeSystem);
        _icuProcedureEmitter = new ProcedureEmitter(shapes.IcuProcedure, shapes.LocalCodeSystem);
        _midnightProcedureTimes = model.Quirks.AppliesMidnightProcedureTimes;
        _edEndsBeforeAdmission = model.Quirks.AppliesEdEndsBeforeAdmission;

        _hospitalConditions = StayVolume.Create(model, VolumeGroupDefinition.Diagnosis);
        _edConditions = StayVolume.Create(model, VolumeGroupDefinition.EdDiagnosis);
        _hospitalProcedures = StayVolume.Create(model, VolumeGroupDefinition.Procedure);
        _edProcedures = StayVolume.Create(model, VolumeGroupDefinition.EdProcedure);
        _icuProcedures = StayVolume.Create(model, VolumeGroupDefinition.ProcedureEvent);

        ItemsSection items = model.Items;
        _diagnosisCodes = _hospitalConditions is null && _edConditions is null ? null : CodedCatalog.Create(items.Diagnosis, "$.items.diagnosis");
        _procedureCodes = _hospitalProcedures is null ? null : CodedCatalog.Create(items.Procedure, "$.items.procedure");
        _edProcedureCodes = _edProcedures is null ? null : CodedCatalog.Create(items.EdProcedure, "$.items.edProcedure");
        _icuProcedureCodes = _icuProcedures is null ? null : CodedCatalog.Create(items.IcuProcedure, "$.items.icuProcedure");
        _episodes =
        [
            .. episodes.Select(episode => (
                episode,
                episode.Display ?? items.Diagnosis[episode.Condition].Display,
                items.Diagnosis.GetValueOrDefault(episode.Condition)?.System,
                _diagnosisCodes?.IndexOf(episode.Condition) ?? -1)),
        ];
    }

    public int ProviderId => ProviderIds.Diagnoses;

    public string Name => "diagnoses";

    public void Generate(PatientContext patient, IResourceWriter writer)
    {
        foreach (StaySkeleton stay in patient.Skeleton.Stays)
        {
            string hospitalEncounterId = EncountersProvider.HospitalEncounterId(patient, stay.Ordinal);
            string hospitalEncounterIdentifier = EncountersProvider.EncounterIdentifier(patient, ResourceKind.HospitalEncounter, stay.Ordinal);
            bool[]? drawnCodes = null;
            if (_hospitalConditions is not null)
            {
                drawnCodes = WriteConditions(
                    patient, writer, ResourceKind.HospitalCondition, _hospitalConditionEmitter, _hospitalConditions,
                    HospitalConditionCountScope, HospitalConditionCodeScope, "dx", stay, hospitalEncounterId, hospitalEncounterIdentifier);
            }

            if (_episodes.Length > 0)
            {
                WriteEpisodeConditions(patient, writer, stay, drawnCodes, hospitalEncounterId, hospitalEncounterIdentifier);
            }

            if (_hospitalProcedures is not null)
            {
                WriteTimedProcedures(
                    patient, writer, ResourceKind.HospitalProcedure, _hospitalProcedureEmitter, _hospitalProcedures, _procedureCodes!,
                    HospitalProcedureCountScope, HospitalProcedureCodeScope, HospitalProcedureTimeScope, "px", stay, hospitalEncounterId, hospitalEncounterIdentifier,
                    stay.AdmitEpoch, stay.DischargeEpoch, _midnightProcedureTimes);
            }

            if (stay.EdArrivalEpoch is { } edArrival && stay.EdDepartEpoch is { } edDepart)
            {
                string edEncounterId = EncountersProvider.EdEncounterId(patient, stay.Ordinal);
                string edEncounterIdentifier = EncountersProvider.EncounterIdentifier(patient, ResourceKind.EdEncounter, stay.Ordinal);
                if (_edConditions is not null)
                {
                    WriteConditions(
                        patient, writer, ResourceKind.EdCondition, _edConditionEmitter, _edConditions,
                        EdConditionCountScope, EdConditionCodeScope, "ed-dx", stay, edEncounterId, edEncounterIdentifier);
                }

                if (_edProcedures is not null)
                {
                    long edEnd = EncountersProvider.EdEnd(patient, stay.Ordinal, edArrival, edDepart, _edEndsBeforeAdmission);
                    WriteTimedProcedures(
                        patient, writer, ResourceKind.EdProcedure, _edProcedureEmitter, _edProcedures, _edProcedureCodes!,
                        EdProcedureCountScope, EdProcedureCodeScope, EdProcedureTimeScope, "ed-px", stay, edEncounterId, edEncounterIdentifier, edArrival, edEnd,
                        atMidnight: false);
                }
            }

            if (_icuProcedures is not null && stay.IcuStartEpoch is { } icuStart && stay.IcuEndEpoch is { } icuEnd)
            {
                WriteIcuProcedures(patient, writer, stay, icuStart, icuEnd);
            }
        }
    }

    private static string LocalKey(int ordinal, string tag, int n) => string.Create(CultureInfo.InvariantCulture, $"stay:{ordinal}:{tag}:{n}");

    private static string IdentifierValue(string encounterIdentifier, int n) => string.Create(CultureInfo.InvariantCulture, $"{encounterIdentifier}-{n + 1}");

    /// <returns>The catalog codes drawn (one flag per code), or null when the encounter has no condition.</returns>
    private bool[]? WriteConditions(
        PatientContext patient,
        IResourceWriter writer,
        ResourceKind kind,
        ConditionEmitter emitter,
        StayVolume volume,
        ulong countScope,
        ulong codeScope,
        string tag,
        StaySkeleton stay,
        string encounterId,
        string encounterIdentifier)
    {
        CodedCatalog codes = _diagnosisCodes!;
        int count = Math.Min(volume.Count(stay, patient.Uniform(ProviderId, countScope, (ulong)stay.Ordinal)), codes.PositiveCount);
        if (count == 0)
        {
            return null;
        }

        var taken = new bool[codes.Count];
        for (int n = 0; n < count; n++)
        {
            int code = codes.PickDistinct(patient.Uniform(ProviderId, codeScope, PatientContext.Slot(stay.Ordinal, n)), taken);
            string key = LocalKey(stay.Ordinal, tag, n);
            string id = patient.Id(kind, key);
            ResourceFaults faults = patient.Faults(kind, key, id);
            var values = new ConditionValues(
                Id: id,
                IdentifierValue: IdentifierValue(encounterIdentifier, n),
                Code: codes.Code(code),
                Display: LeafFaults.Text(in faults, codes.Display(code)),
                PatientId: patient.PatientId,
                EncounterId: encounterId,
                CodeForm: LeafFaults.Code(in faults, freeText: true),
                System: codes.System(code));
            emitter.Write(in values, patient.Output);
            patient.Commit(kind, writer);
        }

        return taken;
    }

    // Writes the condition of every episode anchored in the stay whose code the hospital encounter does not yet record.
    private void WriteEpisodeConditions(
        PatientContext patient, IResourceWriter writer, StaySkeleton stay, bool[]? drawnCodes, string encounterId, string encounterIdentifier)
    {
        List<string>? written = null;
        foreach ((Episode episode, string display, string? system, int codeIndex) in _episodes)
        {
            if (episode.AnchorEpoch(stay) is not { } anchor
                || (codeIndex >= 0 && drawnCodes is not null && drawnCodes[codeIndex])
                || (written is not null && written.Contains(episode.Condition, StringComparer.Ordinal)))
            {
                continue;
            }

            (written ??= []).Add(episode.Condition);
            WriteEpisodeCondition(patient, writer, episode, display, system, stay, anchor, encounterId, encounterIdentifier);
        }
    }

    // An episode's condition is keyed by overlay and episode and makes no draw, so it moves no other resource or value. It
    // meets the same leaf faults as a drawn hospital condition.
    private void WriteEpisodeCondition(
        PatientContext patient,
        IResourceWriter writer,
        Episode episode,
        string display,
        string? system,
        StaySkeleton stay,
        long anchor,
        string encounterId,
        string encounterIdentifier)
    {
        string key = episode.ConditionKey(stay.Ordinal);
        string id = patient.Id(ResourceKind.HospitalCondition, key);
        ResourceFaults faults = patient.Faults(ResourceKind.HospitalCondition, key, id);
        var values = new ConditionValues(
            Id: id,
            IdentifierValue: string.Create(CultureInfo.InvariantCulture, $"{encounterIdentifier}-{episode.OverlayName}-{episode.Index + 1}"),
            Code: episode.Condition,
            Display: LeafFaults.Text(in faults, display),
            PatientId: patient.PatientId,
            EncounterId: encounterId,
            CodeForm: LeafFaults.Code(in faults, freeText: true),
            RecordedEpoch: anchor,
            System: system);
        _hospitalConditionEmitter.Write(in values, patient.Output);
        patient.Commit(ResourceKind.HospitalCondition, writer);
    }

    private void WriteTimedProcedures(
        PatientContext patient,
        IResourceWriter writer,
        ResourceKind kind,
        ProcedureEmitter emitter,
        StayVolume volume,
        CodedCatalog codes,
        ulong countScope,
        ulong codeScope,
        ulong timeScope,
        string tag,
        StaySkeleton stay,
        string encounterId,
        string encounterIdentifier,
        long from,
        long to,
        bool atMidnight)
    {
        int count = volume.Count(stay, patient.Uniform(ProviderId, countScope, (ulong)stay.Ordinal));
        for (int n = 0; n < count; n++)
        {
            ulong slot = PatientContext.Slot(stay.Ordinal, n);
            int code = codes.Pick(patient.Uniform(ProviderId, codeScope, slot));
            long performed = StayVolume.Within(from, to, patient.Uniform(ProviderId, timeScope, slot));
            string key = LocalKey(stay.Ordinal, tag, n);
            string id = patient.Id(kind, key);
            ResourceFaults faults = patient.Faults(kind, key, id);
            var values = new ProcedureValues(
                Id: id,
                IdentifierValue: IdentifierValue(encounterIdentifier, n),
                Code: codes.Code(code),
                Display: LeafFaults.Text(in faults, codes.Display(code)),
                PatientId: patient.PatientId,
                EncounterId: encounterId,
                PerformedStart: atMidnight ? UsEasternTime.LocalMidnight(performed) : performed,
                PerformedEnd: null,
                CodeForm: LeafFaults.Code(in faults, freeText: true),
                PerformedPrecision: LeafFaults.Time(in faults),
                System: codes.System(code),
                Category: codes.Category(code),
                BodySite: codes.BodySite(code));
            emitter.Write(in values, patient.Output);
            patient.Commit(kind, writer);
        }
    }

    private void WriteIcuProcedures(PatientContext patient, IResourceWriter writer, StaySkeleton stay, long icuStart, long icuEnd)
    {
        int count = _icuProcedures!.Count(stay, patient.Uniform(ProviderId, IcuProcedureCountScope, (ulong)stay.Ordinal));
        if (count == 0)
        {
            return;
        }

        CodedCatalog codes = _icuProcedureCodes!;
        string encounterId = EncountersProvider.IcuEncounterId(patient, stay.Ordinal);
        string encounterIdentifier = EncountersProvider.EncounterIdentifier(patient, ResourceKind.IcuEncounter, stay.Ordinal);
        for (int n = 0; n < count; n++)
        {
            ulong slot = PatientContext.Slot(stay.Ordinal, n);
            int code = codes.Pick(patient.Uniform(ProviderId, IcuProcedureCodeScope, slot));
            long start = StayVolume.Within(icuStart, icuEnd, patient.Uniform(ProviderId, IcuProcedureStartScope, slot));
            string key = LocalKey(stay.Ordinal, "icu-px", n);
            string id = patient.Id(ResourceKind.IcuProcedure, key);
            ResourceFaults faults = patient.Faults(ResourceKind.IcuProcedure, key, id);
            var values = new ProcedureValues(
                Id: id,
                IdentifierValue: IdentifierValue(encounterIdentifier, n),
                Code: codes.Code(code),
                Display: LeafFaults.Text(in faults, codes.Display(code)),
                PatientId: patient.PatientId,
                EncounterId: encounterId,
                PerformedStart: start,
                PerformedEnd: StayVolume.Within(start, icuEnd, patient.Uniform(ProviderId, IcuProcedureEndScope, slot)),
                CodeForm: LeafFaults.Code(in faults, freeText: true),
                PerformedPrecision: LeafFaults.Time(in faults),
                System: codes.System(code),
                Category: codes.Category(code),
                BodySite: codes.BodySite(code));
            _icuProcedureEmitter.Write(in values, patient.Output);
            patient.Commit(ResourceKind.IcuProcedure, writer);
        }
    }
}
