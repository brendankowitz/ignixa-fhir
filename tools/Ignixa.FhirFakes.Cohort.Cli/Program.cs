// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.CommandLine;
using System.Text;
using Ignixa.FhirFakes.Cohort.Cli.Commands;

namespace Ignixa.FhirFakes.Cohort.Cli;

/// <summary>
/// Entry point for the <c>ignixa-cohort</c> CLI tool.
/// </summary>
internal static class Program
{
    /// <summary>
    /// How long Ctrl+C (SIGINT) or SIGTERM waits for the command to finish its own cancellation path (discarding unfinished
    /// parts, reporting what is incomplete, exiting with <see cref="ExitCodes.Error"/>) before System.CommandLine gives up and
    /// exits with 130 or 143. Its default of 2 seconds would cut a run short while its workers finish the patient in hand, and
    /// leave temp files and no message behind.
    /// </summary>
    internal static readonly TimeSpan ProcessTerminationTimeout = TimeSpan.FromSeconds(30);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    internal static async Task<int> Main(string[] args)
    {
        EnableUtf8Output(Console.Error);

        var rootCommand = new RootCommand(
            $"Ignixa Cohort (alpha) - Generate deterministic synthetic FHIR R4 {CohortInfo.FlavorName} cohorts as NDJSON");
        rootCommand.Subcommands.Add(PlanCommand.Create());
        rootCommand.Subcommands.Add(RunCommand.Create(Environment.GetEnvironmentVariable));
        rootCommand.Subcommands.Add(ModelCommand.Create());
        rootCommand.Subcommands.Add(LearnCommand.Create());
        rootCommand.Subcommands.Add(VerifyCommand.Create());
        rootCommand.Subcommands.Add(ExplainCommand.Create());
        rootCommand.Subcommands.Add(ManifestCommand.Create());

        return await rootCommand.Parse(args).InvokeAsync(Configuration());
    }

    /// <summary>The invocation settings of <see cref="Main"/>: the console, and <see cref="ProcessTerminationTimeout"/>.</summary>
    internal static InvocationConfiguration Configuration() => new() { ProcessTerminationTimeout = ProcessTerminationTimeout };

    /// <summary>
    /// Makes standard output UTF-8, so non-ASCII text renders correctly in terminals and redirected output. Redirected
    /// output gets a UTF-8 writer of its own: setting the console's code page there is pointless (and changes the code page
    /// of a console shared with the parent shell). A console whose encoding cannot be set is noted on
    /// <paramref name="error"/>, and output goes on in its encoding.
    /// </summary>
    internal static void EnableUtf8Output(TextWriter error)
    {
        if (Console.IsOutputRedirected)
        {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true });
            return;
        }

        try
        {
            Console.OutputEncoding = Utf8;
        }
        catch (Exception exception) when (exception is IOException or PlatformNotSupportedException)
        {
            error.WriteLine(
                $"Note: could not switch the console to UTF-8 ({exception.GetType().Name}: {exception.Message}); non-ASCII text may display incorrectly.");
        }
    }
}
