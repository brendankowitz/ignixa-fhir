// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.FhirFakes.Cohort.Model;

namespace Ignixa.FhirFakes.Cohort.Cli.Commands;

/// <summary>
/// Builds the <c>cli</c> model layer from <c>--set</c>, <c>--density</c>, <c>--fidelity</c> and <c>--messiness</c> flags,
/// so that the one layer has exactly the effect of applying the flags one after the other as merge patches.
/// </summary>
/// <remarks>
/// Flags compose as RFC 7396 patches do: a later value replaces an earlier one, and an object merges into an earlier
/// object member by member. The one sequence a single merge patch cannot express is an object written at or beneath a
/// path that an earlier flag set to <c>null</c> or to a non-object value (the sequence would replace the member
/// wholesale), so that is rejected rather than approximated.
/// </remarks>
internal static class CliModelLayer
{
    public const string LayerName = "cli";

    public const string SetFlag = "--set";
    public const string DensityFlag = "--density";
    public const string FidelityFlag = "--fidelity";
    public const string MessinessFlag = "--messiness";

    private static readonly JsonDocumentOptions ValueOptions = new() { AllowDuplicateProperties = false };

    /// <summary>
    /// Builds the layer from <paramref name="flags"/>, each a flag name and its argument, in command-line order.
    /// </summary>
    /// <returns>The layer, or <see langword="null"/> when no flag is given.</returns>
    /// <exception cref="CommandFailedException">A flag is malformed; the message names the flag and its argument.</exception>
    public static ModelLayer? Build(IEnumerable<(string Flag, string Argument)> flags)
    {
        JsonObject? patch = null;
        foreach ((string flag, string argument) in flags)
        {
            (string[] path, JsonNode? value) = flag switch
            {
                SetFlag => ParseSet(argument),
                DensityFlag => ParseDensity(argument),
                FidelityFlag => ParseFidelity(argument),
                MessinessFlag => (["messiness", "scale"], JsonValue.Create(ParseNumber(argument, $"{MessinessFlag} {argument}"))),
                _ => throw new ArgumentOutOfRangeException(nameof(flags), flag, "Not a model layer flag."),
            };
            patch ??= [];
            Write(patch, path, value, $"{flag} {argument}");
        }

        return patch is null ? null : new ModelLayer(LayerName, patch);
    }

    /// <summary>Parses <c>path=json</c>, where the path is dotted and bracketed in the style of <see cref="ModelPath"/>.</summary>
    private static (string[] Path, JsonNode? Value) ParseSet(string argument)
    {
        string context = $"{SetFlag} {argument}";
        (string[] path, int equals) = ParsePath(argument, context);
        string json = argument[(equals + 1)..];
        try
        {
            return (path, JsonNode.Parse(json, documentOptions: ValueOptions));
        }
        catch (JsonException exception)
        {
            throw Failed($"{SetFlag} {argument[..equals]}", $"'{json}' is not valid JSON ({exception.Message}). Quote strings, for example \"text\"");
        }
    }

    /// <summary>
    /// Reads the path of a <c>--set</c> argument up to its first top-level <c>=</c>: an optional <c>$</c>, then segments
    /// that are either names (after a <c>.</c>, except the first) or <c>['key']</c> / <c>["key"]</c>.
    /// </summary>
    /// <returns>The non-empty segments and the index of the <c>=</c>.</returns>
    private static (string[] Path, int EqualsIndex) ParsePath(string argument, string context)
    {
        List<string> path = [];
        int i = argument.StartsWith('$') ? 1 : 0;
        bool first = i == 0;
        while (true)
        {
            string segment;
            if (i < argument.Length && argument[i] == '[')
            {
                char quote = i + 1 < argument.Length ? argument[i + 1] : '\0';
                int close = quote is '\'' or '"' ? argument.IndexOf($"{quote}]", i + 2, StringComparison.Ordinal) : -1;
                if (close < 0)
                {
                    throw Failed(context, "a bracketed key must be quoted and closed, as ['A41.9'] or [\"A41.9\"]");
                }

                segment = argument[(i + 2)..close];
                i = close + 2;
            }
            else
            {
                if (!first)
                {
                    if (i >= argument.Length || argument[i] != '.')
                    {
                        throw Failed(context, "expected '.' or '[' between path segments");
                    }

                    i++;
                }

                int end = argument.IndexOfAny(['.', '[', ']', '='], i);
                end = end < 0 ? argument.Length : end;
                segment = argument[i..end];
                i = end;
            }

            if (segment.Length == 0)
            {
                throw Failed(context, "path segments must not be empty");
            }

            path.Add(segment);
            first = false;
            if (i >= argument.Length)
            {
                throw Failed(context, "expected path=value, with a JSON value");
            }

            if (argument[i] == '=')
            {
                return ([.. path], i);
            }
        }
    }

    private static (string[] Path, JsonNode? Value) ParseDensity(string argument)
    {
        string context = $"{DensityFlag} {argument}";
        (string group, string factor) = SplitPair(argument, context, "group=factor");
        if (ModelValidator.DensityGroupError(group) is { } error)
        {
            throw Failed(context, error.Message);
        }

        return (["volumes", group, "density"], JsonValue.Create(ParseNumber(factor, context)));
    }

    private static (string[] Path, JsonNode? Value) ParseFidelity(string argument)
    {
        string context = $"{FidelityFlag} {argument}";
        (string provider, string tier) = SplitPair(argument, context, "provider=tier");
        if (ModelValidator.FidelityProviderError(provider) is { } error)
        {
            throw Failed(context, error.Message);
        }

        return (["fidelity", provider], JsonValue.Create(tier));
    }

    private static (string Key, string Value) SplitPair(string argument, string context, string shape)
    {
        int equals = argument.IndexOf('=', StringComparison.Ordinal);
        return equals < 0 ? throw Failed(context, $"expected {shape}") : (argument[..equals], argument[(equals + 1)..]);
    }

    private static double ParseNumber(string text, string context) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number)
            ? number
            : throw Failed(context, $"'{text}' is not a finite number");

    /// <summary>Writes <paramref name="value"/> at <paramref name="path"/> of the accumulated patch, composing as described on the type.</summary>
    private static void Write(JsonObject patch, string[] path, JsonNode? value, string context)
    {
        JsonObject parent = patch;
        string location = ModelPath.Root;
        foreach (string segment in path[..^1])
        {
            location = ModelPath.Property(location, segment);
            if (!parent.TryGetPropertyValue(segment, out JsonNode? existing))
            {
                JsonObject created = [];
                parent[segment] = created;
                parent = created;
            }
            else
            {
                parent = existing as JsonObject ?? throw Unrepresentable(context, location, existing);
            }
        }

        Merge(parent, path[^1], value, ModelPath.Property(location, path[^1]), context);
    }

    private static void Merge(JsonObject parent, string name, JsonNode? value, string location, string context)
    {
        if (value is JsonObject incoming && parent.TryGetPropertyValue(name, out JsonNode? existing))
        {
            JsonObject target = existing as JsonObject ?? throw Unrepresentable(context, location, existing);
            foreach ((string member, JsonNode? memberValue) in incoming.ToArray())
            {
                Merge(target, member, memberValue, ModelPath.Property(location, member), context);
            }

            return;
        }

        parent[name] = value?.DeepClone();
    }

    private static CommandFailedException Unrepresentable(string context, string location, JsonNode? earlier) =>
        Failed(
            context,
            $"an earlier flag set {location} to {earlier?.ToJsonString() ?? "null"}, so this one cannot also patch inside it; set the whole value in one flag");

    private static CommandFailedException Failed(string context, string reason) => new(ExitCodes.Error, $"{context}: {reason.TrimEnd('.')}.");
}
