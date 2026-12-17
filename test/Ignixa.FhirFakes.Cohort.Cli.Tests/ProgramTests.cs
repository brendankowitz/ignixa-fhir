// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests;

public class ProgramTests
{
    [Fact]
    public async Task GivenHelpFlag_WhenMain_ThenExitsZero() => (await Program.Main(["--help"])).ShouldBe(0);

    [Fact]
    public void GivenTheProgramsInvocation_WhenConfigured_ThenTerminationWaitsForTheCommandsOwnCancellationPathBeyondTheLibraryDefault()
    {
        // Act
        TimeSpan? timeout = Program.Configuration().ProcessTerminationTimeout;

        // Assert: System.CommandLine's default is 2 seconds, after which it exits 130 without the command's own outcome.
        timeout.ShouldBe(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void GivenTheTestHostsConsole_WhenUtf8OutputIsEnabled_ThenStandardOutputIsUtf8WithoutAPreambleAndNothingIsNoted()
    {
        // Arrange
        using var error = new StringWriter();

        // Act
        Program.EnableUtf8Output(error);

        // Assert
        Console.Out.Encoding.WebName.ShouldBe("utf-8");
        Console.Out.Encoding.GetPreamble().ShouldBeEmpty();
        error.ToString().ShouldBeEmpty();
    }
}
