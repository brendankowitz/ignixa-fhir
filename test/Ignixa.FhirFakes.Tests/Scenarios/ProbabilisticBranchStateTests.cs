// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.States;
using Ignixa.Specification.Generated;
using Shouldly;
using FhirCode = Ignixa.FhirFakes.Scenarios.Codes.FhirCode;

namespace Ignixa.FhirFakes.Tests.Scenarios;

public class ProbabilisticBranchStateTests
{
    [Fact]
    public void GivenNaNProbability_WhenCreatingBinaryBranch_ThenThrows() =>
        Should.Throw<ArgumentException>(() => ProbabilisticBranchState.Binary(double.NaN, Asthma(), Hypertension()));

    [Fact]
    public void GivenNaNProbability_WhenCreatingBranch_ThenThrows() =>
        Should.Throw<ArgumentException>(() => ProbabilisticBranchState.Create((double.NaN, Asthma()), (1.0, Hypertension())));

    [Fact]
    public void GivenDirectlyInitializedNaNBranch_WhenBuilt_ThenThrows()
    {
        // Arrange
        var branch = new ProbabilisticBranchState { Branches = [(double.NaN, Asthma()), (1.0, Hypertension())] };
        var builder = new ScenarioBuilder(new R4CoreSchemaProvider(), 3).WithPatient(age: 40).AddState(branch);

        // Act and Assert
        Should.Throw<InvalidOperationException>(() => builder.Build()).Message.ShouldContain("NaN");
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-0.1)]
    [InlineData(1.0)]
    public void GivenInvalidTolerance_WhenBuilt_ThenThrows(double tolerance)
    {
        // Arrange
        var branch = new ProbabilisticBranchState { Branches = [(0.0, Asthma()), (0.0, Hypertension())], ProbabilityTolerance = tolerance };
        var builder = new ScenarioBuilder(new R4CoreSchemaProvider(), 3).WithPatient(age: 40).AddState(branch);

        // Act and Assert
        Should.Throw<InvalidOperationException>(() => builder.Build()).Message.ShouldContain("ProbabilityTolerance");
    }

    private static ConditionOnsetState Asthma() => new() { Code = FhirCode.Conditions.Asthma };

    private static ConditionOnsetState Hypertension() => new() { Code = FhirCode.Conditions.HypertensionEssential };
}
