// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cli.Commands;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Generated;
using Shouldly;

namespace Ignixa.FhirFakes.Cli.Tests;

/// <summary>
/// Covers how <c>resource --validate</c> sets the exit code: <c>--include-invalid</c> accepts an invalid resource, but
/// never a validator that could not run.
/// </summary>
[Collection(CliExitCodeGroup.Name)]
public class ResourceValidationExitCodeTests
{
    [Fact]
    public void GivenResourceTypeWithoutASchema_WhenValidatingWithIncludeInvalid_ThenExitCodeIsOne()
    {
        // Arrange
        Environment.ExitCode = 0;
        var resource = new ResourceJsonNode(new JsonObject { ["resourceType"] = "NotAType", ["id"] = "x" });
        using var console = new ConsoleCapture();

        // Act
        ResourceCommand.RunValidation(resource, new R4CoreSchemaProvider(), "NotAType", "r4", includeInvalid: true);

        // Assert
        Environment.ExitCode.ShouldBe(1);
        console.Out.ShouldContain("not found");
    }

    [Fact]
    public void GivenInvalidResource_WhenValidatingWithIncludeInvalid_ThenExitCodeIsUnchanged()
    {
        // Arrange
        Environment.ExitCode = 0;
        var resource = new ResourceJsonNode(new JsonObject { ["resourceType"] = "Patient", ["id"] = "x", ["active"] = "not-a-boolean" });
        using var console = new ConsoleCapture();

        // Act
        ResourceCommand.RunValidation(resource, new R4CoreSchemaProvider(), "Patient", "r4", includeInvalid: true);

        // Assert
        console.Error.ShouldContain("Validation Issues Detected");
        Environment.ExitCode.ShouldBe(0);
    }

    [Fact]
    public void GivenInvalidResource_WhenValidatingWithoutIncludeInvalid_ThenExitCodeIsOne()
    {
        // Arrange
        Environment.ExitCode = 0;
        var resource = new ResourceJsonNode(new JsonObject { ["resourceType"] = "Patient", ["id"] = "x", ["active"] = "not-a-boolean" });
        using var console = new ConsoleCapture();

        // Act
        ResourceCommand.RunValidation(resource, new R4CoreSchemaProvider(), "Patient", "r4", includeInvalid: false);

        // Assert
        Environment.ExitCode.ShouldBe(1);
    }
}
