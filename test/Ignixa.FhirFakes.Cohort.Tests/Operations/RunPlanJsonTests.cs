// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Operations;

public class RunPlanJsonTests
{
    private const string PinnedJson = """
        {
          "patients": 1000,
          "shards": 2,
          "seed": 18446744073709551615,
          "modelHash": "00112233445566778899aabbccddeeff",
          "engineVersion": 1,
          "flavor": "acute-care",
          "shardTargetBytes": 64000000000,
          "effectiveModel": {
            "modelVersion": 1,
            "volumes": {
              "lab": {
                "density": 0.5
              }
            }
          }
        }

        """;

    [Fact]
    public void GivenPlan_WhenSerialized_ThenPinnedUtf8WithLfAndTrailingNewline() =>
        Encoding.UTF8.GetString(RunPlanJson.Serialize(Plan())).ShouldBe(PinnedJson.ReplaceLineEndings("\n"));

    [Fact]
    public void GivenPlan_WhenRoundTripped_ThenEqual()
    {
        // Arrange
        RunPlan plan = Plan();

        // Act
        RunPlan parsed = RunPlanJson.Parse(RunPlanJson.Serialize(plan));

        // Assert
        parsed.ShouldSatisfyAllConditions(
            p => (p.Patients, p.Shards, p.Seed, p.ModelHash, p.EngineVersion, p.Flavor, p.ShardTargetBytes)
                .ShouldBe((plan.Patients, plan.Shards, plan.Seed, plan.ModelHash, plan.EngineVersion, plan.Flavor, plan.ShardTargetBytes)),
            p => JsonNode.DeepEquals(p.EffectiveModel, plan.EffectiveModel).ShouldBeTrue());
    }

    [Fact]
    public void GivenDefaultModelPlan_WhenRoundTripped_ThenEffectiveModelHashUnchanged()
    {
        // Arrange
        EffectiveModel model = ModelLoader.LoadDefault();
        RunPlan plan = Plan() with { EffectiveModel = model.Merged, ModelHash = model.Hash };

        // Act
        RunPlan parsed = RunPlanJson.Parse(RunPlanJson.Serialize(plan));

        // Assert
        ModelLoader.Load([new ModelLayer("plan", parsed.EffectiveModel)]).Hash.ShouldBe(model.Hash);
    }

    [Theory]
    [InlineData("\"patients\": 1000,", "\"patients\": 1000, \"extra\": 1,")]
    [InlineData("\"patients\": 1000,", "")]
    [InlineData("\"patients\": 1000,", "\"patients\": 1000, \"patients\": 1000,")]
    [InlineData("\"patients\": 1000,", "\"patients\": -1,")]
    [InlineData("\"shards\": 2,", "\"shards\": 0,")]
    [InlineData("\"shards\": 2,", "\"shards\": 2.5,")]
    [InlineData("\"seed\": 18446744073709551615,", "\"seed\": \"42\",")]
    [InlineData("\"modelHash\": \"00112233445566778899aabbccddeeff\",", "\"modelHash\": \"00112233445566778899AABBCCDDEEFF\",")]
    [InlineData("\"modelHash\": \"00112233445566778899aabbccddeeff\",", "\"modelHash\": \"0011\",")]
    [InlineData("\"engineVersion\": 1,", "\"engineVersion\": -1,")]
    [InlineData("\"flavor\": \"acute-care\",", "\"flavor\": \"\",")]
    [InlineData("\"shardTargetBytes\": 64000000000,", "\"shardTargetBytes\": 0,")]
    [InlineData("\"effectiveModel\": {", "\"effectiveModel\": [], \"x\": {")]
    [InlineData("\"density\": 0.5", "\"density\": 0.5, \"density\": 0.6")]
    public void GivenInvalidPlan_WhenParsed_ThenFormatException(string find, string replace)
    {
        // Arrange
        string valid = Encoding.UTF8.GetString(RunPlanJson.Serialize(Plan()));
        valid.ShouldContain(find);
        byte[] invalid = Encoding.UTF8.GetBytes(valid.Replace(find, replace, StringComparison.Ordinal));

        // Act / Assert
        Should.Throw<FormatException>(() => RunPlanJson.Parse(invalid));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{")]
    [InlineData("null")]
    public void GivenNotAPlanDocument_WhenParsed_ThenFormatException(string json) =>
        Should.Throw<FormatException>(() => RunPlanJson.Parse(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void GivenTrailingContent_WhenParsed_ThenFormatException() =>
        Should.Throw<FormatException>(() => RunPlanJson.Parse([.. RunPlanJson.Serialize(Plan()), .. "{}"u8]));

    [Fact]
    public void GivenPlanWithOverlays_WhenRoundTripped_ThenOverlaysAndTailBeforeTheModelAndEqual()
    {
        // Arrange
        RunPlan plan = Plan() with
        {
            Overlays = [Overlay.LoadEmbedded("septic-icu").Document, Overlay.LoadEmbedded("icu-heavy").Document],
            OverlayTail = JsonNode.Parse("""{"volumes":{"chart":{"density":0.1}}}""")!.AsObject(),
        };

        // Act
        byte[] json = RunPlanJson.Serialize(plan);
        RunPlan parsed = RunPlanJson.Parse(json);

        // Assert
        string text = Encoding.UTF8.GetString(json);
        text.IndexOf("\"overlays\"", StringComparison.Ordinal).ShouldBeLessThan(text.IndexOf("\"effectiveModel\"", StringComparison.Ordinal));
        parsed.Overlays.Count.ShouldBe(2);
        parsed.Overlays.Zip(plan.Overlays).ShouldAllBe(pair => JsonNode.DeepEquals(pair.First, pair.Second));
        JsonNode.DeepEquals(parsed.OverlayTail, plan.OverlayTail).ShouldBeTrue();
        RunPlanJson.Serialize(parsed).ShouldBe(json);
    }

    [Theory]
    [InlineData("\"overlays\": [],")]
    [InlineData("\"overlayTail\": {},")]
    [InlineData("\"overlays\": {},")]
    public void GivenMalformedOverlayMembers_WhenParsed_ThenFormatException(string members)
    {
        // Arrange
        string valid = Encoding.UTF8.GetString(RunPlanJson.Serialize(Plan()));
        byte[] invalid = Encoding.UTF8.GetBytes(valid.Replace("\"effectiveModel\":", members + " \"effectiveModel\":", StringComparison.Ordinal));

        // Act / Assert
        Should.Throw<FormatException>(() => RunPlanJson.Parse(invalid));
    }

    private static RunPlan Plan() => new(
        Patients: 1_000,
        Shards: 2,
        Seed: ulong.MaxValue,
        ModelHash: "00112233445566778899aabbccddeeff",
        EngineVersion: 1,
        Flavor: CohortInfo.FlavorName,
        EffectiveModel: JsonNode.Parse("""{"modelVersion":1,"volumes":{"lab":{"density":0.5}}}""")!.AsObject(),
        ShardTargetBytes: 64_000_000_000);
}
