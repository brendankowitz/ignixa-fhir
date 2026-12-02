// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.EdgeCases;
using Ignixa.Serialization.SourceNodes;

namespace Ignixa.FhirFakes.DataQuality;

/// <summary>
/// The faults <see cref="DataQualityPipeline"/> can inject into one resource tree: which schema-typed elements each may
/// target, and how it changes the chosen one.
/// </summary>
internal static class SingleResourceFaults
{
    /// <summary>The run of underscores <see cref="FaultKind.PlaceholderText"/> writes.</summary>
    public const string Placeholder = "___";

    /// <summary>The placeholder number <see cref="FaultKind.SentinelValue"/> writes.</summary>
    public const string Sentinel = "999999";

    /// <summary>The supported faults, in ascending order.</summary>
    public static readonly IReadOnlyList<FaultKind> Supported =
    [
        FaultKind.UnitVariant,
        FaultKind.MissingUnit,
        FaultKind.SentinelValue,
        FaultKind.FloatNoise,
        FaultKind.ReducedDatePrecision,
        FaultKind.TrailingWhitespace,
        FaultKind.PlaceholderText,
        FaultKind.FreeTextCode,
        FaultKind.CodeSystemFallback,
        FaultKind.CorrectedStatus,
    ];

    // Quantity and the R4 data types and profiles derived from it.
    private static readonly HashSet<string> QuantityTypes =
        new(["Quantity", "SimpleQuantity", "Age", "Count", "Distance", "Duration", "MoneyQuantity"], StringComparer.Ordinal);

    /// <summary>The manifest category of a supported fault.</summary>
    public static string Category(FaultKind fault) => fault switch
    {
        FaultKind.UnitVariant => "data-quality.unitVariant",
        FaultKind.MissingUnit => "data-quality.missingUnit",
        FaultKind.SentinelValue => "data-quality.sentinelValue",
        FaultKind.FloatNoise => "data-quality.floatNoise",
        FaultKind.ReducedDatePrecision => "data-quality.reducedDatePrecision",
        FaultKind.TrailingWhitespace => "data-quality.trailingWhitespace",
        FaultKind.PlaceholderText => "data-quality.placeholderText",
        FaultKind.FreeTextCode => "data-quality.freeTextCode",
        FaultKind.CodeSystemFallback => "data-quality.codeSystemFallback",
        FaultKind.CorrectedStatus => "data-quality.correctedStatus",
        _ => throw Unsupported(fault),
    };

    /// <summary>
    /// The elements of <paramref name="resource"/> that <paramref name="fault"/> may target, in depth-first pre-order.
    /// </summary>
    public static List<IElement> Candidates(FaultKind fault, IElement resource, string? localCodeSystem)
    {
        var found = new List<IElement>();

        // Resource metadata (tags, security labels, profiles) is server-managed and keeps test-isolation tags
        // searchable, so faults never touch it.
        foreach (IElement child in resource.Children().Where(child => child.Name != "meta"))
        {
            if (IsCandidate(fault, child, resource, localCodeSystem))
            {
                found.Add(child);
            }

            Collect(child, fault, localCodeSystem, found);
        }

        return found;
    }

    /// <summary>
    /// Injects <paramref name="fault"/> into <paramref name="target"/>, one of its <see cref="Candidates"/>, in place.
    /// <paramref name="choose"/> picks one of <c>count</c> forms where the fault has several (a unit's variants).
    /// </summary>
    public static MutationRecord Apply(FaultKind fault, IElement target, Func<int, int> choose, string? localCodeSystem)
    {
        (string? before, string? after, string description) = fault switch
        {
            FaultKind.UnitVariant => ReplaceUnit(target, choose),
            FaultKind.MissingUnit => DropUnit(target),
            FaultKind.SentinelValue => ReplaceNumber(target, Sentinel, "Measurement replaced by a placeholder number."),
            FaultKind.FloatNoise => ReplaceNumber(target, WithFloatNoise(NumberLiteral(target)!), "Decimal written with binary floating-point noise."),
            FaultKind.ReducedDatePrecision => ReplaceString(target, StringValue(target)![..10], "dateTime written as a date only."),
            FaultKind.TrailingWhitespace => ReplaceString(target, StringValue(target) + " ", "Trailing whitespace appended."),
            FaultKind.PlaceholderText => ReplaceString(target, Placeholder, "Text replaced by a run of underscores."),
            FaultKind.FreeTextCode => DropCodings(target),
            FaultKind.CodeSystemFallback => ReplaceString(target, localCodeSystem!, "Code system replaced by a local code system."),
            FaultKind.CorrectedStatus => ReplaceString(target, "corrected", "Final status written as corrected."),
            _ => throw Unsupported(fault),
        };

        return new MutationRecord(Category(fault), target.Location, before, after, description) { Fault = fault };
    }

    private static ArgumentException Unsupported(FaultKind fault) =>
        new($"Fault {fault} is not applied to a single resource; the cohort engine applies it.", nameof(fault));

    private static void Collect(IElement parent, FaultKind fault, string? localCodeSystem, List<IElement> found)
    {
        foreach (IElement child in parent.Children())
        {
            if (IsCandidate(fault, child, parent, localCodeSystem))
            {
                found.Add(child);
            }

            Collect(child, fault, localCodeSystem, found);
        }
    }

    private static bool IsCandidate(FaultKind fault, IElement element, IElement parent, string? localCodeSystem) => fault switch
    {
        FaultKind.UnitVariant => element.Name == "unit" && IsQuantity(parent) && StringValue(element) is { } unit && UnitVariants.Of(unit).Count > 0,
        FaultKind.MissingUnit => IsQuantity(element) && element.Children().Any(child => child.Name is "unit" or "system" or "code"),
        FaultKind.SentinelValue => element.Name == "value" && IsQuantity(parent) && NumberLiteral(element) is { } value && value != Sentinel,
        FaultKind.FloatNoise => element.InstanceType == "decimal" && NumberLiteral(element) is { } literal && CanCarryNoise(literal),
        FaultKind.ReducedDatePrecision => element.InstanceType == "dateTime" && StringValue(element) is { } dateTime && dateTime.Contains('T', StringComparison.Ordinal),
        FaultKind.TrailingWhitespace => element.InstanceType == "string" && element.Name is "display" or "text" && StringValue(element) is { Length: > 0 } text && !char.IsWhiteSpace(text[^1]),
        FaultKind.PlaceholderText => element.InstanceType == "string" && element.Name == "text" && StringValue(element) is { } text && text != Placeholder,
        FaultKind.FreeTextCode => element.InstanceType == "CodeableConcept" && element.Children("coding").Count > 0 && FreeText(element) is not null,
        FaultKind.CodeSystemFallback => element.Name == "system" && parent.InstanceType == "Coding" && StringValue(element) is { } system && system != localCodeSystem,
        FaultKind.CorrectedStatus => element.Name == "status" && parent.InstanceType is "Observation" or "DiagnosticReport" && StringValue(element) == "final",
        _ => throw Unsupported(fault),
    };

    private static bool IsQuantity(IElement element) => QuantityTypes.Contains(element.InstanceType);

    private static (string?, string?, string) ReplaceUnit(IElement unit, Func<int, int> choose)
    {
        IReadOnlyList<string> variants = UnitVariants.Of(StringValue(unit)!);
        return ReplaceString(unit, variants[choose(variants.Count)], "Unit written as a variant spelling.");
    }

    private static (string?, string?, string) DropUnit(IElement quantity)
    {
        JsonObject node = ObjectNode(quantity);
        string? before = StringValue(Child(quantity, "unit")) ?? StringValue(Child(quantity, "code"));
        foreach (string name in (string[])["unit", "_unit", "system", "_system", "code", "_code"])
        {
            node.Remove(name);
        }

        return (before, null, "Quantity unit, system and code removed.");
    }

    private static (string?, string?, string) DropCodings(IElement concept)
    {
        JsonObject node = ObjectNode(concept);
        string text = FreeText(concept)!;
        string before = node["coding"]!.ToJsonString();
        node.Remove("coding");
        node.Remove("_coding");
        node["text"] = text;
        return (before, text, "Codings removed, leaving free text only.");
    }

    // The concept's text, else its first coding's display: what a free-text concept keeps.
    private static string? FreeText(IElement concept) =>
        StringValue(Child(concept, "text"))
        ?? concept.Children("coding").Select(coding => StringValue(Child(coding, "display"))).FirstOrDefault(display => display is not null);

    private static IElement? Child(IElement element, string name) => element.Children(name) is { Count: > 0 } children ? children[0] : null;

    private static (string?, string?, string) ReplaceString(IElement leaf, string after, string description)
    {
        string? before = StringValue(leaf);
        Replace(ValueNode(leaf)!, JsonValue.Create(after));
        return (before, after, description);
    }

    private static (string?, string?, string) ReplaceNumber(IElement leaf, string literal, string description)
    {
        string? before = NumberLiteral(leaf);
        Replace(ValueNode(leaf)!, JsonNode.Parse(literal)!);
        return (before, literal, description);
    }

    // The next double above the value, written in shortest round-trip form: the noise of a binary floating-point export.
    private static string WithFloatNoise(string literal) =>
        Math.BitIncrement(double.Parse(literal, NumberStyles.Float, CultureInfo.InvariantCulture)).ToString("R", CultureInfo.InvariantCulture);

    private static bool CanCarryNoise(string literal) =>
        double.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) && value != 0;

    private static JsonValue? ValueNode(IElement? leaf) => leaf?.Meta<JsonPrimitiveValueNode>()?.Value;

    private static string? StringValue(IElement? leaf) =>
        ValueNode(leaf) is { } value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static string? NumberLiteral(IElement leaf) =>
        ValueNode(leaf) is { } value && value.GetValueKind() == JsonValueKind.Number ? value.ToJsonString() : null;

    private static JsonObject ObjectNode(IElement element) =>
        element.Meta<JsonNode>() as JsonObject
        ?? throw new InvalidOperationException($"Element '{element.Location}' has no backing JSON object.");

    private static void Replace(JsonNode node, JsonNode replacement)
    {
        switch (node.Parent)
        {
            case JsonArray array:
                array[array.IndexOf(node)] = replacement;
                break;
            case JsonObject parent:
                parent[parent.First(property => ReferenceEquals(property.Value, node)).Key] = replacement;
                break;
            default:
                throw new InvalidOperationException("A primitive value has no mutable parent container.");
        }
    }
}
