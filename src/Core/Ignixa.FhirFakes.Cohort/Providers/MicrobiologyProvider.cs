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
/// Emits each hospital stay's microbiology: specimens (<c>volumes.microbiology</c>), each cultured once by a test picked
/// from <c>items.microTest</c>, which fixes the specimen type; the organisms a culture grows (<c>chains.testToOrganism</c>,
/// coded from <c>items.organism</c>, <c>derivedFrom</c> the culture); and the antibiotic susceptibilities of a grown
/// organism (<c>chains.organismToSusceptibility</c>, from <c>items.antibiotic</c>, <c>derivedFrom</c> the organism). Every
/// observation references the hospital encounter and the specimen. An absent volume or chain emits nothing below it.
/// Fidelity tier <c>independent</c>: organisms and antibiotics are marginal, apart from never repeating within their parent.
/// </summary>
/// <remarks>
/// <para>
/// A culture's value is SNOMED CT Positive when it grew an organism and Negative otherwise. A culture has organisms with
/// probability <c>items.microTest.*.positivity</c> of its test, or <c>testToOrganism.share</c> when the test sets none,
/// and then <c>children</c> of them, capped at the positively weighted organisms since none repeats; likewise each organism
/// has susceptibilities by its own draws, capped at the positively weighted antibiotics. Each interpretation is R with the
/// antibiotic's <c>resistant</c> share, I with its <c>intermediate</c> share and S otherwise. Every parent has its own
/// decision and count draws, so changing a chain's share (or a test's positivity) keeps the children of the parents still
/// chained byte-identical and leaves the parents themselves unchanged (a culture's value and a parent's <c>hasMember</c>,
/// which lists the children it has, aside).
/// </para>
/// <para>
/// Times: a specimen is collected at a uniform instant in the stay, and every result is effective at collection. Each stage is
/// <c>issued</c> a uniform turnaround after the one before it (authored, <c>default-model.sources.md</c>): the culture after
/// its first incubation, an organism after the culture grew it, and an organism's susceptibilities, together, after the
/// organism. Results may therefore be issued after the discharge.
/// </para>
/// <para>
/// Grouping (FHIR R4 Observation): a culture lists the organisms it grew as <c>hasMember</c>, and an organism its
/// susceptibilities, in emission order; each child keeps its <c>derivedFrom</c>. A share (<see cref="MicShare"/>, authored)
/// of susceptibilities also reports a minimum inhibitory concentration as <c>valueQuantity</c> in µg/mL: a step of the
/// two-fold dilutions <see cref="MicDilutions"/> within its interpretation's band (S up to
/// <see cref="LastSusceptibleDilution"/>, I the next step, R the rest), uniform in the band, with comparator <c>&lt;=</c> at
/// the lowest step and <c>&gt;=</c> at the highest. The bands are illustrative, not any antibiotic's breakpoints.
/// </para>
/// <para>
/// Draws: the specimen count at slot = stay ordinal; everything else at <see cref="PatientContext.Slot"/>(stay, n) for
/// specimen <c>n</c>. Organism <c>g</c> uses scope <c>tag | (g &lt;&lt; 8)</c> and its susceptibility <c>s</c> uses
/// <c>tag | (g &lt;&lt; 8) | (s &lt;&lt; 32)</c>; every tag is below 256 and a culture names fewer than 2^24 organisms, so
/// no (scope, slot) pair is used twice; a susceptibility's MIC uses tag <see cref="MicTag"/>. Specimen <c>n</c>, organism <c>g</c> and susceptibility <c>s</c> keep their draws
/// whatever the counts, so lowering the density drops trailing specimens with all their results. Ids and identifiers:
/// <c>stay:{o}:micro:{n}</c>, <c>stay:{o}:micro:{n}:test:{loinc}</c>, <c>…:test:{loinc}:org:{g}</c>,
/// <c>…:org:{g}:susc:{s}</c>.
/// </para>
/// </remarks>
internal sealed class MicrobiologyProvider : ICohortProvider
{
    /// <summary>The share of susceptibilities that report a minimum inhibitory concentration.</summary>
    internal const double MicShare = 0.8;

    /// <summary>The index in <see cref="MicDilutions"/> of the highest step a susceptible result reports.</summary>
    internal const int LastSusceptibleDilution = 2;

    // Seconds from collection to a culture's report, from there to an organism's, and from there to its susceptibilities'.
    private const long GrowthMinSeconds = 18 * 3600;
    private const long GrowthMaxSeconds = 48 * 3600;
    private const long IdentificationMinSeconds = 6 * 3600;
    private const long IdentificationMaxSeconds = 24 * 3600;
    private const long SusceptibilityTestMinSeconds = 16 * 3600;
    private const long SusceptibilityTestMaxSeconds = 48 * 3600;

    private const ulong SpecimenCountScope = 1;
    private const ulong SpecimenTestScope = 2;
    private const ulong SpecimenTimeScope = 3;
    private const ulong OrganismChainScope = 4;
    private const ulong OrganismCountScope = 5;
    private const ulong OrganismCodeTag = 6;
    private const ulong OrganismIssuedTag = 7;
    private const ulong SusceptibilityChainTag = 8;
    private const ulong SusceptibilityCountTag = 9;
    private const ulong AntibioticTag = 10;
    private const ulong InterpretationTag = 11;
    private const ulong MicTag = 12;
    private const ulong CultureIssuedScope = 13;
    private const ulong SusceptibilityIssuedTag = 14;

    private const int OrganismIndexShift = 8;
    private const int SusceptibilityIndexShift = 32;
    private const int MaxOrganismCodes = 1 << (SusceptibilityIndexShift - OrganismIndexShift);

    private const string OrganismCode = "11475-1";
    private const string OrganismDisplay = "Microorganism identified in Specimen by Culture";

    private static readonly CodedValue Positive = new("10828004", "Positive");
    private static readonly CodedValue Negative = new("260385009", "Negative");
    private static readonly CodedValue Susceptible = new("S", "Susceptible");
    private static readonly CodedValue Intermediate = new("I", "Intermediate");
    private static readonly CodedValue Resistant = new("R", "Resistant");

    // Two-fold dilution steps in µg/mL, as they are written.
    private static readonly ScaledDecimal[] MicSteps =
        [new(25, 2), new(5, 1), new(1, 0), new(2, 0), new(4, 0), new(8, 0), new(16, 0), new(32, 0)];

    private readonly SpecimenEmitter _specimenEmitter;
    private readonly MicrobiologyObservationEmitter _testEmitter;
    private readonly MicrobiologyObservationEmitter _organismEmitter;
    private readonly MicrobiologyObservationEmitter _susceptibilityEmitter;

    private readonly StayVolume? _specimens;
    private readonly ChildChain? _organismChain;
    private readonly ChildChain? _susceptibilityChain;

    // Each catalog is built exactly when the volume and the chains leading to it are set: validation guarantees it then
    // has a positively weighted entry. The spec arrays are indexed like their catalog.
    private readonly CodedCatalog? _tests;
    private readonly MicroTestSpec[] _testSpecs = [];
    private readonly CodedCatalog? _organisms;
    private readonly CodedCatalog? _antibiotics;
    private readonly AntibioticSpec[] _antibioticSpecs = [];

    /// <exception cref="ModelValidationException"><c>items.organism</c> has 2^24 codes or more, beyond the draw layout.</exception>
    public MicrobiologyProvider(CohortShapes shapes, CohortModel model)
    {
        MicrobiologyShape shape = shapes.Microbiology;
        _specimenEmitter = new SpecimenEmitter(shape.SpecimenProfile, shape.SpecimenIdentifierSystem, shape.SpecimenTypeSystem);
        _testEmitter = new MicrobiologyObservationEmitter(shape.TestProfile, shape.ObservationIdentifierSystem);
        _organismEmitter = new MicrobiologyObservationEmitter(shape.OrganismProfile, shape.ObservationIdentifierSystem);
        _susceptibilityEmitter = new MicrobiologyObservationEmitter(shape.SusceptibilityProfile, shape.ObservationIdentifierSystem);

        _specimens = StayVolume.Create(model, VolumeGroupDefinition.Microbiology);
        if (_specimens is null)
        {
            return;
        }

        ItemsSection items = model.Items;
        _tests = CodedCatalog.Create(Coded(items.MicroTest, test => test.Display, test => test.Weight, test => test.System), "$.items.microTest");
        _testSpecs = [.. Enumerable.Range(0, _tests.Count).Select(i => items.MicroTest[_tests.Code(i)])];

        _organismChain = ChildChain.Create(model.Chains, ChainNames.TestToOrganism);
        if (_organismChain is null)
        {
            return;
        }

        if (items.Organism.Count >= MaxOrganismCodes)
        {
            throw new ModelValidationException(
            [
                new ModelError(
                    "$.items.organism",
                    string.Create(CultureInfo.InvariantCulture, $"items.organism holds {items.Organism.Count} codes; the engine supports fewer than {MaxOrganismCodes}.")),
            ]);
        }

        _organisms = CodedCatalog.Create(items.Organism, "$.items.organism");
        _susceptibilityChain = ChildChain.Create(model.Chains, ChainNames.OrganismToSusceptibility);
        if (_susceptibilityChain is null)
        {
            return;
        }

        _antibiotics = CodedCatalog.Create(Coded(items.Antibiotic, antibiotic => antibiotic.Display, antibiotic => antibiotic.Weight, antibiotic => antibiotic.System), "$.items.antibiotic");
        _antibioticSpecs = [.. Enumerable.Range(0, _antibiotics.Count).Select(i => items.Antibiotic[_antibiotics.Code(i)])];
    }

    /// <summary>The two-fold dilution steps, in µg/mL, a minimum inhibitory concentration is reported at.</summary>
    internal static IReadOnlyList<decimal> MicDilutions { get; } = [.. MicSteps.Select(step => (decimal)step.ToDouble())];

    public int ProviderId => ProviderIds.Microbiology;

    public string Name => "microbiology";

    public void Generate(PatientContext patient, IResourceWriter writer)
    {
        if (_specimens is null)
        {
            return;
        }

        foreach (StaySkeleton stay in patient.Skeleton.Stays)
        {
            int count = _specimens.Count(stay, patient.Uniform(ProviderId, SpecimenCountScope, (ulong)stay.Ordinal));
            if (count == 0)
            {
                continue;
            }

            string encounterId = EncountersProvider.HospitalEncounterId(patient, stay.Ordinal);
            for (int n = 0; n < count; n++)
            {
                WriteCulture(patient, writer, stay, encounterId, n);
            }
        }
    }

    private static Dictionary<string, CodedItemSpec> Coded<T>(
        IReadOnlyDictionary<string, T> catalog, Func<T, string> display, Func<T, double> weight, Func<T, string?> system) =>
        catalog.ToDictionary(
            entry => entry.Key,
            entry => new CodedItemSpec { Display = display(entry.Value), Weight = weight(entry.Value), System = system(entry.Value) },
            StringComparer.Ordinal);

    // The ids of a parent's first count children of kind, keyed {parentKey}:{segment}:{index} as they are written; null for none.
    private static string[]? Members(PatientContext patient, ResourceKind kind, string parentKey, string segment, int count)
    {
        if (count == 0)
        {
            return null;
        }

        var ids = new string[count];
        for (int i = 0; i < count; i++)
        {
            ids[i] = patient.Id(kind, string.Create(CultureInfo.InvariantCulture, $"{parentKey}:{segment}:{i}"));
        }

        return ids;
    }

    private static ulong OrganismScope(ulong tag, int g) => tag | ((ulong)(uint)g << OrganismIndexShift);

    private static ulong SusceptibilityScope(ulong tag, int g, int s) => OrganismScope(tag, g) | ((ulong)(uint)s << SusceptibilityIndexShift);

    private static CodedValue Interpret(AntibioticSpec antibiotic, double u) =>
        u < antibiotic.Resistant ? Resistant : u < antibiotic.Resistant + antibiotic.Intermediate ? Intermediate : Susceptible;

    // The MIC draw u reports beside interpretation, or none: one draw decides presence and, rescaled, the step in the band.
    private static MicQuantity? Mic(CodedValue interpretation, double u)
    {
        if (u >= MicShare)
        {
            return null;
        }

        (int first, int last) = interpretation.Code switch
        {
            "S" => (0, LastSusceptibleDilution),
            "I" => (LastSusceptibleDilution + 1, LastSusceptibleDilution + 1),
            _ => (LastSusceptibleDilution + 2, MicSteps.Length - 1),
        };
        int index = first + Math.Min((int)(u / MicShare * (last - first + 1)), last - first);
        string? comparator = index == 0 ? "<=" : index == MicSteps.Length - 1 ? ">=" : null;
        return new MicQuantity(comparator, MicSteps[index]);
    }

    private void WriteCulture(PatientContext patient, IResourceWriter writer, StaySkeleton stay, string encounterId, int n)
    {
        ulong slot = PatientContext.Slot(stay.Ordinal, n);
        int test = _tests!.Pick(patient.Uniform(ProviderId, SpecimenTestScope, slot));
        MicroTestSpec spec = _testSpecs[test];
        long collected = StayVolume.Within(stay.AdmitEpoch, stay.DischargeEpoch, patient.Uniform(ProviderId, SpecimenTimeScope, slot));

        string specimenKey = string.Create(CultureInfo.InvariantCulture, $"stay:{stay.Ordinal}:micro:{n}");
        var specimen = new SpecimenValues(
            Id: patient.Id(ResourceKind.MicrobiologySpecimen, specimenKey),
            IdentifierValue: patient.Identifier(ResourceKind.MicrobiologySpecimen, [stay.Ordinal, n]),
            TypeCode: spec.SpecimenType,
            TypeDisplay: spec.SpecimenDisplay,
            PatientId: patient.PatientId,
            CollectedEpoch: collected);
        _specimenEmitter.Write(in specimen, patient.Output);
        patient.Commit(ResourceKind.MicrobiologySpecimen, writer);

        int organisms = _organismChain is { } chain && chain.HasChildren(patient.Uniform(ProviderId, OrganismChainScope, slot), spec.Positivity)
            ? Math.Min(chain.Count(patient.Uniform(ProviderId, OrganismCountScope, slot)), _organisms!.PositiveCount)
            : 0;
        string testKey = $"{specimenKey}:test:{_tests.Code(test)}";
        string testId = patient.Id(ResourceKind.MicrobiologyTestObservation, testKey);
        ResourceFaults testFaults = patient.Faults(ResourceKind.MicrobiologyTestObservation, testKey, testId);
        var culture = new MicrobiologyObservationValues(
            Id: testId,
            IdentifierValue: patient.Identifier(ResourceKind.MicrobiologyTestObservation, [stay.Ordinal, n]),
            Code: _tests.Code(test),
            Display: spec.Display,
            PatientId: patient.PatientId,
            EncounterId: encounterId,
            EffectiveEpoch: collected,
            IssuedEpoch: StayVolume.Within(collected + GrowthMinSeconds, collected + GrowthMaxSeconds, patient.Uniform(ProviderId, CultureIssuedScope, slot)),
            Value: organisms > 0 ? Positive : Negative,
            Interpretation: null,
            SpecimenId: specimen.Id,
            DerivedFromId: null,
            Corrected: testFaults.Inject(FaultKind.CorrectedStatus),
            Narrative: testFaults.Inject(FaultKind.BoilerplateNarrative),
            System: spec.System,
            MemberIds: Members(patient, ResourceKind.MicrobiologyOrganismObservation, testKey, "org", organisms));
        _testEmitter.Write(in culture, patient.Output);
        patient.Commit(ResourceKind.MicrobiologyTestObservation, writer);

        if (organisms > 0)
        {
            WriteOrganisms(patient, writer, stay.Ordinal, n, testKey, in culture, organisms);
        }
    }

    private void WriteOrganisms(
        PatientContext patient, IResourceWriter writer, int ordinal, int n, string testKey, in MicrobiologyObservationValues culture, int count)
    {
        ulong slot = PatientContext.Slot(ordinal, n);
        CodedCatalog codes = _organisms!;
        var taken = new bool[codes.Count];
        for (int g = 0; g < count; g++)
        {
            int code = codes.PickDistinct(patient.Uniform(ProviderId, OrganismScope(OrganismCodeTag, g), slot), taken);
            string organismKey = string.Create(CultureInfo.InvariantCulture, $"{testKey}:org:{g}");
            string organismId = patient.Id(ResourceKind.MicrobiologyOrganismObservation, organismKey);
            ResourceFaults organismFaults = patient.Faults(ResourceKind.MicrobiologyOrganismObservation, organismKey, organismId);
            int susceptibilities = _susceptibilityChain is { } chain && chain.HasChildren(patient.Uniform(ProviderId, OrganismScope(SusceptibilityChainTag, g), slot))
                ? Math.Min(chain.Count(patient.Uniform(ProviderId, OrganismScope(SusceptibilityCountTag, g), slot)), _antibiotics!.PositiveCount)
                : 0;
            var organism = new MicrobiologyObservationValues(
                Id: organismId,
                IdentifierValue: patient.Identifier(ResourceKind.MicrobiologyOrganismObservation, [ordinal, n, g]),
                Code: OrganismCode,
                Display: OrganismDisplay,
                PatientId: patient.PatientId,
                EncounterId: culture.EncounterId,
                EffectiveEpoch: culture.EffectiveEpoch,
                IssuedEpoch: StayVolume.Within(
                    culture.IssuedEpoch + IdentificationMinSeconds, culture.IssuedEpoch + IdentificationMaxSeconds, patient.Uniform(ProviderId, OrganismScope(OrganismIssuedTag, g), slot)),
                Value: new CodedValue(codes.Code(code), codes.Display(code), codes.System(code)),
                Interpretation: null,
                SpecimenId: culture.SpecimenId,
                DerivedFromId: culture.Id,
                Corrected: organismFaults.Inject(FaultKind.CorrectedStatus),
                MemberIds: Members(patient, ResourceKind.MicrobiologySusceptibilityObservation, organismKey, "susc", susceptibilities));
            _organismEmitter.Write(in organism, patient.Output);
            patient.Commit(ResourceKind.MicrobiologyOrganismObservation, writer);

            if (susceptibilities > 0)
            {
                WriteSusceptibilities(patient, writer, ordinal, n, g, organismKey, in organism, susceptibilities);
            }
        }
    }

    private void WriteSusceptibilities(
        PatientContext patient, IResourceWriter writer, int ordinal, int n, int g, string organismKey, in MicrobiologyObservationValues organism, int count)
    {
        ulong slot = PatientContext.Slot(ordinal, n);
        long issued = StayVolume.Within(
            organism.IssuedEpoch + SusceptibilityTestMinSeconds, organism.IssuedEpoch + SusceptibilityTestMaxSeconds, patient.Uniform(ProviderId, OrganismScope(SusceptibilityIssuedTag, g), slot));
        CodedCatalog codes = _antibiotics!;
        var taken = new bool[codes.Count];
        for (int s = 0; s < count; s++)
        {
            int code = codes.PickDistinct(patient.Uniform(ProviderId, SusceptibilityScope(AntibioticTag, g, s), slot), taken);
            string key = string.Create(CultureInfo.InvariantCulture, $"{organismKey}:susc:{s}");
            string id = patient.Id(ResourceKind.MicrobiologySusceptibilityObservation, key);
            ResourceFaults faults = patient.Faults(ResourceKind.MicrobiologySusceptibilityObservation, key, id);
            CodedValue interpretation = Interpret(_antibioticSpecs[code], patient.Uniform(ProviderId, SusceptibilityScope(InterpretationTag, g, s), slot));
            var values = new MicrobiologyObservationValues(
                Id: id,
                IdentifierValue: patient.Identifier(ResourceKind.MicrobiologySusceptibilityObservation, [ordinal, n, g, s]),
                Code: codes.Code(code),
                Display: codes.Display(code),
                PatientId: patient.PatientId,
                EncounterId: organism.EncounterId,
                EffectiveEpoch: organism.EffectiveEpoch,
                IssuedEpoch: issued,
                Value: null,
                Interpretation: interpretation,
                SpecimenId: organism.SpecimenId,
                DerivedFromId: organism.Id,
                Corrected: faults.Inject(FaultKind.CorrectedStatus),
                System: codes.System(code),
                Mic: Mic(interpretation, patient.Uniform(ProviderId, SusceptibilityScope(MicTag, g, s), slot)));
            _susceptibilityEmitter.Write(in values, patient.Output);
            patient.Commit(ResourceKind.MicrobiologySusceptibilityObservation, writer);
        }
    }
}
