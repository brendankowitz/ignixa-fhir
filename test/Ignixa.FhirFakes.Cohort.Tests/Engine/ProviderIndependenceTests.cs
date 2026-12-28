// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

/// <summary>
/// Guarantee 5: changing one provider's model section changes no other provider's bytes, because
/// each provider draws only from its own keys (common random numbers).
/// </summary>
public class ProviderIndependenceTests
{
    private const ulong Seed = 42;
    private const int Patients = 40;

    // One change per model section: the kinds the section's provider writes, and which of them the change must show in. A
    // death also ends its hospital encounter with the disposition for one, so that encounter may follow deceasedShare.
    private static readonly Dictionary<string, Section> Sections = new(StringComparer.Ordinal)
    {
        ["chart"] = new(
            """{"items":{"chart":{"8867-4":{"values":{"family":"quantiles","knots":[100,110,120,130,140]}}}}}""",
            [ResourceKind.IcuChartObservation],
            [ResourceKind.IcuChartObservation]),
        ["lab"] = new(
            """{"items":{"lab":{"2951-2":{"values":{"family":"const","value":150,"knots":null}}}},"panels":{"lactate":{"weight":5}},"volumes":{"lab":{"density":2}}}""",
            [ResourceKind.LabObservation, ResourceKind.LabSpecimen],
            [ResourceKind.LabObservation, ResourceKind.LabSpecimen]),
        ["population.gender"] = new(
            """{"population":{"gender":{"weights":{"female":9}}}}""",
            [ResourceKind.Patient],
            [ResourceKind.Patient]),
        ["population.deceasedShare"] = new(
            """{"population":{"deceasedShare":1}}""",
            [ResourceKind.Patient, ResourceKind.HospitalEncounter],
            [ResourceKind.Patient, ResourceKind.HospitalEncounter]),
        ["diagnosis"] = new(
            """{"items":{"diagnosis":{"I10":{"weight":40}},"procedure":{"5A1955Z":{"weight":9}}},"volumes":{"diagnosis":{"density":2},"procedureEvent":{"density":2}}}""",
            EngineRuns.DiagnosisKinds,
            [ResourceKind.HospitalCondition, ResourceKind.HospitalProcedure, ResourceKind.IcuProcedure]),
        ["medication"] = new(
            """{"items":{"drug":{"161":{"weight":9}}},"volumes":{"medication":{"density":2},"icuMedication":{"density":2}},"chains":{"requestToDispense":{"share":0.5}}}""",
            EngineRuns.MedicationKinds,
            [ResourceKind.MedicationRequest, ResourceKind.HospitalMedicationDispense, ResourceKind.IcuMedicationAdministration]),
        ["microbiology"] = new(
            """
            {"items":{"organism":{"112283007":{"weight":9}},"antibiotic":{"18864-9":{"resistant":0.9}}},
             "volumes":{"microbiology":{"density":2}},"chains":{"testToOrganism":{"share":0.9}}}
            """,
            EngineRuns.MicrobiologyKinds,
            EngineRuns.MicrobiologyKinds),
    };

    private static readonly InMemoryResourceWriter Base = EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, Patients);

    private static readonly Dictionary<string, Lazy<InMemoryResourceWriter>> Changed = Sections.ToDictionary(
        section => section.Key,
        section => new Lazy<InMemoryResourceWriter>(() => EngineRuns.Generate(EngineRuns.Patched(section.Value.Patch), Seed, 0, Patients)),
        StringComparer.Ordinal);

    public static TheoryData<string, ResourceKind> OtherProvidersKinds() => Rows(section => EngineRuns.PatientKinds.Except(section.OwnKinds));

    public static TheoryData<string, ResourceKind> ChangedKinds() => Rows(section => section.ChangedKinds);

    [Theory]
    [MemberData(nameof(OtherProvidersKinds))]
    public void GivenOneModelSectionChanged_WhenGenerated_ThenOtherProvidersBytesUnchanged(string section, ResourceKind kind)
    {
        // Arrange: an empty kind would make the comparison vacuous.
        Base.Get(kind).ShouldNotBeEmpty();

        // Act / Assert
        Changed[section].Value.ToNdjson(kind).ShouldBe(Base.ToNdjson(kind));
    }

    [Theory]
    [MemberData(nameof(ChangedKinds))]
    public void GivenOneModelSectionChanged_WhenGenerated_ThenItsOwnBytesChange(string section, ResourceKind kind) =>
        Changed[section].Value.ToNdjson(kind).ShouldNotBe(Base.ToNdjson(kind));

    [Fact]
    public void GivenChartDensityHalved_WhenGenerated_ThenRetainedEventsKeepTheirBytes()
    {
        // Arrange
        double halved = EngineRuns.GoldenModel.Model.Volumes.Chart!.Density / 2;
        EffectiveModel thinned = EngineRuns.Patched("""{"volumes":{"chart":{"density":""" + halved.ToString(CultureInfo.InvariantCulture) + "}}}");

        // Act
        IReadOnlyList<byte[]> thinnedChart = EngineRuns.Generate(thinned, Seed, 0, Patients).Get(ResourceKind.IcuChartObservation);

        // Assert
        thinnedChart.Count.ShouldBeGreaterThan(0);
        thinnedChart.Count.ShouldBeLessThan(Base.Get(ResourceKind.IcuChartObservation).Count);
        HashSet<string> baseLines = [.. Base.Get(ResourceKind.IcuChartObservation).Select(Convert.ToBase64String)];
        thinnedChart.ShouldAllBe(line => baseLines.Contains(Convert.ToBase64String(line)));
    }

    private static TheoryData<string, ResourceKind> Rows(Func<Section, IEnumerable<ResourceKind>> kinds)
    {
        TheoryData<string, ResourceKind> rows = [];
        foreach ((string name, Section section) in Sections)
        {
            foreach (ResourceKind kind in kinds(section))
            {
                rows.Add(name, kind);
            }
        }

        return rows;
    }

    private sealed record Section(string Patch, ResourceKind[] OwnKinds, ResourceKind[] ChangedKinds);
}
