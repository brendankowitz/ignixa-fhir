// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Globalization;
using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Cli.Tests.Running;
using Shouldly;
using static Ignixa.FhirFakes.Cohort.Cli.Tests.Running.RunHarness;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

/// <summary>
/// The first determinism guarantee holds across cultures: a run under a culture with other decimal separators, digit
/// grouping, calendar and date conventions writes exactly the bytes, checksums and fault ledger of a run under the
/// invariant culture. The culture flows to every worker of the run, as it would from a user's process.
/// </summary>
public sealed class CultureDeterminismTests : IDisposable
{
    private const string Patients = "12";

    // Fixed, so the import manifest names the same URLs whichever directory a run is written to.
    private const string UrlPrefix = "https://example.org/runs/culture";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("de-DE")]
    [InlineData("ar-SA")]
    public async Task GivenCultureWithOtherNumberAndDateConventions_WhenRun_ThenBytesChecksumsAndLedgerEqualTheInvariantRun(string cultureName)
    {
        // Arrange
        string invariant = _temp.Sub("invariant");
        string local = _temp.Sub(cultureName);
        (await RunUnderAsync(CultureInfo.InvariantCulture, invariant)).ShouldBe(ExitCodes.Ok);

        // Act
        int exit = await RunUnderAsync(CultureInfo.GetCultureInfo(cultureName), local);

        // Assert
        exit.ShouldBe(ExitCodes.Ok);
        Files(local).ShouldBe(Files(invariant));
        foreach (string path in Files(invariant))
        {
            (await File.ReadAllBytesAsync(FullPath(local, path))).ShouldBe(await File.ReadAllBytesAsync(FullPath(invariant, path)), path);
        }

        Checksums(local).ShouldBe(Checksums(invariant));
        ReadManifest(local, 0).Parts.Select(part => part.Sha256).ShouldBe(ReadManifest(invariant, 0).Parts.Select(part => part.Sha256));
        (string Kind, string Id, string Fault)[] ledger = ReadLedger(invariant, 0);
        ledger.ShouldNotBeEmpty("the default model is messy, so the ledger is worth comparing");
        ReadLedger(local, 0).ShouldBe(ledger);
    }

    // The whole run command, so run-root files such as the import manifest are compared too.
    private static async Task<int> RunUnderAsync(CultureInfo culture, string root)
    {
        CultureInfo cultureBefore = CultureInfo.CurrentCulture;
        CultureInfo uiCultureBefore = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        try
        {
            string[] args = ["--patients", Patients, "--seed", "42", "--density", "chart=0.1", "--parallelism", "3", "--ledger", "--url-prefix", UrlPrefix, "--out", root];
            return await RunCommand.Create(_ => null).Parse(args).InvokeAsync(new InvocationConfiguration { Output = TextWriter.Null, Error = TextWriter.Null });
        }
        finally
        {
            CultureInfo.CurrentCulture = cultureBefore;
            CultureInfo.CurrentUICulture = uiCultureBefore;
        }
    }
}
