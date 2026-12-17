// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Cli.Verification;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Verification;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Cli.Tests.Verification;

public class SampledR4ValidatorTests
{
    [Fact]
    public void GivenARecordTheParserCannotRead_WhenValidated_ThenItIsOneQuotedErrorNamingTheParsersException()
    {
        // Arrange
        var validator = new SampledR4Validator();

        // Act
        validator.Observe(new CorpusRecord("Patient/patient/a.ndjson", 1, "{\"resourceType\":\"Patient\",\"id\":"u8.ToArray()));

        // Assert
        VerificationCheck check = validator.Checks(0).Single();
        check.Status.ShouldBe(CheckStatus.Fail);
        check.Measured.ShouldBe(1);
        check.Note.ShouldNotBeNull().ShouldContain("Patient/patient/a.ndjson:1: not parsable as an R4 resource (JsonException)");
    }
}
