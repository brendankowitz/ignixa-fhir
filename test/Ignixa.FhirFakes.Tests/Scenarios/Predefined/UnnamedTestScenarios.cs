// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using Ignixa.FhirFakes.Scenarios;

namespace Ignixa.FhirFakes.Tests.Scenarios.Predefined;

/// <summary>
/// Test-only scenarios whose builders are left unnamed, so they differ only in their catalog id.
/// </summary>
public static class UnnamedTestScenarios
{
    public static ScenarioContext GetUnnamedTestScenarioA(IFhirSchemaProvider schemaProvider) =>
        new ScenarioBuilder(schemaProvider).WithPatient(age: 40).AddWellnessVisit().Build();

    public static ScenarioContext GetUnnamedTestScenarioB(IFhirSchemaProvider schemaProvider) =>
        new ScenarioBuilder(schemaProvider).WithPatient(age: 40).AddWellnessVisit().Build();
}
