// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

// net10.0 only, as the engine's round trip (RoundTripTests): it checks the learner, not the runtime.
#if NET10_0_OR_GREATER

using System.Text;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Ignixa.FhirFakes.Cohort.Tests.Verification;
using Ignixa.FhirFakes.Cohort.Verification;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// <c>learn</c> then <c>verify</c>, as the commands do them: a corpus follows the model learned from it, and so does a run of
/// that model. What the engine cuts at the discharge, an ICU stay and the doses of an order, must be learned as before the cut,
/// or the learned model cuts it twice.
/// </summary>
public class LearnedCorpusRoundTripTests
{
    private const int Patients = 1_000;
    private const string Administrations = "$.chains.requestToAdministration.children";

    // The default model with the high-volume groups other than orders thinned.
    private const string Thinned = """{ "volumes": { "chart": { "density": 0.05 }, "lab": { "density": 0.1 }, "icuMedication": { "density": 0.1 }, "output": { "density": 0.1 } } }""";

    [Fact]
    public void GivenADefaultModelCorpus_WhenLearned_ThenTheCorpusAndARunOfTheLearnedModelVerifyAgainstIt()
    {
        // Arrange
        EffectiveModel generating = VerifierSamples.Patched(ModelLoader.LoadDefault(), Thinned);
        InMemoryResourceWriter corpus = EngineRuns.GenerateRun(generating, 42, 0, Patients);

        // Act
        EffectiveModel learned = Learned(Learn(corpus, _ => { }));
        VerificationReport ofCorpus = ModelVerifier.Verify(learned, VerifierSamples.LearnInProcess(generating, learned, Patients, 42).Layer);
        VerificationReport ofRun = ModelVerifier.Verify(learned, VerifierSamples.LearnInProcess(learned, learned, 300, 7).Layer);

        // Assert
        ofCorpus.Checks.Where(check => check.Status == CheckStatus.Fail).Select(check => check.ToString()).ShouldBeEmpty();
        ofRun.Checks.Where(check => check.Status == CheckStatus.Fail).Select(check => check.ToString()).ShouldBeEmpty();
        foreach (string path in (string[])[Administrations, "$.topology.icuLosDays"])
        {
            ofCorpus.Checks.Single(check => check.Path == path).Measured!.Value.ShouldBeLessThan(0.05, path);
        }

        // The learned tables are the generating model's, before any cut.
        IReadOnlyDictionary<string, ChainSpec> chains = learned.Model.Chains;
        Median(chains[ChainNames.RequestToAdministration].Children).ShouldBe(Median(generating.Model.Chains[ChainNames.RequestToAdministration].Children), 1.5);
        Median(learned.Model.Topology.IcuLosDays).ShouldBe(Median(generating.Model.Topology.IcuLosDays), 0.3);
    }

    [Theory]
    [InlineData("none", "given")]
    [InlineData("repeat", "planned")]
    [InlineData("noDischarge", "given")]
    public void GivenOrdersWithOrWithoutWhatTellsACutDose_WhenLearned_ThenTheTableIsOfPlannedDosesOnlyWithIt(string schedule, string basis)
    {
        // Arrange
        InMemoryResourceWriter corpus = EngineRuns.GenerateRun(EngineRuns.GoldenModel, 42, 0, 120);

        // Act
        JsonObject layer = Learn(corpus, resource =>
        {
            if ((string)resource["resourceType"]! == "MedicationRequest" && resource["dosageInstruction"]?[0] is JsonObject instruction)
            {
                bool coded = instruction["timing"]?["code"] is not null;
                instruction.Remove("timing");
                if (coded && schedule == "repeat")
                {
                    instruction["timing"] = new JsonObject { ["repeat"] = new JsonObject { ["frequency"] = 1, ["period"] = 8, ["periodUnit"] = "h" } };
                }
                else if (coded && schedule == "noDischarge")
                {
                    instruction["timing"] = new JsonObject { ["code"] = new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["code"] = "Q8H" }) } };
                }
            }

            if (schedule == "noDischarge" && (string)resource["resourceType"]! == "MedicationRequest")
            {
                resource.Remove("encounter");
            }
        });

        // Assert
        ((string)layer["support"]!["chains"]!["administrations"]!).ShouldBe(basis);
        layer["chains"]![ChainNames.RequestToAdministration]!["children"].ShouldNotBeNull();
    }

    private static double Median(DistributionSpec spec) => DistributionFactory.Create(spec, "$").Sample(0.5);

    // The model a --model file of the layer gives, over the shipped default.
    private static EffectiveModel Learned(JsonObject layer)
    {
        JsonObject shipped = ModelLoader.LoadDefault().Merged;
        return ModelLoader.Load([ModelLoader.ReadDefaultLayer(), new ModelLayer("learned", LearnedLayer.RelativeTo(shipped, layer).Layer)]);
    }

    private static JsonObject Learn(InMemoryResourceWriter corpus, Action<JsonObject> edit)
    {
        var learner = new ModelLearner(KindMap.ForEngine(ModelLoader.LoadDefault()), new LearnOptions());
        foreach (ResourceKindInfo info in ResourceKinds.All)
        {
            long line = 0;
            foreach (byte[] json in corpus.Get(info.Kind))
            {
                byte[] record = json;
                if (info.Kind == ResourceKind.MedicationRequest)
                {
                    JsonObject resource = JsonNode.Parse(json)!.AsObject();
                    edit(resource);
                    record = Encoding.UTF8.GetBytes(resource.ToJsonString());
                }

                learner.Observe(new CorpusRecord($"{info.PathSegment}.ndjson", ++line, record));
            }
        }

        return learner.Complete();
    }
}
#endif
