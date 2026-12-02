// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Messiness;

public class MessinessContextTests
{
    private const ulong Seed = 20261124;
    private const ResourceKind Lab = ResourceKind.LabObservation;
    private const ResourceKind Chart = ResourceKind.IcuChartObservation;

    // The default model without its fault rates, so each test's patch states every rate in force.
    private static readonly Lazy<ModelLayer> DefaultLayer = new(() =>
    {
        JsonObject merged = ModelLoader.LoadDefault().Merged;
        merged["messiness"] = new JsonObject { ["scale"] = 1 };
        return new ModelLayer("default", merged);
    });

    [Fact]
    public void GivenScaleZero_WhenDecided_ThenAlwaysFalse()
    {
        // Arrange
        MessinessContext context = Context(Seed, """{"scale":0,"faults":{"UnitVariant":{"LabObservation":1}}}""");

        // Act / Assert
        Keys(10_000).ShouldAllBe(key => !context.Decide(Lab, key, FaultKind.UnitVariant));
    }

    [Fact]
    public void GivenScaleTenAndRateHalf_WhenDecided_ThenAlwaysTrue()
    {
        // Arrange
        MessinessContext context = Context(Seed, """{"scale":10,"faults":{"UnitVariant":{"LabObservation":0.5}}}""");

        // Act / Assert
        Keys(10_000).ShouldAllBe(key => context.Decide(Lab, key, FaultKind.UnitVariant));
    }

    [Fact]
    public void GivenRateOneAtScaleOne_WhenDecided_ThenAlwaysTrue()
    {
        // Arrange
        MessinessContext context = Context(Seed, """{"faults":{"MissingUnit":{"IcuChartObservation":1}}}""");

        // Act / Assert
        Keys(10_000).ShouldAllBe(key => context.Decide(Chart, key, FaultKind.MissingUnit));
    }

    [Fact]
    public void GivenApplicableKindWithoutRate_WhenDecided_ThenAlwaysFalse()
    {
        // Arrange
        MessinessContext context = Context(Seed, """{"scale":1000,"faults":{"UnitVariant":{"LabObservation":1}}}""");

        // Act / Assert
        Keys(1_000).ShouldAllBe(key => !context.Decide(Chart, key, FaultKind.UnitVariant) && !context.Decide(Lab, key, FaultKind.MissingUnit));
    }

    [Fact]
    public void GivenRate0_05_WhenDecidedOver100k_ThenWithinBinomialBounds()
    {
        // Arrange
        const int Trials = 100_000;
        const double Rate = 0.05;
        MessinessContext context = Context(Seed, """{"faults":{"MissingUnit":{"LabObservation":0.05}}}""");

        // Act
        int faulted = Keys(Trials).Count(key => context.Decide(Lab, key, FaultKind.MissingUnit));

        // Assert
        double mean = Trials * Rate;
        double bound = 5 * Math.Sqrt(Trials * Rate * (1 - Rate));
        Math.Abs(faulted - mean).ShouldBeLessThan(bound);
    }

    [Fact]
    public void GivenRateAndScale_WhenDecidedOver100k_ThenRateIsTheirProduct()
    {
        // Arrange
        const int Trials = 100_000;
        const double Rate = 0.3;
        MessinessContext context = Context(Seed, """{"scale":2,"faults":{"SentinelValue":{"IcuChartObservation":0.15}}}""");

        // Act
        int faulted = Keys(Trials).Count(key => context.Decide(Chart, key, FaultKind.SentinelValue));

        // Assert
        Math.Abs(faulted - (Trials * Rate)).ShouldBeLessThan(5 * Math.Sqrt(Trials * Rate * (1 - Rate)));
    }

    [Fact]
    public void GivenSameInputs_WhenDecidedTwice_ThenEqual()
    {
        // Arrange
        const string Messiness = """{"faults":{"UnitVariant":{"LabObservation":0.4},"MissingUnit":{"LabObservation":0.2}}}""";
        MessinessContext first = Context(Seed, Messiness);
        MessinessContext second = Context(Seed, Messiness);
        ulong[] keys = Keys(10_000);

        // Act
        bool[] forward = [.. keys.Select(key => first.Decide(Lab, key, FaultKind.UnitVariant))];
        bool[] backward = [.. Enumerable.Reverse(keys).Select(key => second.Decide(Lab, key, FaultKind.UnitVariant)).Reverse()];
        bool[] again = [.. keys.Select(key => first.Decide(Lab, key, FaultKind.UnitVariant))];

        // Assert
        backward.ShouldBe(forward);
        again.ShouldBe(forward);
        forward.ShouldContain(true);
        forward.ShouldContain(false);
    }

    [Fact]
    public void GivenOtherSeed_WhenDecided_ThenDecisionsDiffer()
    {
        // Arrange
        const string Messiness = """{"faults":{"UnitVariant":{"LabObservation":0.5}}}""";
        MessinessContext first = Context(Seed, Messiness);
        MessinessContext second = Context(Seed + 1, Messiness);

        // Act
        int differing = Keys(10_000).Count(key => first.Decide(Lab, key, FaultKind.UnitVariant) != second.Decide(Lab, key, FaultKind.UnitVariant));

        // Assert: independent fair coins differ about half the time.
        differing.ShouldBeInRange(4_500, 5_500);
    }

    [Fact]
    public void GivenOtherFaultsAndKindsRated_WhenDecided_ThenDecisionUnchanged()
    {
        // Arrange
        MessinessContext alone = Context(Seed, """{"faults":{"UnitVariant":{"LabObservation":0.3}}}""");
        MessinessContext crowded = Context(
            Seed,
            """{"faults":{"UnitVariant":{"LabObservation":0.3,"IcuChartObservation":0.9},"MissingUnit":{"LabObservation":0.7},"CorrectedStatus":{"LabObservation":0.5}}}""");

        // Act / Assert
        Keys(10_000).ShouldAllBe(key => alone.Decide(Lab, key, FaultKind.UnitVariant) == crowded.Decide(Lab, key, FaultKind.UnitVariant));
    }

    [Fact]
    public void GivenProviderDrawsInterleaved_WhenDecided_ThenDecisionUnchanged()
    {
        // Arrange
        MessinessContext context = Context(Seed, """{"faults":{"UnitVariant":{"LabObservation":0.3}}}""");
        ulong[] keys = Keys(1_000);
        bool[] expected = [.. keys.Select(key => context.Decide(Lab, key, FaultKind.UnitVariant))];

        // Act
        var interleaved = new bool[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            _ = KeyedRandom.NextUInt64(new DrawKey(Seed, i, ProviderIds.Labs, (ulong)i, 0));
            interleaved[i] = context.Decide(Lab, keys[i], FaultKind.UnitVariant);
        }

        // Assert
        interleaved.ShouldBe(expected);
    }

    [Fact]
    public void GivenHigherRate_WhenDecided_ThenFaultedSetGrowsMonotonically()
    {
        // Arrange
        MessinessContext low = Context(Seed, """{"faults":{"UnitVariant":{"LabObservation":0.1}}}""");
        MessinessContext high = Context(Seed, """{"faults":{"UnitVariant":{"LabObservation":0.3}}}""");

        // Act / Assert
        Keys(10_000).ShouldAllBe(key => !low.Decide(Lab, key, FaultKind.UnitVariant) || high.Decide(Lab, key, FaultKind.UnitVariant));
    }

    [Fact]
    public void GivenTwoFaultsOnSameResources_WhenDecided_ThenIndependent()
    {
        // Arrange
        const int Trials = 100_000;
        MessinessContext context = Context(Seed, """{"faults":{"UnitVariant":{"LabObservation":0.5},"MissingUnit":{"LabObservation":0.5}}}""");

        // Act
        int both = Keys(Trials).Count(key => context.Decide(Lab, key, FaultKind.UnitVariant) && context.Decide(Lab, key, FaultKind.MissingUnit));

        // Assert
        Math.Abs(both - (Trials * 0.25)).ShouldBeLessThan(5 * Math.Sqrt(Trials * 0.25 * 0.75));
    }

    [Fact]
    public void GivenFaultThatDoesNotApplyToKind_WhenDecided_ThenThrows()
    {
        // Arrange
        MessinessContext context = Context(Seed, """{"faults":{}}""");

        // Act / Assert
        Should.Throw<ArgumentException>(() => context.Decide(ResourceKind.Patient, 1, FaultKind.UnitVariant)).Message.ShouldContain("Patient");
    }

    [Fact]
    public void GivenUniform_WhenSampled_ThenUsesFull53Bits()
    {
        // Arrange
        const double TwoTo53 = 9007199254740992.0;
        MessinessContext context = Context(Seed, """{"faults":{}}""");

        // Act
        ulong[] scaled = [.. Keys(4_096).Select(key => context.Uniform(key, FaultKind.FloatNoise) * TwoTo53).Select(value => (ulong)value)];

        // Assert: every value is an integer multiple of 2^-53 below 1, and the lowest of the 53 bits varies.
        Keys(4_096).Select(key => context.Uniform(key, FaultKind.FloatNoise)).ShouldAllBe(u => u >= 0 && u < 1 && u * TwoTo53 == Math.Floor(u * TwoTo53));
        scaled.Count(value => (value & 1) == 1).ShouldBeInRange(1_800, 2_300);
    }

    [Fact]
    public void GivenSameResource_WhenKeyed_ThenEqualAndDistinctFromNeighbours()
    {
        // Act
        ulong key = MessinessContext.ResourceKey(Lab, 7, "0:12");

        // Assert
        MessinessContext.ResourceKey(Lab, 7, "0:12").ShouldBe(key);
        MessinessContext.ResourceKey(Chart, 7, "0:12").ShouldNotBe(key);
        MessinessContext.ResourceKey(Lab, 8, "0:12").ShouldNotBe(key);
        MessinessContext.ResourceKey(Lab, 7, "0:13").ShouldNotBe(key);
    }

    [Fact]
    public void GivenPatientContext_WhenResourceKeyed_ThenEqualsStaticKeyForItsPatient()
    {
        // Arrange
        EffectiveModel model = ModelLoader.LoadDefault();
        PatientSkeleton skeleton = new SkeletonSampler(model).Sample(Seed, 7);
        var patient = new PatientContext(Seed, 7, "patient-7", model, skeleton, new ArrayBufferWriter<byte>());

        // Act / Assert
        patient.ResourceKey(Lab, "0:12").ShouldBe(MessinessContext.ResourceKey(Lab, 7, "0:12"));
    }

    [Fact]
    public void GivenRatedAndUnratedKinds_WhenRatesRead_ThenTrueOnlyForPositiveProbability()
    {
        // Arrange
        MessinessContext context = Context(Seed, """{"faults":{"UnitVariant":{"LabObservation":0.1,"IcuChartObservation":0}}}""");
        MessinessContext off = Context(Seed, """{"scale":0,"faults":{"UnitVariant":{"LabObservation":0.1}}}""");

        // Act / Assert
        context.Rates(Lab).ShouldBeTrue();
        context.Rates(Chart).ShouldBeFalse();
        context.Rates(ResourceKind.Patient).ShouldBeFalse();
        off.Rates(Lab).ShouldBeFalse();
    }

    [Fact]
    public void GivenCount_WhenChosen_ThenInRangeUniformAndIndependentOfRates()
    {
        // Arrange
        MessinessContext low = Context(Seed, """{"faults":{"UnitVariant":{"LabObservation":0.1}}}""");
        MessinessContext high = Context(Seed, """{"faults":{"UnitVariant":{"LabObservation":0.9}}}""");
        ulong[] keys = Keys(30_000);

        // Act
        int[] choices = [.. keys.Select(key => low.Choose(key, FaultKind.UnitVariant, 3))];

        // Assert
        keys.Select(key => high.Choose(key, FaultKind.UnitVariant, 3)).ShouldBe(choices);
        choices.ShouldAllBe(choice => choice >= 0 && choice < 3);
        for (int choice = 0; choice < 3; choice++)
        {
            choices.Count(c => c == choice).ShouldBeInRange(9_500, 10_500);
        }

        Should.Throw<ArgumentOutOfRangeException>(() => low.Choose(keys[0], FaultKind.UnitVariant, 0));
    }

    [Fact]
    public void GivenKeys_WhenDrawn_ThenUniformInUnitIntervalAndIndependentOfRatesAndOfOtherFaults()
    {
        // Arrange
        MessinessContext low = Context(Seed, """{"faults":{"DuplicateIdentifier":{"LabObservation":0.1}}}""");
        MessinessContext high = Context(Seed, """{"faults":{"DuplicateIdentifier":{"LabObservation":0.9}}}""");
        ulong[] keys = Keys(40_000);

        // Act
        double[] draws = [.. keys.Select(key => low.Draw(key, FaultKind.DuplicateIdentifier))];

        // Assert: four equal bins hold 10,000 ± 5 standard deviations each.
        keys.Select(key => high.Draw(key, FaultKind.DuplicateIdentifier)).ShouldBe(draws);
        draws.ShouldAllBe(draw => draw >= 0 && draw < 1);
        for (int bin = 0; bin < 4; bin++)
        {
            draws.Count(draw => (int)(draw * 4) == bin).ShouldBeInRange(9_570, 10_430);
        }

        keys.Count(key => low.Draw(key, FaultKind.ExactDuplicate) == low.Draw(key, FaultKind.DuplicateIdentifier)).ShouldBe(0);
        Context(Seed + 1, """{"faults":{}}""").Draw(keys[0], FaultKind.DuplicateIdentifier).ShouldNotBe(draws[0]);
    }

    private static ulong[] Keys(int count) => [.. Enumerable.Range(0, count).Select(i => MessinessContext.ResourceKey(Lab, i / 100, $"0:{i % 100}"))];

    private static MessinessContext Context(ulong seed, string messiness)
    {
        EffectiveModel model = ModelLoader.Load(
            [DefaultLayer.Value, ModelLoader.ReadLayer("patch", Encoding.UTF8.GetBytes($$"""{"messiness":{{messiness}}}"""))]);
        return new MessinessContext(seed, model);
    }
}
