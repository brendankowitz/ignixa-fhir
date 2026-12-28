// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Operations;
using Ignixa.FhirFakes.Cohort.Tests.Support;

namespace Ignixa.FhirFakes.Cohort.Tests.Engine;

/// <summary>
/// Pins, to the engine version, what the other goldens leave open: every fidelity tier's values, as a hash of three
/// patients' whole output, and which patients an overlay selects.
/// </summary>
public class TierGoldenTests
{
    private const ulong Seed = 42;
    private const int TierPatients = 3;
    private const int OverlayPatients = 100;

    // As many decimals as the catalogs' largest values can be written with, which show the last bits of a value, so any change
    // in the arithmetic behind it changes the hash.
    private const int ExactDecimals = 15;

    [Fact]
    public void GivenEachFidelityTier_WhenThreePatientsAreGenerated_ThenTheirBytesHashToTheGolden()
    {
        // Act
        var lines = new StringBuilder();
        foreach (string tier in FidelitySection.Tiers)
        {
            string[] patients = EngineRuns.PerPatient(ExactModel(tier), Seed, ..TierPatients);
            for (int i = 0; i < patients.Length; i++)
            {
                lines.Append(tier).Append(" p").Append(i).Append(' ').Append(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(patients[i])))).Append('\n');
            }
        }

        // Assert
        GoldenFile.AssertMatches(EngineRuns.GoldenPath("golden-seed42-tiers.txt"), Encoding.UTF8.GetBytes(lines.ToString()));
    }

    [Fact]
    public void GivenOverlays_WhenPatientsAreSelected_ThenTheSelectionMatchesTheGolden()
    {
        // Arrange
        Overlay[] overlays = [BuildOverlay("half", """{"fraction":0.5}"""), BuildOverlay("icu-third", """{"fraction":0.33,"when":{"encounter.hasIcu":true}}""")];
        OverlaySelector selector = OverlaySelector.Create(EngineRuns.GoldenModel, overlays, tail: null);
        var sampler = new SkeletonSampler(EngineRuns.GoldenModel);

        // Act
        int[] masks = [.. Enumerable.Range(0, OverlayPatients).Select(i => selector.Select(Seed, sampler.Sample(Seed, i)))];

        // Assert
        IEnumerable<string> lines = overlays.Select((overlay, bit) =>
            $"{overlay.Name}: {string.Join(' ', Enumerable.Range(0, OverlayPatients).Where(i => (masks[i] & (1 << bit)) != 0))}\n");
        GoldenFile.AssertMatches(EngineRuns.GoldenPath("golden-seed42-overlay-selection.txt"), Encoding.UTF8.GetBytes(string.Concat(lines)));
    }

    private static Overlay BuildOverlay(string name, string applies) =>
        Overlay.FromDocument(new JsonObject
        {
            ["name"] = name,
            ["applies"] = JsonNode.Parse(applies),
            ["patch"] = new JsonObject { ["volumes"] = new JsonObject { ["chart"] = new JsonObject { ["density"] = 0.2 } } },
        });

    private static EffectiveModel ExactModel(string tier)
    {
        var items = new JsonObject(((string[])["lab", "chart", "output", "edVitalSigns"]).Select(catalog => KeyValuePair.Create(catalog, (JsonNode?)new JsonObject(
            EngineRuns.GoldenModel.Merged["items"]![catalog]!.AsObject().Select(item => KeyValuePair.Create(item.Key, (JsonNode?)new JsonObject { ["decimals"] = ExactDecimals }))))));

        // Shares and lags whose weights are square roots an approximation rounds differently, so replacing the exact one shows.
        var baselines = new JsonObject(EngineRuns.GoldenModel.Model.Baselines.Keys.Select((code, i) => KeyValuePair.Create(code, (JsonNode?)new JsonObject
        {
            ["betweenPatientShare"] = i % 2 == 0 ? 0.2 : 0.25,
            ["lag1"] = i % 2 == 0 ? 0.5 : 0.9,
        })));
        var patch = new JsonObject { ["items"] = items, ["baselines"] = baselines, ["fidelity"] = new JsonObject { ["labs"] = tier, ["charting"] = tier } };
        return EngineRuns.Patched(patch.ToJsonString());
    }
}
