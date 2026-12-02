// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Globalization;
using System.Text.RegularExpressions;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Gates;

/// <summary>
/// The slice-2 merge gate: <c>plan</c>'s estimate of a CI-scale run (chart density 0.1) against the shard manifest of
/// the same run actually generated.
/// </summary>
/// <remarks>
/// The estimate scales the mean of the run's first <c>--calibration-patients</c> patients, so its only error is that
/// sample's: at chart density 0.1 a patient's bytes vary with a coefficient of variation of about 1.07, so calibrating
/// <c>n</c> of a 1,000-patient run has a standard error of <c>1.07 × sqrt(1/n − 1/1000)</c>, 6.8% at 200 patients. The
/// gate calibrates 700, a 2.2% standard error, so ±5% holds at more than two standard errors and later model changes
/// do not trip it by chance; the exact test pins the arithmetic itself.
/// </remarks>
public sealed class PlanAccuracyTests : IDisposable
{
    private const string Density = "chart=0.1";
    private const decimal Tolerance = 0.05m;

    private static readonly Regex ResourcesLine = new(@"^Resources:\s+([\d,]+)\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex BytesLine = new(@"^Bytes:\s+([\d,]+) raw", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex KindLine = new(@"^  (\w+)\s+([\d,]+)\s+([\d,]+)\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task GivenCiScaleRun_WhenComparedToPlan_ThenWithinFivePercent()
    {
        // Arrange
        string plan = await PlanAsync(patients: 1_000, calibrationPatients: 700);
        long plannedResources = Count(ResourcesLine.Match(plan).Groups[1], plan);
        long plannedBytes = Count(BytesLine.Match(plan).Groups[1], plan);

        // Act
        ShardManifest manifest = await RunAsync(patients: 1_000);

        // Assert
        long actualResources = manifest.Kinds.Values.Sum(totals => totals.Resources);
        long actualBytes = manifest.Kinds.Values.Sum(totals => totals.Bytes);
        string report = string.Create(
            CultureInfo.InvariantCulture,
            $"planned {plannedResources:N0} resources, {plannedBytes:N0} bytes; actual {actualResources:N0} resources, {actualBytes:N0} bytes");
        manifest.ShouldSatisfyAllConditions(
            m => (m.FirstPatient, m.EndPatient).ShouldBe((0L, 1_000L)),
            _ => RelativeError(plannedResources, actualResources).ShouldBeLessThanOrEqualTo(Tolerance, report),
            _ => RelativeError(plannedBytes, actualBytes).ShouldBeLessThanOrEqualTo(Tolerance, report));
    }

    [Fact]
    public async Task GivenCalibrationOfEveryRunPatient_WhenComparedToPlan_ThenEveryKindExact()
    {
        // Arrange
        string plan = await PlanAsync(patients: 200, calibrationPatients: 200);
        Dictionary<string, KindTotals> planned = KindLine.Matches(plan).ToDictionary(
            match => match.Groups[1].Value,
            match => new KindTotals(Count(match.Groups[2], plan), Count(match.Groups[3], plan)),
            StringComparer.Ordinal);

        // Act
        ShardManifest manifest = await RunAsync(patients: 200);

        // Assert
        Dictionary<string, KindTotals> actual = manifest.Kinds
            .Where(kind => kind.Value.Resources > 0)
            .ToDictionary(kind => kind.Key, kind => kind.Value, StringComparer.Ordinal);
        actual.Count.ShouldBe(30);
        planned.ShouldBe(actual, ignoreOrder: true);
    }

    private static decimal RelativeError(long planned, long actual) => Math.Abs(planned - actual) / (decimal)actual;

    private static long Count(Group group, string output)
    {
        group.Success.ShouldBeTrue(output);
        return long.Parse(group.Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture);
    }

    private static async Task<string> PlanAsync(long patients, int calibrationPatients)
    {
        (int exit, string output) = await InvokeAsync(
            PlanCommand.Create(),
            "--patients",
            patients.ToString(CultureInfo.InvariantCulture),
            "--density",
            Density,
            "--calibration-patients",
            calibrationPatients.ToString(CultureInfo.InvariantCulture));
        exit.ShouldBe(ExitCodes.Ok, output);
        return output;
    }

    private async Task<ShardManifest> RunAsync(long patients)
    {
        string root = _temp.Sub("run");
        (int exit, string output) = await InvokeAsync(
            RunCommand.Create(_ => null), "--patients", patients.ToString(CultureInfo.InvariantCulture), "--density", Density, "--out", root);
        exit.ShouldBe(ExitCodes.Ok, output);
        return ReadManifest(root, 0);
    }

    private static async Task<(int Exit, string Output)> InvokeAsync(Command command, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = await command.Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = error });
        return (exit, $"{output}{error}");
    }
}
