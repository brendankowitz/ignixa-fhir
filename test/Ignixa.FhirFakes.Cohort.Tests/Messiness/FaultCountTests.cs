// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Reflection;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Messiness;

/// <summary>
/// The fault ledger through the public engine API: a ledger observes the output without changing it, a
/// <see cref="FaultCounter"/> counts exactly what a recording ledger records, and under the heavy-tail cap only the
/// faults of resources actually written reach the ledger.
/// </summary>
public class FaultCountTests
{
    private const ulong Seed = 42;
    private const int Patients = 12;

    // The shipped default model (default messiness on) at reduced chart density, uncapped and capped.
    private static readonly Lazy<EffectiveModel> Default = new(() => Patched("""{"volumes":{"chart":{"density":0.1}}}"""));
    private static readonly Lazy<EffectiveModel> Capped = new(() => Patched("""{"volumes":{"chart":{"density":0.1},"maxResourcesPerPatient":150}}"""));

    [Fact]
    public void GivenCohortEngine_WhenItsPublicSurfaceIsRead_ThenGeneratePatientTakesAnOptionalLedger()
    {
        // Act
        MethodInfo[] overloads = [.. typeof(CohortEngine).GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(method => method.Name == nameof(CohortEngine.GeneratePatient))];

        // Assert
        overloads.Length.ShouldBe(1);
        ParameterInfo[] parameters = overloads[0].GetParameters();
        parameters.Select(parameter => parameter.ParameterType).ShouldBe([typeof(long), typeof(IResourceWriter), typeof(IFaultLedger)]);
        parameters[2].ShouldSatisfyAllConditions(
            ledger => ledger.Name.ShouldBe("ledger"),
            ledger => ledger.IsOptional.ShouldBeTrue(),
            ledger => ledger.DefaultValue.ShouldBeNull());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GivenDefaultModel_WhenGeneratedWithAndWithoutALedger_ThenTheBytesAreIdentical(bool capped)
    {
        // Arrange
        EffectiveModel model = capped ? Capped.Value : Default.Value;

        // Act
        (InMemoryResourceWriter without, _) = Generate(model, ledger: null);
        (InMemoryResourceWriter with, IReadOnlyList<FaultRecord> records) = Generate(model, new RecordingFaultLedger());

        // Assert
        records.ShouldNotBeEmpty();
        EngineRuns.Render(with).ShouldBe(EngineRuns.Render(without));
    }

    [Fact]
    public void GivenDefaultModel_WhenCountedAndRecorded_ThenTheCountsAreTheRecordsByFaultName()
    {
        // Arrange
        var counter = new FaultCounter();

        // Act
        Generate(Default.Value, counter);
        (_, IReadOnlyList<FaultRecord> records) = Generate(Default.Value, new RecordingFaultLedger());

        // Assert
        Dictionary<string, long> expected = records
            .GroupBy(record => record.Fault.ToString())
            .ToDictionary(group => group.Key, group => (long)group.Count(), StringComparer.Ordinal);
        expected.Count.ShouldBeGreaterThan(3);
        counter.Counts.Keys.ShouldBe(expected.Keys.Order(StringComparer.Ordinal));
        counter.Counts.ShouldAllBe(pair => pair.Value == expected[pair.Key]);
    }

    [Fact]
    public void GivenHeavyTailCap_WhenGeneratedWithALedger_ThenEveryRecordNamesAWrittenResource()
    {
        // Act
        (InMemoryResourceWriter writer, IReadOnlyList<FaultRecord> records) = Generate(Capped.Value, new RecordingFaultLedger());
        (InMemoryResourceWriter uncappedWriter, IReadOnlyList<FaultRecord> uncapped) = Generate(Default.Value, new RecordingFaultLedger());

        // Assert
        HashSet<(ResourceKind, string)> written = Ids(writer);
        written.Count.ShouldBeLessThan(Ids(uncappedWriter).Count, "the cap must drop resources");
        records.Count.ShouldBeLessThan(uncapped.Count, "the dropped resources must have carried faults");
        records.Where(record => !written.Contains((record.Kind, record.ResourceId))).ShouldBeEmpty();
        records.ShouldBe([.. uncapped.Where(record => written.Contains((record.Kind, record.ResourceId)))]);
    }

    private static EffectiveModel Patched(string patchJson) =>
        ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("patch", JsonNode.Parse(patchJson)!.AsObject())]);

    // Patients [0, Patients) through the public API, one engine; the records are those of a RecordingFaultLedger.
    private static (InMemoryResourceWriter Writer, IReadOnlyList<FaultRecord> Records) Generate(EffectiveModel model, IFaultLedger? ledger)
    {
        CohortEngine engine = CohortEngine.Create(model, new EngineOptions(Seed));
        var writer = new InMemoryResourceWriter();
        for (long i = 0; i < Patients; i++)
        {
            if (ledger is null)
            {
                engine.GeneratePatient(i, writer);
            }
            else
            {
                engine.GeneratePatient(i, writer, ledger);
            }
        }

        return (writer, ledger is RecordingFaultLedger recording ? recording.Records : []);
    }

    private static HashSet<(ResourceKind, string)> Ids(InMemoryResourceWriter writer) =>
        [.. ResourceKinds.All.SelectMany(info => writer.Get(info.Kind).Select(resource => (info.Kind, FaultRun.Id(resource))))];
}
