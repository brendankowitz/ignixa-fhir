// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Cli.Verification;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Verification;
using Shouldly;
using System.Text;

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

    [Fact]
    public void GivenARecordBreakingAnR4Invariant_WhenValidated_ThenItIsAnErrorNamingTheInvariant()
    {
        // Arrange: a value beside the reason it is absent (obs-6), which every element's own definition allows.
        var validator = new SampledR4Validator();

        // Act
        validator.Observe(new CorpusRecord(
            "Observation/lab/a.ndjson",
            1,
            """{"resourceType":"Observation","id":"x","status":"final","code":{"text":"x"},"valueString":"x","dataAbsentReason":{"text":"not performed"}}"""u8.ToArray()));

        // Assert
        VerificationCheck check = validator.Checks(0).Single();
        check.Status.ShouldBe(CheckStatus.Fail);
        check.Note.ShouldNotBeNull().ShouldContain("obs-6");
    }

    [Theory]
    [InlineData("male", 0)]
    [InlineData("masculine", 1)]
    public void GivenALanguageOutsideItsPreferredValueSet_WhenValidated_ThenOnlyARequiredBindingsMissIsAnError(string gender, int errors)
    {
        // Arrange: Patient.communication.language prefers a list of common languages without Vietnamese; Patient.gender requires its codes.
        var validator = new SampledR4Validator();
        string patient = """{"resourceType":"Patient","id":"x","gender":"GENDER","communication":[{"language":{"coding":[{"system":"urn:ietf:bcp:47","code":"vi"}]}}]}"""
            .Replace("GENDER", gender, StringComparison.Ordinal);

        // Act
        validator.Observe(new CorpusRecord("Patient/patient/a.ndjson", 1, Encoding.UTF8.GetBytes(patient)));

        // Assert
        VerificationCheck check = validator.Checks(0).Single();
        check.Measured.ShouldBe(errors, check.ToString());
    }
}
