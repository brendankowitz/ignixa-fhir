// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

/// <summary>
/// <c>volumes.maxResourcesPerPatient</c> keeps a patient's parents and drops the trailing resources of its leaf-most
/// kinds, so a capped patient is a per-kind prefix of the uncapped one and no kept resource references a dropped one.
/// </summary>
public class HeavyTailCapTests
{
    private const ulong Seed = 42;
    private const int Patients = 40;
    private const int SweepPatients = 80;

    private static readonly ResourceKind[] SkeletonKinds = [ResourceKind.Patient, .. EngineRuns.EncounterKinds];

    [Fact]
    public void GivenCap_WhenPatientExceeds_ThenTruncatedChildrenCountedAndNoDangling()
    {
        // Arrange
        const int Cap = 60;
        EffectiveModel capped = EngineRuns.Patched($$$"""{"volumes":{"maxResourcesPerPatient":{{{Cap}}}}}""");
        CohortEngine uncappedEngine = CohortEngine.Create(EngineRuns.GoldenModel, new EngineOptions(Seed));
        CohortEngine cappedEngine = CohortEngine.Create(capped, new EngineOptions(Seed));
        var run = new InMemoryResourceWriter();
        int truncatedPatients = 0;

        // Act / Assert
        for (long i = 0; i < Patients; i++)
        {
            if (cappedEngine.FacilityCount(i) == cappedEngine.FacilityOf(i))
            {
                cappedEngine.GenerateReference(cappedEngine.FacilityOf(i), run);
            }

            var full = new InMemoryResourceWriter();
            var kept = new InMemoryResourceWriter();
            uncappedEngine.GeneratePatient(i, full).ShouldBe(0);
            long truncated = cappedEngine.GeneratePatient(i, kept);
            cappedEngine.GeneratePatient(i, run);

            long fullCount = Count(full);
            long keptCount = Count(kept);
            keptCount.ShouldBe(fullCount - truncated);
            keptCount.ShouldBeLessThanOrEqualTo(Math.Max(Cap, SkeletonKinds.Sum(kind => full.Get(kind).Count)));
            (truncated > 0).ShouldBe(fullCount > Cap);
            truncatedPatients += truncated > 0 ? 1 : 0;
            foreach (ResourceKindInfo kind in ResourceKinds.All)
            {
                // Each kind keeps a prefix of its resources, in emission order.
                kept.Get(kind.Kind).ShouldBe(full.Get(kind.Kind).Take(kept.Get(kind.Kind).Count), $"patient {i} {kind.Name}");
            }

            foreach (ResourceKind kind in SkeletonKinds)
            {
                kept.Get(kind).Count.ShouldBe(full.Get(kind).Count);
            }
        }

        truncatedPatients.ShouldBeGreaterThan(0, "the sample must hold patients above the cap");
        truncatedPatients.ShouldBeLessThan(Patients, "the sample must hold patients below the cap");
        ReferenceCensus.Dangling(run).ShouldBeEmpty();
    }

    [Fact]
    public void GivenCapBelowSkeleton_WhenGenerated_ThenOnlyPatientAndEncountersKept()
    {
        // Arrange
        CohortEngine engine = CohortEngine.Create(EngineRuns.Patched("""{"volumes":{"maxResourcesPerPatient":1}}"""), new EngineOptions(Seed));
        var kept = new InMemoryResourceWriter();
        var full = new InMemoryResourceWriter();
        CohortEngine.Create(EngineRuns.GoldenModel, new EngineOptions(Seed)).GeneratePatient(3, full);

        // Act
        long truncated = engine.GeneratePatient(3, kept);

        // Assert
        ResourceKinds.All.Where(kind => kept.Get(kind.Kind).Count > 0).Select(kind => kind.Kind).ShouldBe(
            SkeletonKinds.Where(kind => full.Get(kind).Count > 0));
        truncated.ShouldBe(Count(full) - Count(kept));
        engine.GenerateReference(engine.FacilityOf(3), kept);
        ReferenceCensus.Dangling(kept).ShouldBeEmpty();
    }

    [Fact]
    public void GivenCapAboveEveryPatient_WhenGenerated_ThenOutputUnchangedAndNothingTruncated()
    {
        // Arrange
        EffectiveModel capped = EngineRuns.Patched("""{"volumes":{"maxResourcesPerPatient":100000000}}""");
        CohortEngine engine = CohortEngine.Create(capped, new EngineOptions(Seed));
        var writer = new InMemoryResourceWriter();
        long truncated = 0;

        // Act
        for (long i = 0; i < 10; i++)
        {
            truncated += engine.GeneratePatient(i, writer);
        }

        // Assert
        truncated.ShouldBe(0);
        EngineRuns.Render(writer).ShouldBe(EngineRuns.Render(EngineRuns.Generate(EngineRuns.GoldenModel, Seed, 0, 10)));
    }

    [Fact]
    public void GivenCap_WhenSamePatientGeneratedTwice_ThenSameBytes()
    {
        // Arrange
        CohortEngine engine = CohortEngine.Create(EngineRuns.Patched("""{"volumes":{"maxResourcesPerPatient":25}}"""), new EngineOptions(Seed));
        var first = new InMemoryResourceWriter();
        var second = new InMemoryResourceWriter();

        // Act
        engine.GeneratePatient(5, first);
        engine.GeneratePatient(6, new NullResourceWriter());
        engine.GeneratePatient(5, second);

        // Assert
        EngineRuns.Render(second).ShouldBe(EngineRuns.Render(first));
    }

    [Fact]
    public void GivenCountsCuttingSusceptibilitiesPartway_WhenPlanned_ThenEveryMicrobiologyResultKindIsEmptiedAndTheRestKept()
    {
        // Arrange: the cap cuts 4 of 10 susceptibilities, the highest kind present.
        NullResourceWriter counts = Counts(
            (ResourceKind.Patient, 1), (ResourceKind.HospitalEncounter, 1), (ResourceKind.MicrobiologySpecimen, 2), (ResourceKind.LabObservation, 5),
            (ResourceKind.MicrobiologyTestObservation, 2), (ResourceKind.MicrobiologyOrganismObservation, 3), (ResourceKind.MicrobiologySusceptibilityObservation, 10));

        // Act
        InMemoryResourceWriter kept = Replay(counts, counts.TotalResources - 4, out long dropped);

        // Assert
        kept.Get(ResourceKind.MicrobiologyTestObservation).ShouldBeEmpty();
        kept.Get(ResourceKind.MicrobiologyOrganismObservation).ShouldBeEmpty();
        kept.Get(ResourceKind.MicrobiologySusceptibilityObservation).ShouldBeEmpty();
        kept.Get(ResourceKind.LabObservation).Count.ShouldBe(5);
        kept.Get(ResourceKind.MicrobiologySpecimen).Count.ShouldBe(2);
        dropped.ShouldBe(15);
    }

    [Theory]
    [InlineData(ResourceKind.MicrobiologyOrganismObservation)]
    [InlineData(ResourceKind.MicrobiologyTestObservation)]
    public void GivenCountsCuttingALowerMicrobiologyKindPartway_WhenPlanned_ThenEveryMicrobiologyResultKindIsEmptied(ResourceKind cut)
    {
        // Arrange: no kind above the cut kind has resources, so the cap cuts one of its three.
        var present = new List<(ResourceKind, long)> { (ResourceKind.Patient, 1), (ResourceKind.HospitalEncounter, 1), (ResourceKind.MicrobiologyTestObservation, 3) };
        if (cut == ResourceKind.MicrobiologyOrganismObservation)
        {
            present.Add((ResourceKind.MicrobiologyOrganismObservation, 3));
        }

        NullResourceWriter counts = Counts([.. present]);

        // Act
        InMemoryResourceWriter kept = Replay(counts, counts.TotalResources - 1, out long dropped);

        // Assert
        kept.Get(ResourceKind.MicrobiologyTestObservation).ShouldBeEmpty();
        kept.Get(ResourceKind.MicrobiologyOrganismObservation).ShouldBeEmpty();
        dropped.ShouldBe(counts.TotalResources - 2);
    }

    [Fact]
    public void GivenCountsCuttingOnlyChartKinds_WhenPlanned_ThenMicrobiologyKindsAreKeptWhole()
    {
        // Arrange
        NullResourceWriter counts = Counts(
            (ResourceKind.Patient, 1), (ResourceKind.HospitalEncounter, 1), (ResourceKind.MicrobiologyTestObservation, 2),
            (ResourceKind.MicrobiologyOrganismObservation, 3), (ResourceKind.MicrobiologySusceptibilityObservation, 10), (ResourceKind.IcuChartObservation, 20));

        // Act
        InMemoryResourceWriter kept = Replay(counts, counts.TotalResources - 5, out long dropped);

        // Assert
        kept.Get(ResourceKind.IcuChartObservation).Count.ShouldBe(15);
        kept.Get(ResourceKind.MicrobiologySusceptibilityObservation).Count.ShouldBe(10);
        kept.Get(ResourceKind.MicrobiologyOrganismObservation).Count.ShouldBe(3);
        dropped.ShouldBe(5);
    }

    [Fact]
    public void GivenEveryCutPointOfEveryPatient_WhenTruncated_ThenNoKeptResourceReferencesADroppedOne()
    {
        // Arrange: for each patient and each truncatable kind it has, caps that cut one, half and all of that kind's
        // resources (every kind above it emptied), replayed through the planned writer as the engine regenerates them.
        CohortEngine engine = CohortEngine.Create(EngineRuns.GoldenModel, new EngineOptions(Seed));
        int cases = 0;
        int partialSusceptibilities = 0;
        List<string> failures = [];

        for (long i = 0; i < SweepPatients; i++)
        {
            var reference = new InMemoryResourceWriter();
            engine.GenerateReference(engine.FacilityOf(i), reference);
            var full = new InMemoryResourceWriter();
            engine.GeneratePatient(i, full);
            NullResourceWriter counts = CountsOf(full);

            long above = 0;
            for (int kind = ResourceKinds.All.Count - 1; kind > (int)ResourceKind.IcuEncounter; kind--)
            {
                long count = counts.Resources((ResourceKind)kind);
                foreach (long cut in new[] { 1, (count + 1) / 2, count }.Where(cut => cut > 0 && count > 0).Distinct())
                {
                    long cap = counts.TotalResources - above - cut;
                    var kept = new InMemoryResourceWriter();
                    ReplayInto(full, TruncatingResourceWriter.ForCap(counts, Math.Max(cap, 1), kept, ledger: null));
                    Copy(reference, kept);
                    cases++;
                    partialSusceptibilities += kind == (int)ResourceKind.MicrobiologySusceptibilityObservation && cut < count
                        && counts.Resources(ResourceKind.MicrobiologyOrganismObservation) > 0 ? 1 : 0;
                    List<(string Path, string Reference)> dangling = ReferenceCensus.Dangling(kept);
                    if (dangling.Count > 0)
                    {
                        failures.Add($"patient {i} cap {cap} ({(ResourceKind)kind} cut by {cut}): {dangling[0].Path} -> {dangling[0].Reference} and {dangling.Count - 1} more");
                    }
                }

                above += count;
            }
        }

        // Assert
        cases.ShouldBeGreaterThan(500);
        partialSusceptibilities.ShouldBeGreaterThan(0, "the sweep must cut susceptibilities partway beside their organisms");
        failures.ShouldBeEmpty();
    }

    [Fact]
    public void GivenTheDefaultModelAndACapThatCutsSusceptibilitiesPartway_WhenGenerated_ThenNoReferenceDangles()
    {
        // Arrange: the default model's patient 185 at a cap of 800 keeps a prefix of its susceptibilities only.
        EffectiveModel model = ModelLoader.Load([ModelLoader.ReadDefaultLayer(), ModelLoader.ReadLayer("cap", """{"volumes":{"maxResourcesPerPatient":800}}"""u8)]);
        CohortEngine engine = CohortEngine.Create(model, new EngineOptions(Seed));
        var writer = new InMemoryResourceWriter();
        engine.GenerateReference(engine.FacilityOf(185), writer);

        // Act
        long truncated = engine.GeneratePatient(185, writer);

        // Assert
        truncated.ShouldBeGreaterThan(0);
        ReferenceCensus.Dangling(writer).ShouldBeEmpty();
    }

    private static NullResourceWriter Counts(params (ResourceKind Kind, long Count)[] kinds)
    {
        var counts = new NullResourceWriter();
        foreach ((ResourceKind kind, long count) in kinds)
        {
            for (long n = 0; n < count; n++)
            {
                counts.Write(kind, "{}"u8);
            }
        }

        return counts;
    }

    private static NullResourceWriter CountsOf(InMemoryResourceWriter writer)
    {
        var counts = new NullResourceWriter();
        ReplayInto(writer, counts);
        return counts;
    }

    // Writes every resource of counts (one byte each) through the writer planned for cap, keeping what it forwards.
    private static InMemoryResourceWriter Replay(NullResourceWriter counts, long cap, out long dropped)
    {
        var kept = new InMemoryResourceWriter();
        TruncatingResourceWriter truncating = TruncatingResourceWriter.ForCap(counts, cap, kept, ledger: null);
        foreach (ResourceKindInfo kind in ResourceKinds.All)
        {
            for (long n = 0; n < counts.Resources(kind.Kind); n++)
            {
                truncating.Write(kind.Kind, "{}"u8);
            }
        }

        dropped = truncating.Dropped;
        return kept;
    }

    // Truncation keeps a per-kind prefix, so replaying each kind in emission order is what regenerating the patient does.
    private static void ReplayInto(InMemoryResourceWriter source, IResourceWriter target)
    {
        foreach (ResourceKindInfo kind in ResourceKinds.All)
        {
            foreach (byte[] resource in source.Get(kind.Kind))
            {
                target.Write(kind.Kind, resource);
            }
        }
    }

    private static void Copy(InMemoryResourceWriter source, InMemoryResourceWriter target) => ReplayInto(source, target);

    private static long Count(InMemoryResourceWriter writer) => ResourceKinds.All.Sum(kind => (long)writer.Get(kind.Kind).Count);
}
