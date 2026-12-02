// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Model;

/// <summary>
/// Finite but absurd durations and counts are rejected at their path, so timeline arithmetic can never overflow the
/// epoch-second range and a count can never reach the engine's checked conversions.
/// </summary>
public class ModelBoundsValidationTests
{
    [Theory]
    [InlineData("timeline", "interAdmissionGapDays", 36_501)]
    [InlineData("timeline", "edToAdmissionHours", 876_001)]
    [InlineData("topology", "staysPerPatient", 1_001)]
    [InlineData("topology", "losDays", 36_501)]
    [InlineData("topology", "icuLosDays", 36_501)]
    [InlineData("population", "ageAtFirstAdmission", 151)]
    [InlineData("population", "birthYear", 10_000)]
    public void GivenDistributionAboveItsBound_WhenLoaded_ThenErrorAtItsPath(string section, string field, double value) =>
        Errors(Const(section, field, value)).Select(e => e.JsonPath).ShouldBe([$"$.{section}.{field}"]);

    [Theory]
    [InlineData("timeline", "interAdmissionGapDays", 36_500)]
    [InlineData("timeline", "edToAdmissionHours", 876_000)]
    [InlineData("topology", "staysPerPatient", 1_000)]
    [InlineData("topology", "losDays", 36_500)]
    [InlineData("topology", "icuLosDays", 36_500)]
    [InlineData("population", "ageAtFirstAdmission", 150)]
    public void GivenDistributionAtItsBound_WhenLoaded_ThenValid(string section, string field, double value) =>
        Should.NotThrow(() => EngineRuns.Patched(Const(section, field, value)));

    // A patient's timeline must end before year 9999, leaving that year for what follows a discharge: with one stay of a
    // day an hour after arrival at age 1, a birth year of 9997 ends in 9998 and runs, while 9998 would reach 9999.
    [Fact]
    public void GivenTimelineEndingBeforeYear9999_WhenGenerated_ThenEveryPatientIsWritten() =>
        EngineRuns.Parse(EngineRuns.Generate(EngineRuns.Patched(ShortTimeline(birthYear: 9_997)), seed: 42, 0, 5), ResourceKind.Patient)
            .Count().ShouldBe(5);

    [Fact]
    public void GivenTimelineRunningIntoYear9999_WhenLoaded_ThenErrorAtBirthYearNamesTheSpan() =>
        Errors(ShortTimeline(birthYear: 9_998)).ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            e => e.JsonPath.ShouldBe("$.population.birthYear"),
            e => e.Message.ShouldContain("ageAtFirstAdmission up to 1 years"),
            e => e.Message.ShouldContain("before year 9999"));

    [Fact]
    public void GivenLatestBirthYearWithTheOldestFirstAdmission_WhenLoaded_ThenErrorAtBirthYear() =>
        Errors(Const("population", "birthYear", 9_999)).Select(e => e.JsonPath).ShouldBe(["$.population.birthYear"]);

    [Fact]
    public void GivenBirthYearBeforeYearOne_WhenLoaded_ThenErrorAtItsPath() =>
        Errors(Const("population", "birthYear", 0)).Select(e => e.JsonPath).ShouldBe(["$.population.birthYear"]);

    [Fact]
    public void GivenQuantileKnotAboveBound_WhenLoaded_ThenErrorNamesTheBound() =>
        Errors("""{"topology":{"losDays":{"knots":[1,2,40000]}}}""").ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            e => e.JsonPath.ShouldBe("$.topology.losDays"),
            e => e.Message.ShouldContain("36500"));

    [Theory]
    [InlineData("lab", 1000.5)]
    [InlineData("chart", 1e9)]
    [InlineData("edTriage", -0.5)]
    public void GivenDensityOutsideZeroToThousand_WhenLoaded_ThenErrorAtItsDensity(string group, double density) =>
        Errors("{\"volumes\":{\"" + group + "\":{\"density\":" + density.ToString("R", CultureInfo.InvariantCulture) + "}}}")
            .ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                e => e.JsonPath.ShouldBe($"$.volumes.{group}.density"),
                e => e.Message.ShouldContain("between 0 and 1000"));

    [Fact]
    public void GivenDensityAtThousand_WhenLoaded_ThenValid() =>
        EngineRuns.Patched("""{"volumes":{"lab":{"density":1000}}}""").Model.Volumes.Lab!.Density.ShouldBe(1000);

    [Fact]
    public void GivenVolumeCountAboveMillion_WhenLoaded_ThenErrorAtItsBin() =>
        Errors("""{"volumes":{"chart":{"counts":{"long":{"family":"const","value":1000001,"knots":null}}}}}""")
            .Select(e => e.JsonPath).ShouldBe(["$.volumes.chart.counts.long"]);

    [Fact]
    public void GivenChainChildrenAboveMillion_WhenLoaded_ThenErrorAtItsChildren() =>
        Errors("""{"chains":{"testToOrganism":{"children":{"family":"const","value":1000001,"knots":null}}}}""")
            .Select(e => e.JsonPath).ShouldBe(["$.chains.testToOrganism.children"]);

    [Fact]
    public void GivenMixtureComponentAboveBound_WhenLoaded_ThenError() =>
        Errors("""
            {"topology":{"staysPerPatient":{"family":"mixture","knots":null,"components":[
              {"weight":0.5,"distribution":{"family":"const","value":1}},
              {"weight":0.5,"distribution":{"family":"const","value":5000}}]}}}
            """).Select(e => e.JsonPath).ShouldBe(["$.topology.staysPerPatient"]);

    [Fact]
    public void GivenMixtureComponentWithoutWeight_WhenLoaded_ThenErrorNamesTheWeight() =>
        Errors("""
            {"topology":{"staysPerPatient":{"family":"mixture","knots":null,"components":[
              {"weight":1,"distribution":{"family":"const","value":1}},
              {"distribution":{"family":"const","value":2}}]}}}
            """).ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                e => e.JsonPath.ShouldStartWith("$.topology.staysPerPatient.components"),
                e => e.Message.ShouldContain("weight"));

    [Fact]
    public void GivenMixtureComponentWithExplicitZeroWeight_WhenLoaded_ThenValid() =>
        EngineRuns.Patched("""
            {"topology":{"staysPerPatient":{"family":"mixture","knots":null,"components":[
              {"weight":1,"distribution":{"family":"const","value":1}},
              {"weight":0,"distribution":{"family":"const","value":2}}]}}}
            """).Model.Topology.StaysPerPatient.Components!.Select(c => c.Weight).ShouldBe([1.0, 0.0]);

    [Fact]
    public void GivenItemValueBeyondItsDecimals_WhenLoaded_ThenErrorAtItsValues() =>
        Errors("""{"items":{"lab":{"2823-3":{"decimals":18,"values":{"family":"const","value":10,"knots":null}}}}}""")
            .ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                e => e.JsonPath.ShouldBe("$.items.lab.2823-3.values"),
                e => e.Message.ShouldContain("18 decimals"));

    [Fact]
    public void GivenItemValueWithinItsDecimals_WhenLoaded_ThenValid() =>
        EngineRuns.Patched("""{"items":{"lab":{"2823-3":{"decimals":17,"values":{"family":"const","value":10,"knots":null}}}}}""")
            .Model.Items.Lab["2823-3"].Decimals.ShouldBe(17);

    // ImplausibleValue writes ten times an item's reach (at least 1), so an item can fit its decimals while its implausible
    // reading does not; the golden model rates no fault, so each case rates the one it needs.
    [Theory]
    [InlineData("lab", "2823-3", 17, 10, "LabObservation", "100")]
    [InlineData("chart", "8867-4", 16, 100, "IcuChartObservation", "1000")]
    public void GivenItemWhoseImplausibleReadingExceedsItsDecimals_WhenTheFaultIsRatedOnItsKind_ThenErrorAtItsValues(
        string catalog, string code, int decimals, int value, string kind, string reading) =>
        Errors(ImplausibleItem(catalog, code, decimals, value, """{"scale":1,"faults":{"ImplausibleValue":{"KIND":0.001}}}""".Replace("KIND", kind, StringComparison.Ordinal)))
            .ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                e => e.JsonPath.ShouldBe($"$.items.{catalog}.{code}.values"),
                e => e.Message.ShouldContain("ImplausibleValue"),
                e => e.Message.ShouldContain($"writes {reading},"),
                e => e.Message.ShouldContain($"{decimals} decimals"));

    [Theory]
    [InlineData("""{"scale":1,"faults":{"ImplausibleValue":{"IcuChartObservation":0.001}}}""")]
    [InlineData("""{"scale":1,"faults":{"ImplausibleValue":{"LabObservation":0}}}""")]
    [InlineData("""{"scale":0,"faults":{"ImplausibleValue":{"LabObservation":0.001}}}""")]
    public void GivenItemWhoseImplausibleReadingExceedsItsDecimals_WhenTheFaultCannotReachItsKind_ThenValid(string messiness) =>
        EngineRuns.Patched(ImplausibleItem("lab", "2823-3", 17, 10, messiness)).Model.Items.Lab["2823-3"].Decimals.ShouldBe(17);

    [Fact]
    public void GivenItemBelowOneWhoseImplausibleReadingIsTen_WhenTheFaultIsRated_ThenValid() =>
        EngineRuns.Patched(
                """{"items":{"lab":{"2823-3":{"decimals":17,"values":{"family":"const","value":0.5,"knots":null}}}},"messiness":{"faults":{"ImplausibleValue":{"LabObservation":0.001}}}}""")
            .Model.Items.Lab["2823-3"].Decimals.ShouldBe(17);

    // Only the at-least-1 reach floor makes this fail: 10 times 0.5 is 5, which 18 decimals can write, but the fault writes
    // 10 times a reach of 1, which they cannot.
    [Fact]
    public void GivenItemBelowOneAtEighteenDecimals_WhenTheFaultIsRated_ThenErrorNamesTheReadingOfReachOne() =>
        Errors(
                """{"items":{"lab":{"2823-3":{"decimals":18,"values":{"family":"const","value":0.5,"knots":null}}}},"messiness":{"scale":1,"faults":{"ImplausibleValue":{"LabObservation":0.001}}}}""")
            .ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                e => e.JsonPath.ShouldBe("$.items.lab.2823-3.values"),
                e => e.Message.ShouldContain("writes 10,"),
                e => e.Message.ShouldContain("18 decimals"));

    [Theory]
    [InlineData("referenceLow", -10)]
    [InlineData("referenceHigh", 10)]
    public void GivenReferenceBoundBeyondItsDecimals_WhenLoaded_ThenErrorAtTheBound(string bound, double value) =>
        Errors("{\"items\":{\"lab\":{\"2823-3\":{\"decimals\":18,\"" + bound + "\":" + value.ToString(CultureInfo.InvariantCulture) + "}}}}")
            .Select(e => e.JsonPath).ShouldBe([$"$.items.lab.2823-3.{bound}"]);

    [Fact]
    public void GivenPositiveWeightMixtureComponentBeyondItsDecimals_WhenLoaded_ThenErrorAtItsValues() =>
        Errors(MixtureAtEighteenDecimals(lastWeight: 0.1)).Select(e => e.JsonPath).ShouldBe(["$.items.lab.2823-3.values"]);

    [Fact]
    public void GivenZeroWeightMixtureComponentBeyondItsDecimals_WhenLoaded_ThenValid() =>
        Should.NotThrow(() => EngineRuns.Patched(MixtureAtEighteenDecimals(lastWeight: 0)));

    private static string MixtureAtEighteenDecimals(double lastWeight) =>
        """{"items":{"lab":{"2823-3":{"decimals":18,"values":{"family":"mixture","knots":null,"components":["""
        + """{"weight":1,"distribution":{"family":"const","value":4}},"""
        + """{"weight":""" + lastWeight.ToString(CultureInfo.InvariantCulture) + ""","distribution":{"family":"const","value":10}}]}}}}}""";

    private static string ImplausibleItem(string catalog, string code, int decimals, int value, string messiness) =>
        "{\"items\":{\"" + catalog + "\":{\"" + code + "\":{\"decimals\":" + decimals.ToString(CultureInfo.InvariantCulture)
        + ",\"values\":{\"family\":\"const\",\"value\":" + value.ToString(CultureInfo.InvariantCulture) + ",\"knots\":null}}}},\"messiness\":" + messiness + "}";

    private static string Const(string section, string field, double value) =>
        "{\"" + section + "\":{\"" + field + "\":{\"family\":\"const\",\"value\":" + value.ToString(CultureInfo.InvariantCulture) + ",\"knots\":null}}}";

    private static string ShortTimeline(int birthYear) =>
        """{"population":{"birthYear":""" + ConstSpec(birthYear) + ""","ageAtFirstAdmission":""" + ConstSpec(1)
        + """},"timeline":{"edToAdmissionHours":""" + ConstSpec(1) + """},"topology":{"staysPerPatient":""" + ConstSpec(1)
        + ""","losDays":""" + ConstSpec(1) + "}}";

    private static string ConstSpec(double value) =>
        "{\"family\":\"const\",\"value\":" + value.ToString(CultureInfo.InvariantCulture) + ",\"knots\":null}";

    private static IReadOnlyList<ModelError> Errors(string patch) =>
        Should.Throw<ModelValidationException>(() => EngineRuns.Patched(patch)).Errors;
}
