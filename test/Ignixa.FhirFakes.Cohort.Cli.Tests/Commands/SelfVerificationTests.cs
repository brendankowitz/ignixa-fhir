// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Diagnostics;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Ignixa.FhirFakes.Cohort.Model;
using Shouldly;
using Xunit.Abstractions;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

/// <summary>
/// The contract of <c>verify</c> on its own engine: a run of any model, written by <c>run</c> with some flags, passes
/// <c>verify</c> under the same flags. Each configuration takes something away or to an extreme, where a verifier that
/// assumes the default model's shape fails a correct run.
/// </summary>
public sealed class SelfVerificationTests(ITestOutputHelper output) : IDisposable
{
    // Charting is most of a run; configurations that say nothing about it chart little.
    private const string Light = "--density chart=0.05 ";

    private const string NarrowPressures =
        "--set items.chart.8462-4.values.knots=[20,26,29,32,34,36,39,43,55] "
        + "--set items.chart.8478-0.values.knots=[27,33,36,39,41,43,46,50,64] "
        + "--set items.chart.8480-6.values.knots=[35,44,47,50,53,56,59,64,82]";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("default", "42", "", "20")]
    [InlineData("a language outside its preferred value set", "15", Light)]
    [InlineData("no ward orders", "42", Light + "--density medication=0")]
    [InlineData("emergency dispenses alone", "42", Light + "--density medication=0 --density icuMedication=0")]
    [InlineData("emergency dispenses of drugs alone", "42", Light + "--density medication=0 --density icuMedication=0 --set items.compound=null")]
    [InlineData("no compounds", "42", Light + "--set items.compound=null")]
    [InlineData("clean", "42", Light + "--messiness 0")]
    [InlineData("stated messiness", "42", Light + "--messiness 1")]
    [InlineData("every chart unit missing", "42", Light + "--messiness 8")]
    [InlineData("many re-drawn copies", "7919", Light + "--messiness 20", "120")]
    [InlineData("capped", "42", Light + "--set volumes.maxResourcesPerPatient=500")]
    [InlineData("no ICU", "42", "--set topology.icuShare=0")]
    [InlineData("a rare ICU", "42", Light + "--set topology.icuShare=0.02")]
    [InlineData("no ED", "42", Light + "--set topology.edShare=0")]
    [InlineData("no dispositions", "42", Light + "--set topology.dischargeDisposition=null --set topology.admitSource=null")]
    [InlineData("narrow blood pressures", "42", Light + NarrowPressures)]
    [InlineData("every patient under an overlay", "42", Light + "--model older-adult-renal")]
    public async Task GivenARunOfAModel_WhenVerifiedAgainstThatModel_ThenItPasses(string configuration, string seed, string flags, string patients = "60")
    {
        // Arrange
        string[] model = flags.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (Array.IndexOf(model, "--model") is var layer and >= 0)
        {
            // verify takes no overlay, which changes only the patients it selects; as a layer its patch changes them all.
            string patch = _temp.Sub("layer.json");
            Directory.CreateDirectory(Path.GetDirectoryName(patch)!);
            await File.WriteAllTextAsync(patch, Overlay.LoadEmbedded(model[layer + 1]).Patch.ToJsonString());
            model[layer + 1] = patch;
        }

        string run = _temp.Sub("run");
        var elapsed = Stopwatch.StartNew();
        (int generated, string problem) = await InvokeAsync(RunCommand.Create(_ => null), ["--patients", patients, "--seed", seed, "--out", run, .. model]);
        generated.ShouldBe(ExitCodes.Ok, problem);

        // Act
        (int verified, string failures) = await InvokeAsync(VerifyCommand.Create(), ["--sample", run, .. model]);

        // Assert
        output.WriteLine($"{configuration}: {elapsed.Elapsed.TotalSeconds:0.0} s");
        verified.ShouldBe(ExitCodes.Ok, $"{configuration}: {failures}");
    }

    private static async Task<(int Exit, string Error)> InvokeAsync(Command command, string[] args)
    {
        using var stderr = new StringWriter();
        int exit = await command.Parse(args).InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = stderr });
        return (exit, stderr.ToString());
    }
}
