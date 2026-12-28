// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Cohort.Providers;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Providers;

/// <summary>When ward doses are given (<see cref="DoseSchedule"/>) and how long an ICU infusion runs (<see cref="Infusion"/>).</summary>
public class DoseScheduleTests
{
    private const long Ordered = 1_000_000;
    private const long Day = 86_400;
    private const double LastDraw = 1 - 1e-12;

    [Theory]
    [InlineData(1, 0, 10, 1)]
    [InlineData(1, Day - 1, 10, 1)]
    [InlineData(1, Day, 10, 2)]
    [InlineData(4, Day, 10, 5)]
    [InlineData(4, Day, 3, 3)]
    [InlineData(24, 7_200, 10, 3)]
    public void GivenPlannedDoses_WhenCounted_ThenThoseDueByTheDischargeAreGivenAndAlwaysTheFirst(int perDay, long stay, int planned, int expected) =>
        new DoseSchedule(Ordered, Ordered + stay, perDay).Count(planned).ShouldBe(expected);

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(24)]
    public void GivenAnyDraws_WhenGiven_ThenEachDoseIsAtMostAnHourLateAndNeverPassesTheNext(int perDay)
    {
        // Arrange
        var schedule = new DoseSchedule(Ordered, Ordered + (3 * Day), perDay);
        int doses = schedule.Count(int.MaxValue);

        // Act / Assert
        for (int k = 0; k < doses; k++)
        {
            long due = Ordered + (k * Day / perDay);
            schedule.GivenAt(k, 0).ShouldBe(due);
            schedule.GivenAt(k, LastDraw).ShouldBeInRange(due, Math.Min(due + 3_600, Ordered + (3 * Day)));
            if (k + 1 < doses)
            {
                schedule.GivenAt(k, LastDraw).ShouldBeLessThan(schedule.GivenAt(k + 1, 0));
            }
        }
    }

    [Fact]
    public void GivenAnOrderWithoutAFrequency_WhenScheduled_ThenEveryPlannedDoseIsGivenAnyTimeBeforeTheDischarge()
    {
        // Arrange
        var schedule = new DoseSchedule(Ordered, Ordered + 100, DosesPerDay: null);

        // Act / Assert
        schedule.Count(45).ShouldBe(45);
        schedule.GivenAt(44, 0.5).ShouldBe(Ordered + 50);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.5, 3_600)]
    [InlineData(1, 7_200)]
    public void GivenAnIcuStayLongerThanAnInfusion_WhenPlaced_ThenItRunsItsWholeDurationWithinTheStay(double u, long offset)
    {
        // Arrange: 4 mg at 1000 ug/min runs four minutes.
        Infusion infusion = Infusion.Of(Dosing(4, "mg", 1_000, "ug/min"))!;

        // Act / Assert
        infusion.Within(Ordered, Ordered + 7_440, u).ShouldBe((Ordered + offset, Ordered + offset + 240, null));
    }

    [Fact]
    public void GivenAnIcuStayShorterThanAnInfusion_WhenPlaced_ThenItFillsTheStayAndRecordsWhatItsRateGave() =>
        Infusion.Of(Dosing(1000, "mL", 100, "mL/h"))!.Within(Ordered, Ordered + 9_000, 0.7).ShouldBe((Ordered, Ordered + 9_000, new ScaledDecimal(250, 0)));

    [Fact]
    public void GivenDosingWithoutARate_WhenRead_ThenItIsNoInfusion() =>
        Infusion.Of(Dosing(4, "mg", rate: null, rateUnit: null)).ShouldBeNull();

    private static DosingSpec Dosing(double dose, string unit, double? rate, string? rateUnit) => new() { Dose = dose, Unit = unit, Rate = rate, RateUnit = rateUnit };
}
