// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// Reads and writes <see cref="RunPlan"/> as UTF-8 JSON (<c>plan.json</c>). Output is stable: fixed property order
/// with the (large) effective model last and in its own property order, two-space indentation, <c>\n</c> line
/// endings and a trailing newline. A plan with overlays also holds <c>overlays</c> (the overlay documents, in order) and,
/// when the run had a cli layer, <c>overlayTail</c>, both before the effective model; a plan without overlays holds neither,
/// so its bytes are those of a plan written before overlays existed. Parsing is strict: every other property is required,
/// <c>overlayTail</c> needs non-empty <c>overlays</c>, and unknown or repeated properties (at any depth, the documents
/// included), wrong value types and out-of-range values are rejected.
/// </summary>
internal static class RunPlanJson
{
    private const string Patients = "patients";
    private const string Shards = "shards";
    private const string Seed = "seed";
    private const string ModelHash = "modelHash";
    private const string EngineVersion = "engineVersion";
    private const string Flavor = "flavor";
    private const string ShardTargetBytes = "shardTargetBytes";
    private const string EffectiveModel = "effectiveModel";
    private const string Overlays = "overlays";
    private const string OverlayTail = "overlayTail";
    private const int ModelHashLength = 32;

    private static readonly string[] PlanProperties =
        [Patients, Shards, Seed, ModelHash, EngineVersion, Flavor, ShardTargetBytes, EffectiveModel];

    private static readonly string[] OptionalPlanProperties = [Overlays, OverlayTail];

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true, NewLine = "\n" };

    private static readonly StrictJsonReader Json = new("Run plan");

    /// <summary>
    /// Serializes <paramref name="plan"/> to stable UTF-8 JSON.
    /// </summary>
    public static byte[] Serialize(RunPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber(Patients, plan.Patients);
            writer.WriteNumber(Shards, plan.Shards);
            writer.WriteNumber(Seed, plan.Seed);
            writer.WriteString(ModelHash, plan.ModelHash);
            writer.WriteNumber(EngineVersion, plan.EngineVersion);
            writer.WriteString(Flavor, plan.Flavor);
            writer.WriteNumber(ShardTargetBytes, plan.ShardTargetBytes);
            if (plan.Overlays.Count > 0)
            {
                writer.WriteStartArray(Overlays);
                foreach (JsonObject overlay in plan.Overlays)
                {
                    overlay.WriteTo(writer);
                }

                writer.WriteEndArray();
                if (plan.OverlayTail is { } tail)
                {
                    writer.WritePropertyName(OverlayTail);
                    tail.WriteTo(writer);
                }
            }

            writer.WritePropertyName(EffectiveModel);
            plan.EffectiveModel.WriteTo(writer);
            writer.WriteEndObject();
        }

        buffer.Write("\n"u8);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// Parses a plan written by <see cref="Serialize"/>. Does not check the model against its hash; callers that run
    /// the plan must.
    /// </summary>
    /// <exception cref="FormatException"><paramref name="json"/> is not valid JSON or not a valid plan; the message
    /// names the offending property.</exception>
    public static RunPlan Parse(ReadOnlySpan<byte> json) => Json.Parse(json, ReadPlan);

    private static RunPlan ReadPlan(JsonElement root)
    {
        Dictionary<string, JsonElement> properties = Json.ReadObject(root, "$", PlanProperties, OptionalPlanProperties);
        string modelHash = Json.ReadNonEmptyString(properties[ModelHash], $"$.{ModelHash}");
        if (modelHash.Length != ModelHashLength || !modelHash.All(char.IsAsciiHexDigitLower))
        {
            throw Json.Invalid($"$.{ModelHash}", $"must be {ModelHashLength} lower-case hex digits.");
        }

        int shards = Json.ReadNonNegativeInt32(properties[Shards], $"$.{Shards}");
        if (shards < 1)
        {
            throw Json.Invalid($"$.{Shards}", "must be at least 1.");
        }

        long shardTargetBytes = Json.ReadNonNegativeInt64(properties[ShardTargetBytes], $"$.{ShardTargetBytes}");
        if (shardTargetBytes < 1)
        {
            throw Json.Invalid($"$.{ShardTargetBytes}", "must be at least 1.");
        }

        List<JsonObject> overlays = [];
        if (properties.TryGetValue(Overlays, out JsonElement overlaysElement))
        {
            if (overlaysElement.ValueKind != JsonValueKind.Array || overlaysElement.GetArrayLength() == 0)
            {
                throw Json.Invalid($"$.{Overlays}", "must be a non-empty array (omit it for a run without overlays).");
            }

            int index = 0;
            foreach (JsonElement overlay in overlaysElement.EnumerateArray())
            {
                overlays.Add(ReadModel(overlay, ModelPath.Index($"$.{Overlays}", index++)));
            }
        }

        JsonObject? overlayTail = null;
        if (properties.TryGetValue(OverlayTail, out JsonElement tailElement))
        {
            if (overlays.Count == 0)
            {
                throw Json.Invalid($"$.{OverlayTail}", $"is only valid with {Overlays}.");
            }

            overlayTail = ReadModel(tailElement, $"$.{OverlayTail}");
        }

        return new RunPlan(
            Patients: Json.ReadNonNegativeInt64(properties[Patients], $"$.{Patients}"),
            Shards: shards,
            Seed: Json.ReadUInt64(properties[Seed], $"$.{Seed}"),
            ModelHash: modelHash,
            EngineVersion: Json.ReadNonNegativeInt32(properties[EngineVersion], $"$.{EngineVersion}"),
            Flavor: Json.ReadNonEmptyString(properties[Flavor], $"$.{Flavor}"),
            EffectiveModel: ReadModel(properties[EffectiveModel], $"$.{EffectiveModel}"),
            ShardTargetBytes: shardTargetBytes)
        {
            Overlays = overlays,
            OverlayTail = overlayTail,
        };
    }

    private static JsonObject ReadModel(JsonElement element, string path)
    {
        RejectRepeatedNames(element, path);
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Json.Invalid(path, "must be an object.");
        }

        // Copied out of the document, which is disposed once parsing returns.
        return JsonNode.Parse(element.GetRawText())!.AsObject();
    }

    // JsonNode would only detect a repeated name lazily, deep inside model loading or hashing.
    private static void RejectRepeatedNames(JsonElement element, string path)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach ((string name, JsonElement value) in Json.ReadMap(element, path))
                {
                    RejectRepeatedNames(value, ModelPath.Property(path, name));
                }

                break;
            case JsonValueKind.Array:
                int index = 0;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    RejectRepeatedNames(item, ModelPath.Index(path, index++));
                }

                break;
        }
    }
}
