// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests;

public class CohortInfoTests
{
    [Fact]
    public void GivenCohortInfo_WhenRead_ThenFlavorIsAcuteCare() => CohortInfo.FlavorName.ShouldBe("acute-care");

    [Fact]
    public void GivenEngineVersionsFile_WhenRead_ThenCurrentVersionHasRow() =>
        File.ReadAllText(Path.Combine(RepoRoot.Find(), "src", "Core", "Ignixa.FhirFakes.Cohort", "ENGINE-VERSIONS.md"))
            .ShouldContain($"| {CohortInfo.EngineVersion} |");
}
