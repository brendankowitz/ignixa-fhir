// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Cli.Commands;
using Ignixa.FhirFakes.Cohort.Learning;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Commands;

public class InternalErrorReportTests
{
    [Fact]
    public async Task GivenALearnerDefect_WhenReported_ThenInternalErrorWithItsTypeAndStackButNotItsMessageAndExitOne()
    {
        // Arrange: a real stack trace, and a message quoting a corpus value.
        LearnerInternalException defect;
        try
        {
            throw new NullReferenceException("value 'patient-secret' was null");
        }
        catch (NullReferenceException exception)
        {
            defect = new LearnerInternalException("analyzer 'items' observing a.ndjson:3", exception);
        }

        using var error = new StringWriter();

        // Act
        int exit = await InternalErrorReport.WriteAsync(error, defect);

        // Assert
        exit.ShouldBe(ExitCodes.Error);
        string text = error.ToString();
        text.ShouldStartWith("internal error: NullReferenceException.");
        text.ShouldContain("analyzer 'items' observing a.ndjson:3");
        text.ShouldContain(nameof(GivenALearnerDefect_WhenReported_ThenInternalErrorWithItsTypeAndStackButNotItsMessageAndExitOne));
        text.ShouldNotContain("patient-secret");
    }
}
