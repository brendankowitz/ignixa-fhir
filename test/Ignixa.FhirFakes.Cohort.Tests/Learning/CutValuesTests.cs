// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Determinism;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

public class CutValuesTests
{
    private const int MinPatients = 10;

    [Fact]
    public void GivenValuesCutAtRandom_WhenUncut_ThenTheirQuantilesAreThoseBeforeTheCut()
    {
        // Arrange: uniform on [0, 100], cut at an independent uniform on [0, 160], which lowers the observed median to 38.
        var values = new CutValues();
        var observed = new QuantileSketch(QuantileSketch.DefaultCapacity);
        for (int i = 0; i < 20_000; i++)
        {
            double value = 100 * KeyedRandom.Uniform(new DrawKey(7, i, 0, 0, 0));
            double limit = 160 * KeyedRandom.Uniform(new DrawKey(7, i, 0, 1, 0));
            values.Add(Math.Min(value, limit), isCut: limit < value, (ulong)i);
            observed.Add(Math.Min(value, limit));
        }

        // Act
        (QuantileSketch uncut, int patients) = values.Uncut(new SectionCells(new LearnOptions(MinPatients)));

        // Assert
        observed.Quantile(0.5).ShouldBeLessThan(40);
        foreach (double p in (double[])[0.1, 0.25, 0.5, 0.75, 0.9])
        {
            uncut.Quantile(p).ShouldBe(100 * p, 2, $"p = {p}");
        }

        patients.ShouldBeGreaterThan(MinPatients);
    }

    [Fact]
    public void GivenNoCutValue_WhenUncut_ThenTheValuesAreAsAdded()
    {
        // Arrange
        var values = new CutValues();
        for (int i = 0; i < 20; i++)
        {
            values.Add(i, isCut: false, (ulong)i);
        }

        // Act
        (QuantileSketch uncut, int patients) = values.Uncut(new SectionCells(new LearnOptions(MinPatients)));

        // Assert
        uncut.Count.ShouldBe(20);
        patients.ShouldBe(20);
        uncut.Knots(3).ShouldBe([0, 9.5, 19]);
    }

    [Fact]
    public void GivenOnePatientsValueBeyondEveryCut_WhenUncut_ThenNoKnotTakesItsWeightFromThatPatientAlone()
    {
        // Arrange: 200 patients cut at 1 to 5 and one patient's 1000, onto which the estimator would move every cut weight.
        var values = new CutValues();
        for (int i = 0; i < 200; i++)
        {
            values.Add(1 + (i % 5), isCut: true, (ulong)i + 1);
        }

        values.Add(1000, isCut: false, 1000);

        // Act
        (QuantileSketch uncut, _) = values.Uncut(new SectionCells(new LearnOptions(MinPatients)));

        // Assert: the ten patients of the largest values share the weight, so the top knot is their mean, not the one value.
        uncut.WindowedKnots(5)[^1].ShouldBeLessThan(110);
    }
}
