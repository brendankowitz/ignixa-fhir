// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Learning;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Tests.Support;
using Shouldly;

namespace Ignixa.FhirFakes.Cohort.Tests.Learning;

/// <summary>
/// A corpus record whose field has the wrong JSON type (a number where a string is expected, an object where an array is)
/// is the corpus's fault: the learner skips or counts it, or rejects it as a data error at its <c>file:line</c>, but never
/// fails with an internal error. Every field that any generated record of a kind carries, the first element of each array
/// included, is replaced in turn by values of other JSON types.
/// </summary>
public class WrongJsonTypeTests
{
    private const ulong Seed = 11;
    private const int Patients = 20;

    private static readonly Lazy<InMemoryResourceWriter> Corpus = new(() =>
        EngineRuns.GenerateRun(EngineRuns.FaultGoldenModel, Seed, 0, Patients));

    // Top-level fields some part of the learner reads, on some kind.
    private static readonly string[] ReadFields =
    [
        "authoredOn", "authorizingPrescription", "birthDate", "code", "collection", "context", "dateAsserted", "deceasedBoolean",
        "deceasedDateTime", "derivedFrom", "effectiveDateTime", "effectivePeriod", "encounter", "gender", "hospitalization", "id",
        "identifier", "interpretation", "issued", "managingOrganization", "medicationCodeableConcept", "medicationReference",
        "onsetDateTime", "partOf", "patient", "performedDateTime", "performedPeriod", "period", "recordedDate", "referenceRange",
        "request", "specimen", "status", "subject", "text", "valueQuantity", "valueString", "whenHandedOver", "whenPrepared",
    ];

    public static TheoryData<string> KindNames => [.. ResourceKinds.All.Select(info => info.Name)];

    [Theory]
    [MemberData(nameof(KindNames))]
    public void GivenRecordWithAFieldOfTheWrongJsonType_WhenLearned_ThenNoInternalError(string kindName)
    {
        // Arrange
        ResourceKinds.TryGetByName(kindName, out ResourceKindInfo? info).ShouldBeTrue();
        IReadOnlyList<byte[]> resources = Corpus.Value.Get(info!.Kind);
        resources.ShouldNotBeEmpty($"{kindName} should be in the sample corpus");
        byte[] patient = Corpus.Value.Get(ResourceKind.Patient)[0];
        string source = $"{info.PathSegment}.ndjson";
        List<string> internalErrors = [];
        int mutations = 0;

        // Act
        foreach ((string path, JsonObject mutated) in Mutations(resources))
        {
            mutations++;
            var learner = new ModelLearner(KindMap.ForEngine(EngineRuns.FaultGoldenModel), new LearnOptions(), EngineRuns.FaultGoldenModel.Model);
            Exception? failure = Capture(() =>
            {
                if (info.Kind != ResourceKind.Patient)
                {
                    learner.Observe(new CorpusRecord($"{ResourceKinds.Get(ResourceKind.Patient).PathSegment}.ndjson", 1, patient));
                }

                learner.Observe(new CorpusRecord(source, 2, Encoding.UTF8.GetBytes(mutated.ToJsonString())));
                learner.CompleteExact();
            });

            if (failure is InvalidDataException data)
            {
                data.Message.ShouldStartWith($"{source}:2: ", customMessage: path);
            }
            else if (failure is not null)
            {
                internalErrors.Add($"{path}: {failure.GetType().Name} {failure.InnerException?.GetType().Name}");
            }
        }

        // Assert
        mutations.ShouldBeGreaterThan(0);
        internalErrors.ShouldBeEmpty();
    }

    private static Exception? Capture(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    // Every field and first array element any of resources carries (resourceType aside, which only names the type), each
    // replaced in turn, in the first resource carrying it, by every value of the wrong JSON type.
    private static IEnumerable<(string Path, JsonObject Resource)> Mutations(IReadOnlyList<byte[]> resources)
    {
        HashSet<string> seen = ["resourceType"];
        foreach (byte[] json in resources)
        {
            var resource = (JsonObject)JsonNode.Parse(json)!;
            foreach (object[] path in Paths(resource, []))
            {
                string key = string.Join('.', path);
                if (!seen.Add(key))
                {
                    continue;
                }

                foreach (Func<JsonNode> replacement in WrongTypes(Find(resource, path)))
                {
                    var copy = (JsonObject)resource.DeepClone();
                    Replace(copy, path, replacement());
                    yield return ($"$.{key} = {replacement().ToJsonString()}", copy);
                }
            }
        }

        // Fields the learner reads that the engine may never write on this kind.
        var first = (JsonObject)JsonNode.Parse(resources[0])!;
        foreach (string name in ReadFields.Where(name => !seen.Contains(name)))
        {
            foreach (Func<JsonNode> value in WrongTypes(node: null))
            {
                var copy = (JsonObject)first.DeepClone();
                copy[name] = value();
                yield return ($"$.{name} (added) = {value().ToJsonString()}", copy);
            }
        }
    }

    private static IEnumerable<object[]> Paths(JsonNode node, object[] prefix)
    {
        switch (node)
        {
            case JsonObject jsonObject:
                foreach ((string name, JsonNode? child) in jsonObject)
                {
                    object[] path = [.. prefix, name];
                    yield return path;
                    if (child is not null)
                    {
                        foreach (object[] nested in Paths(child, path))
                        {
                            yield return nested;
                        }
                    }
                }

                break;
            case JsonArray { Count: > 0 } array:
                object[] first = [.. prefix, 0];
                yield return first;
                if (array[0] is { } item)
                {
                    foreach (object[] nested in Paths(item, first))
                    {
                        yield return nested;
                    }
                }

                break;
        }
    }

    private static Func<JsonNode>[] WrongTypes(JsonNode? node) => node switch
    {
        JsonObject => [() => JsonValue.Create(7), () => new JsonArray(), () => JsonValue.Create("x")],
        JsonArray => [() => JsonValue.Create(7), () => new JsonObject(), () => JsonValue.Create("x")],
        JsonValue value when value.GetValueKind() == JsonValueKind.Number => [() => JsonValue.Create("7"), () => new JsonObject()],
        _ => [() => JsonValue.Create(7), () => JsonValue.Create(true), () => new JsonObject(), () => new JsonArray()],
    };

    private static JsonNode? Find(JsonNode root, object[] path)
    {
        JsonNode? node = root;
        foreach (object segment in path)
        {
            node = segment is string name ? node![name] : node![(int)segment];
        }

        return node;
    }

    private static void Replace(JsonObject root, object[] path, JsonNode replacement)
    {
        JsonNode parent = Find(root, path[..^1])!;
        if (path[^1] is string name)
        {
            parent.AsObject()[name] = replacement;
        }
        else
        {
            parent.AsArray()[(int)path[^1]] = replacement;
        }
    }
}
