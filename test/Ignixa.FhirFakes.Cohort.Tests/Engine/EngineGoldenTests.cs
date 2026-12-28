// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.DataQuality;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

/// <summary>
/// Pins the engine's output for seed 42 over the frozen golden model: patient 0 for every non-ICU, non-microbiology
/// patient kind (including the ED triage and ED vital-sign kinds), patient 2 for the ICU and microbiology kinds, because
/// patient 0 has no ICU stay and grows no organism (so there are no p0 goldens of those kinds), and facility 0 for the
/// reference kinds. Any byte change needs an engine version bump.
/// </summary>
/// <remarks>
/// <c>golden-model.json</c> deliberately diverges from the shipped default model: the lab and chart densities are
/// 0.1 instead of 1, its units, drugs, compounds, diagnoses, procedures, home medications, culture tests, organisms,
/// antibiotics, outputs, datetime events and ED vital signs are a small subset, and its diagnosis, procedure, medication,
/// microbiology and new charting counts never reach 0, keeping the goldens small while every kind still has at least one
/// resource. Later tasks extend the golden model additively. Its messiness section rates no fault, so these goldens track
/// the clean engine; its quirks section leaves every systematic quirk on, the flavor's default, so they show the quirks.
/// <c>golden-model-faults.json</c> layers every fault over it for the fault golden of patient 2, which
/// pins the bytes of every resource a fault shows in (every fault does in patient 2) and the ledger's records.
/// </remarks>
public class EngineGoldenTests
{
    private const ulong Seed = 42;
    private const int IcuPatient = 2;
    private const int MicrobiologyPatient = 2;
    private const int FaultPatient = 2;

    private static readonly ResourceKind[] IcuKinds =
    [
        ResourceKind.IcuEncounter,
        ResourceKind.IcuProcedure,
        ResourceKind.IcuMedicationAdministration,
        ResourceKind.IcuChartObservation,
        ResourceKind.IcuOutputObservation,
        ResourceKind.IcuProcedureDatetimeObservation,
    ];

    // Engine version 2 gave every patient-scoped kind and the location and medication catalogs a business identifier,
    // and added encounter details, so these goldens were rewritten by (or added at) version 2 or later.
    private static readonly string[] ChangedInVersion2 =
    [
        "golden-encounter.ndjson",
        "golden-location.ndjson",
        "golden-medication-catalog-entry.ndjson",
        "golden-compound-medication.ndjson",
        "golden-medication-request.ndjson",
        "golden-medication-dispense.ndjson",
        "golden-medication-statement.ndjson",
        "golden-medication-administration.ndjson",
        "golden-microbiology-specimen.ndjson",
        "golden-microbiology-observation.ndjson",
        "golden-datetime-observation.ndjson",
        "golden-seed42-f0-location.ndjson",
        "golden-seed42-f0-medication-catalog-entry.ndjson",
        "golden-seed42-f0-compound-medication.ndjson",
    ];

    // Engine version 3 added UCUM system and code to every quantity and corrected status and narrative forms, so these
    // goldens were rewritten by (or added at) version 3 or later.
    private static readonly string[] ChangedInVersion3 =
    [
        "golden-chart-observation.ndjson",
        "golden-lab-observation.ndjson",
        "golden-microbiology-observation.ndjson",
        "golden-seed42-p0-ed-observation.ndjson",
        "golden-seed42-p0-ed-vital-signs-observation.ndjson",
        "golden-seed42-p0-lab-observation.ndjson",
        "golden-seed42-p2-icu-chart-observation.ndjson",
        "golden-seed42-p2-icu-output-observation.ndjson",
        "golden-faults-seed42-p2.txt",
    ];

    // Engine version 4 turned the systematic quirks on (encounter and location period ends, midnight hospital procedure
    // times, and ED events within the earlier ED end), so these goldens were rewritten by (or added at) version 4 or later.
    private static readonly string[] ChangedInVersion4 =
    [
        "golden-seed42-p0-ed-encounter.ndjson",
        "golden-seed42-p0-hospital-encounter.ndjson",
        "golden-seed42-p0-hospital-procedure.ndjson",
        "golden-seed42-p0-ed-procedure.ndjson",
        "golden-seed42-p0-ed-medication-dispense.ndjson",
        "golden-seed42-p0-ed-medication-statement.ndjson",
        "golden-seed42-p0-ed-observation.ndjson",
        "golden-seed42-p0-ed-vital-signs-observation.ndjson",
        "golden-faults-seed42-p2.txt",
    ];

    // Engine version 5 gave the medication kinds acute-care element shapes (inline drug codes, dosages, ICU
    // categories and instants, compound narratives and ingredient references) and the patient and encounter kinds US Core
    // elements (official name, race, ethnicity, birth sex, marital status and language codings; identifier use and
    // assigner, class display, type, service type, priority and the ED arrival source), moved medical record numbers to
    // nine digits, rounded the chain and ED-end shares and authored the hospital last-location overrun, gave the observation,
    // microbiology, procedure and condition kinds FHIR R4 elements (category displays, issued instants, reference ranges, text
    // values, data-absent reasons, notes, hasMember groupings, MICs, procedure category and body site), and its emitter
    // fixtures use synthetic identifiers, so these goldens were rewritten by (or added at) version 5 or later.
    private static readonly string[] ChangedInVersion5 =
    [
        "golden-patient.ndjson",
        "golden-encounter.ndjson",
        "golden-chart-observation.ndjson",
        "golden-lab-observation.ndjson",
        "golden-condition.ndjson",
        "golden-procedure.ndjson",
        "golden-datetime-observation.ndjson",
        "golden-microbiology-specimen.ndjson",
        "golden-microbiology-observation.ndjson",
        "golden-medication-catalog-entry.ndjson",
        "golden-compound-medication.ndjson",
        "golden-medication-request.ndjson",
        "golden-medication-dispense.ndjson",
        "golden-medication-statement.ndjson",
        "golden-medication-administration.ndjson",
        "golden-icu-medication-administration.ndjson",
        "golden-seed42-f0-medication-catalog-entry.ndjson",
        "golden-seed42-f0-compound-medication.ndjson",
        "golden-seed42-p0-patient.ndjson",
        "golden-seed42-p0-hospital-encounter.ndjson",
        "golden-seed42-p0-ed-encounter.ndjson",
        "golden-seed42-p0-hospital-condition.ndjson",
        "golden-seed42-p0-ed-condition.ndjson",
        "golden-seed42-p0-hospital-procedure.ndjson",
        "golden-seed42-p0-ed-procedure.ndjson",
        "golden-seed42-p0-lab-specimen.ndjson",
        "golden-seed42-p0-lab-observation.ndjson",
        "golden-seed42-p0-ed-observation.ndjson",
        "golden-seed42-p0-ed-vital-signs-observation.ndjson",
        "golden-seed42-p0-medication-request.ndjson",
        "golden-seed42-p0-hospital-medication-dispense.ndjson",
        "golden-seed42-p0-ed-medication-dispense.ndjson",
        "golden-seed42-p0-ed-medication-statement.ndjson",
        "golden-seed42-p0-hospital-medication-administration.ndjson",
        "golden-seed42-p2-icu-encounter.ndjson",
        "golden-seed42-p2-icu-procedure.ndjson",
        "golden-seed42-p2-icu-medication-administration.ndjson",
        "golden-seed42-p2-icu-chart-observation.ndjson",
        "golden-seed42-p2-icu-output-observation.ndjson",
        "golden-seed42-p2-icu-procedure-datetime-observation.ndjson",
        "golden-seed42-p2-microbiology-specimen.ndjson",
        "golden-seed42-p2-microbiology-test-observation.ndjson",
        "golden-seed42-p2-microbiology-organism-observation.ndjson",
        "golden-seed42-p2-microbiology-susceptibility-observation.ndjson",
        "golden-faults-seed42-p2.txt",
        "golden-seed42-tiers.txt",
        "golden-seed42-overlay-selection.txt",
    ];

    public static TheoryData<int, ResourceKind> Goldens()
    {
        var data = new TheoryData<int, ResourceKind>();
        foreach (ResourceKind kind in EngineRuns.PatientKinds.Except(IcuKinds).Except(EngineRuns.MicrobiologyKinds))
        {
            data.Add(0, kind);
        }

        foreach (ResourceKind kind in IcuKinds)
        {
            data.Add(IcuPatient, kind);
        }

        foreach (ResourceKind kind in EngineRuns.MicrobiologyKinds)
        {
            data.Add(MicrobiologyPatient, kind);
        }

        return data;
    }

    public static TheoryData<ResourceKind> ReferenceGoldens() => [.. EngineRuns.ReferenceKinds];

    [Theory]
    [MemberData(nameof(Goldens))]
    public void GivenSeed42Patient_WhenGenerated_ThenMatchesGoldens(int patientIndex, ResourceKind kind) =>
        GoldenFile.AssertMatches(
            EngineRuns.GoldenPath(GoldenName(patientIndex, kind)),
            Encoding.UTF8.GetBytes(EngineRuns.Generate(EngineRuns.GoldenModel, Seed, patientIndex, patientIndex + 1).ToNdjson(kind)));

    [Theory]
    [MemberData(nameof(ReferenceGoldens))]
    public void GivenSeed42FacilityZero_WhenReferenceGenerated_ThenMatchesGoldens(ResourceKind kind)
    {
        // Act
        var writer = new InMemoryResourceWriter();
        CohortEngine.Create(EngineRuns.GoldenModel, new EngineOptions(Seed)).GenerateReference(0, writer);

        // Assert
        writer.Get(kind).ShouldNotBeEmpty();
        GoldenFile.AssertMatches(
            EngineRuns.GoldenPath($"golden-seed42-f0-{ResourceKinds.Get(kind).PathSegment}.ndjson"),
            Encoding.UTF8.GetBytes(writer.ToNdjson(kind)));
    }

    [Fact]
    public void GivenSeed42PatientWithEveryFault_WhenGenerated_ThenFaultedResourcesAndLedgerMatchGolden() =>
        GoldenFile.AssertMatches(EngineRuns.GoldenPath($"golden-faults-seed42-p{FaultPatient}.txt"), Encoding.UTF8.GetBytes(RenderFaulted()));

    [Fact]
    public void GivenFaultGoldenPatient_WhenGenerated_ThenEveryFaultIsPinned()
    {
        // Act
        HashSet<FaultKind> pinned = [.. Faulted().Ledger.Records.Select(record => record.Fault)];

        // Assert
        pinned.ShouldBe(FaultModels.AllFaults, ignoreOrder: true);
        EngineRuns.FaultGoldenModel.Model.Messiness.Faults.Keys.ShouldBe(FaultModels.AllFaults.Select(fault => fault.ToString()), ignoreOrder: true);
    }

    [Fact]
    public void GivenGoldenPatients_WhenGenerated_ThenEveryPatientKindIsPinnedByAtLeastOneResource()
    {
        // Act
        InMemoryResourceWriter patientZero = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, 1);
        InMemoryResourceWriter icuPatient = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, IcuPatient, IcuPatient + 1);
        InMemoryResourceWriter microbiologyPatient = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, MicrobiologyPatient, MicrobiologyPatient + 1);

        // Assert
        EngineRuns.PatientKinds.Except(IcuKinds).Except(EngineRuns.MicrobiologyKinds).ShouldAllBe(kind => patientZero.Get(kind).Count > 0);
        IcuKinds.ShouldAllBe(kind => icuPatient.Get(kind).Count > 0);
        EngineRuns.MicrobiologyKinds.ShouldAllBe(kind => microbiologyPatient.Get(kind).Count > 0);
    }

    [Fact]
    public void GivenEngineVersion_WhenGoldensRead_ThenHeadersMatch()
    {
        // Arrange
        Dictionary<string, int> versions = Directory.GetFiles(Path.GetDirectoryName(EngineRuns.GoldenPath("golden-model.json"))!, "golden-*.*")
            .Where(path => !Path.GetFileName(path).StartsWith("golden-model", StringComparison.Ordinal))
            .ToDictionary(path => Path.GetFileName(path)!, GoldenFile.StoredVersion);
        IEnumerable<string> patientGoldens = Goldens().Select(row => GoldenName((int)row[0], (ResourceKind)row[1]));

        // Act / Assert: no golden is newer than the engine; every golden this version changed or added carries it.
        CohortInfo.EngineVersion.ShouldBeGreaterThanOrEqualTo(5);
        versions.Values.ShouldAllBe(version => version >= 1 && version <= CohortInfo.EngineVersion);
        foreach (string name in ChangedInVersion2.Concat(patientGoldens))
        {
            versions.ShouldContainKey(name);
            versions[name].ShouldBeGreaterThanOrEqualTo(2, name);
        }

        foreach (string name in ChangedInVersion3)
        {
            versions.ShouldContainKey(name);
            versions[name].ShouldBeGreaterThanOrEqualTo(3, name);
        }

        foreach (string name in ChangedInVersion4)
        {
            versions.ShouldContainKey(name);
            versions[name].ShouldBeGreaterThanOrEqualTo(4, name);
        }

        foreach (string name in ChangedInVersion5)
        {
            versions.ShouldContainKey(name);
            versions[name].ShouldBeGreaterThanOrEqualTo(5, name);
        }
    }

    private static (InMemoryResourceWriter Writer, RecordingFaultLedger Ledger) Faulted()
    {
        var writer = new InMemoryResourceWriter();
        var ledger = new RecordingFaultLedger();
        CohortEngine.Create(EngineRuns.FaultGoldenModel, new EngineOptions(Seed)).GeneratePatient(FaultPatient, writer, ledger);
        return (writer, ledger);
    }

    // The ledger, one "kind id fault" line per record in record order, then each kind's resources the ledger names, in
    // emission order under a "## kind" line. Unfaulted resources keep their clean bytes, which the other goldens pin.
    private static string RenderFaulted()
    {
        (InMemoryResourceWriter writer, RecordingFaultLedger ledger) = Faulted();
        HashSet<string> faulted = [.. ledger.Records.Select(record => record.ResourceId)];
        var text = new StringBuilder("## ledger\n");
        foreach (FaultRecord record in ledger.Records)
        {
            text.Append(ResourceKinds.Get(record.Kind).Name).Append(' ').Append(record.ResourceId).Append(' ').Append(record.Fault).Append('\n');
        }

        foreach (ResourceKindInfo kind in ResourceKinds.All)
        {
            List<byte[]> resources = [.. writer.Get(kind.Kind).Where(resource => faulted.Contains(FaultRun.Id(resource)))];
            if (resources.Count > 0)
            {
                text.Append("## ").Append(kind.Name).Append('\n');
                foreach (byte[] resource in resources)
                {
                    text.Append(Encoding.UTF8.GetString(resource)).Append('\n');
                }
            }
        }

        return text.ToString();
    }

    private static string GoldenName(int patientIndex, ResourceKind kind) =>
        $"golden-seed42-p{patientIndex}-{ResourceKinds.Get(kind).PathSegment}.ndjson";
}
