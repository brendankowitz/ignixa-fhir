// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

/// <summary>
/// What-if runs: a CLI layer that touches one provider's model section changes only that provider's kinds
/// (guarantee 5), compared byte for byte per kind across two whole runs.
/// </summary>
public sealed class WhatIfDiffTests : IDisposable
{
    private const string Patients = "50";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task GivenSetOnLabSection_WhenDiffed_ThenOnlyLabKindsChange()
    {
        // Arrange
        string baseline = _temp.Sub("baseline");
        string whatIf = _temp.Sub("what-if");
        (await Run(baseline)).ShouldBe(ExitCodes.Ok);

        // Act: lactate pinned to one value changes every lactate result and nothing else.
        (await Run(whatIf, "--set", "items.lab['2524-7'].values={\"family\":\"const\",\"value\":2.5,\"knots\":null}")).ShouldBe(ExitCodes.Ok);

        // Assert
        ChangedKinds(baseline, whatIf).ShouldBe(["Observation/lab-observation"]);
    }

    [Fact]
    public async Task GivenDensityOnLabGroup_WhenDiffed_ThenOnlyLabKindsChange()
    {
        // Arrange
        string baseline = _temp.Sub("baseline");
        string whatIf = _temp.Sub("what-if");
        (await Run(baseline)).ShouldBe(ExitCodes.Ok);

        // Act
        (await Run(whatIf, "--density", "lab=0.5")).ShouldBe(ExitCodes.Ok);

        // Assert
        ChangedKinds(baseline, whatIf).ShouldBe(["Observation/lab-observation", "Specimen/lab-specimen"], ignoreOrder: true);
    }

    private static List<string> ChangedKinds(string baseline, string whatIf)
    {
        SortedDictionary<string, string> before = ConcatenatedByKind(baseline);
        SortedDictionary<string, string> after = ConcatenatedByKind(whatIf);
        after.Keys.ShouldBe(before.Keys);
        return [.. before.Keys.Where(kind => before[kind] != after[kind])];
    }

    private static Task<int> Run(string root, params string[] args) =>
        RunCommand.Create(_ => null)
            .Parse(["--patients", Patients, "--out", root, .. args])
            .InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = TextWriter.Null });
}
