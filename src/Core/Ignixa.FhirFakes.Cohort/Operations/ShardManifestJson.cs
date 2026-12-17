// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Buffers;
using System.Text.Json;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// Reads and writes <see cref="ShardManifest"/> as UTF-8 JSON. Output is canonical: fixed property order, dictionary
/// keys in ordinal order, two-space indentation, <c>\n</c> line endings and a trailing newline, so equal manifests
/// always serialize to equal bytes on every platform. Parsing is strict: every property is required, and unknown or
/// repeated properties, wrong value types, negative counts, unknown kind names and uncatalogued fault names are rejected.
/// </summary>
public static class ShardManifestJson
{
    private const string ShardIndex = "shardIndex";
    private const string FirstPatient = "firstPatient";
    private const string EndPatient = "endPatient";
    private const string EngineVersion = "engineVersion";
    private const string ModelHash = "modelHash";
    private const string Seed = "seed";
    private const string Compressed = "compressed";
    private const string Truncations = "truncations";
    private const string Kinds = "kinds";
    private const string FaultCounts = "faultCounts";
    private const string Parts = "parts";
    private const string Resources = "resources";
    private const string Bytes = "bytes";
    private const string Kind = "kind";
    private const string Path = "path";
    private const string Sha256 = "sha256";
    private const int Sha256HexLength = 64;

    private static readonly string[] ManifestProperties =
        [ShardIndex, FirstPatient, EndPatient, EngineVersion, ModelHash, Seed, Compressed, Truncations, Kinds, FaultCounts, Parts];

    private static readonly string[] TotalsProperties = [Resources, Bytes];

    private static readonly string[] PartProperties = [Kind, Path, Bytes, Resources, Sha256];

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true, NewLine = "\n" };

    private static readonly StrictJsonReader Json = new("Shard manifest");

    /// <summary>
    /// Serializes <paramref name="manifest"/> to canonical UTF-8 JSON.
    /// </summary>
    public static byte[] Serialize(ShardManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber(ShardIndex, manifest.ShardIndex);
            writer.WriteNumber(FirstPatient, manifest.FirstPatient);
            writer.WriteNumber(EndPatient, manifest.EndPatient);
            writer.WriteNumber(EngineVersion, manifest.EngineVersion);
            writer.WriteString(ModelHash, manifest.ModelHash);
            writer.WriteNumber(Seed, manifest.Seed);
            writer.WriteBoolean(Compressed, manifest.Compressed);
            writer.WriteNumber(Truncations, manifest.Truncations);

            writer.WriteStartObject(Kinds);
            foreach (string name in manifest.Kinds.Keys.Order(StringComparer.Ordinal))
            {
                KindTotals totals = manifest.Kinds[name];
                writer.WriteStartObject(name);
                writer.WriteNumber(Resources, totals.Resources);
                writer.WriteNumber(Bytes, totals.Bytes);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();

            writer.WriteStartObject(FaultCounts);
            foreach (string name in manifest.FaultCounts.Keys.Order(StringComparer.Ordinal))
            {
                writer.WriteNumber(name, manifest.FaultCounts[name]);
            }

            writer.WriteEndObject();

            writer.WriteStartArray(Parts);
            foreach (PartRecord part in manifest.Parts)
            {
                writer.WriteStartObject();
                writer.WriteString(Kind, part.Kind);
                writer.WriteString(Path, part.Path);
                writer.WriteNumber(Bytes, part.Bytes);
                writer.WriteNumber(Resources, part.Resources);
                writer.WriteString(Sha256, part.Sha256);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        buffer.Write("\n"u8);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// Parses a manifest written by <see cref="Serialize"/>. Dictionaries in the result enumerate in ordinal key order.
    /// </summary>
    /// <exception cref="FormatException"><paramref name="json"/> is not valid JSON or not a valid manifest; the message
    /// names the offending property.</exception>
    public static ShardManifest Parse(ReadOnlySpan<byte> json) => Json.Parse(json, ReadManifest);

    private static ShardManifest ReadManifest(JsonElement root)
    {
        Dictionary<string, JsonElement> properties = Json.ReadObject(root, "$", ManifestProperties);
        long firstPatient = Json.ReadNonNegativeInt64(properties[FirstPatient], $"$.{FirstPatient}");
        long endPatient = Json.ReadNonNegativeInt64(properties[EndPatient], $"$.{EndPatient}");
        if (endPatient < firstPatient)
        {
            throw Json.Invalid($"$.{EndPatient}", $"must not be less than {FirstPatient} ({firstPatient}).");
        }

        return new ShardManifest(
            ShardIndex: Json.ReadNonNegativeInt32(properties[ShardIndex], $"$.{ShardIndex}"),
            FirstPatient: firstPatient,
            EndPatient: endPatient,
            Kinds: ReadKinds(properties[Kinds]),
            Parts: ReadParts(properties[Parts]),
            FaultCounts: ReadFaultCounts(properties[FaultCounts]),
            ModelHash: Json.ReadNonEmptyString(properties[ModelHash], $"$.{ModelHash}"),
            EngineVersion: Json.ReadNonNegativeInt32(properties[EngineVersion], $"$.{EngineVersion}"),
            Seed: Json.ReadUInt64(properties[Seed], $"$.{Seed}"),
            Truncations: Json.ReadNonNegativeInt64(properties[Truncations], $"$.{Truncations}"),
            Compressed: Json.ReadBoolean(properties[Compressed], $"$.{Compressed}"));
    }

    private static SortedDictionary<string, KindTotals> ReadKinds(JsonElement element)
    {
        var kinds = new SortedDictionary<string, KindTotals>(StringComparer.Ordinal);
        foreach ((string name, JsonElement value) in Json.ReadMap(element, $"$.{Kinds}"))
        {
            string path = $"$.{Kinds}.{name}";
            RequireKindName(name, path);
            Dictionary<string, JsonElement> totals = Json.ReadObject(value, path, TotalsProperties);
            kinds.Add(name, new KindTotals(
                Json.ReadNonNegativeInt64(totals[Resources], $"{path}.{Resources}"),
                Json.ReadNonNegativeInt64(totals[Bytes], $"{path}.{Bytes}")));
        }

        return kinds;
    }

    private static SortedDictionary<string, long> ReadFaultCounts(JsonElement element)
    {
        var faults = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach ((string name, JsonElement value) in Json.ReadMap(element, $"$.{FaultCounts}"))
        {
            string path = $"$.{FaultCounts}.{name}";
            if (!FaultCatalogue.TryGetByName(name, out _))
            {
                throw Json.Invalid(path, $"'{name}' is not a catalogued fault name.");
            }

            faults.Add(name, Json.ReadNonNegativeInt64(value, path));
        }

        return faults;
    }

    private static PartRecord[] ReadParts(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw Json.Invalid($"$.{Parts}", "must be an array.");
        }

        var parts = new PartRecord[element.GetArrayLength()];
        int index = 0;
        foreach (JsonElement item in element.EnumerateArray())
        {
            string path = $"$.{Parts}[{index}]";
            Dictionary<string, JsonElement> part = Json.ReadObject(item, path, PartProperties);
            string kind = Json.ReadNonEmptyString(part[Kind], $"{path}.{Kind}");
            RequireKindName(kind, $"{path}.{Kind}");
            string sha256 = Json.ReadNonEmptyString(part[Sha256], $"{path}.{Sha256}");
            if (sha256.Length != Sha256HexLength || !sha256.All(char.IsAsciiHexDigitLower))
            {
                throw Json.Invalid($"{path}.{Sha256}", $"must be {Sha256HexLength} lower-case hex digits.");
            }

            parts[index++] = new PartRecord(
                kind,
                Json.ReadNonEmptyString(part[Path], $"{path}.{Path}"),
                Json.ReadNonNegativeInt64(part[Bytes], $"{path}.{Bytes}"),
                Json.ReadNonNegativeInt64(part[Resources], $"{path}.{Resources}"),
                sha256);
        }

        return parts;
    }

    private static void RequireKindName(string name, string path)
    {
        if (!ResourceKinds.TryGetByName(name, out _))
        {
            throw Json.Invalid(path, $"'{name}' is not a resource kind name.");
        }
    }
}
