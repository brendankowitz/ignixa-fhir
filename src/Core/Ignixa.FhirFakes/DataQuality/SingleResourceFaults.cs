// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.EdgeCases;

namespace Ignixa.FhirFakes.DataQuality;

/// <summary>
/// The faults <see cref="DataQualityPipeline"/> can inject into one resource tree: which schema-typed elements each may
/// target, and how it changes the chosen one.
/// </summary>
internal static partial class SingleResourceFaults
{
    // The supported faults, in ascending order, with their manifest categories: the one category<->fault mapping, which
    // MutationRecord.Fault inverts.
    private static readonly (FaultKind Fault, string Category)[] Categories =
    [
        (FaultKind.UnitVariant, "data-quality.unitVariant"),
        (FaultKind.MissingUnit, "data-quality.missingUnit"),
        (FaultKind.SentinelValue, "data-quality.sentinelValue"),
        (FaultKind.FloatNoise, "data-quality.floatNoise"),
        (FaultKind.ReducedDatePrecision, "data-quality.reducedDatePrecision"),
        (FaultKind.TrailingWhitespace, "data-quality.trailingWhitespace"),
        (FaultKind.PlaceholderText, "data-quality.placeholderText"),
        (FaultKind.FreeTextCode, "data-quality.freeTextCode"),
        (FaultKind.CodeSystemFallback, "data-quality.codeSystemFallback"),
        (FaultKind.CorrectedStatus, "data-quality.correctedStatus"),
    ];

    private static readonly Dictionary<FaultKind, string> CategoriesByFault = Categories.ToDictionary(entry => entry.Fault, entry => entry.Category);

    private static readonly Dictionary<string, FaultKind> FaultsByCategory = Categories.ToDictionary(entry => entry.Category, entry => entry.Fault, StringComparer.Ordinal);

    /// <summary>The supported faults, in ascending order.</summary>
    public static readonly IReadOnlyList<FaultKind> Supported = [.. Categories.Select(entry => entry.Fault)];

    // Quantity and the R4 data types and profiles derived from it.
    private static readonly HashSet<string> QuantityTypes =
        new(["Quantity", "SimpleQuantity", "Age", "Count", "Distance", "Duration", "MoneyQuantity"], StringComparer.Ordinal);

    // The quantity types whose invariants (age-1, cnt-3, dis-1, mtqy-1, and drt-1 in R4B) require a code beside the value.
    private static readonly HashSet<string> CodedQuantityTypes = new(["Age", "Count", "Distance", "Duration", "MoneyQuantity"], StringComparer.Ordinal);

    // The JSON number FaultKind.SentinelValue writes.
    private static readonly string SentinelLiteral = FaultValues.SentinelValue.ToString(CultureInfo.InvariantCulture);

    /// <summary>The manifest category of a supported fault.</summary>
    public static string Category(FaultKind fault) => CategoriesByFault.TryGetValue(fault, out string? category) ? category : throw Unsupported(fault);

    /// <summary>The supported fault whose manifest category is <paramref name="category"/>; null for any other category.</summary>
    public static FaultKind? FaultOf(string category) => FaultsByCategory.TryGetValue(category, out FaultKind fault) ? fault : null;

    /// <summary>
    /// The elements of <paramref name="resource"/> that <paramref name="fault"/> may target, in depth-first pre-order.
    /// </summary>
    public static List<IElement> Candidates(FaultKind fault, IElement resource, string? localCodeSystem)
    {
        var found = new List<IElement>();
        Collect(resource, fault, localCodeSystem, withinRequiredBinding: false, found);
        return found;
    }

    /// <summary>
    /// Prepares <paramref name="fault"/> on <paramref name="target"/>, one of its <see cref="Candidates"/>: reads and checks
    /// everything the change needs and returns its record and the write that makes it, so a failure leaves the resource
    /// untouched. <paramref name="choose"/> picks one of <c>count</c> forms where the fault has several (a unit's variants).
    /// </summary>
    /// <exception cref="InvalidOperationException">The target does not hold what the fault changes; the message names its location.</exception>
    public static (MutationRecord Record, Action Write) Prepare(FaultKind fault, IElement target, Func<int, int> choose, string? localCodeSystem)
    {
        (string? before, string? after, string description, Action write) = fault switch
        {
            FaultKind.UnitVariant => ReplaceUnit(target, choose),
            FaultKind.MissingUnit => DropUnit(target),
            FaultKind.SentinelValue => ReplaceNumber(target, SentinelLiteral, "Measurement replaced by a placeholder number."),
            FaultKind.FloatNoise => ReplaceNumber(target, WithFloatNoise(target), "Decimal written with binary floating-point noise."),
            FaultKind.ReducedDatePrecision => ReplaceString(target, DatePart(target), "dateTime written as a date only."),
            FaultKind.TrailingWhitespace => ReplaceString(target, RequiredString(target) + FaultValues.TrailingWhitespace, "Trailing whitespace appended."),
            FaultKind.PlaceholderText => ReplaceString(target, FaultValues.Placeholder, "Text replaced by a run of underscores."),
            FaultKind.FreeTextCode => DropCodings(target),
            FaultKind.CodeSystemFallback => ReplaceString(target, localCodeSystem!, "Code system replaced by a local code system."),
            FaultKind.CorrectedStatus => ReplaceString(target, FaultValues.CorrectedStatus, "Final status written as corrected."),
            _ => throw Unsupported(fault),
        };

        return (new MutationRecord(Category(fault), target.Location, before, after, description), write);
    }

    private static ArgumentException Unsupported(FaultKind fault) =>
        new($"Fault {fault} is not applied to a single resource; the cohort engine applies it.", nameof(fault));

    private static void Collect(IElement parent, FaultKind fault, string? localCodeSystem, bool withinRequiredBinding, List<IElement> found)
    {
        // Resource metadata (tags, security labels, profiles), of the resource and of any contained or bundled one, is
        // server-managed and keeps test-isolation tags searchable, so faults never touch it.
        foreach (IElement child in parent.Children().Where(child => child.InstanceType != "Meta"))
        {
            if (ChangesComparedBounds(fault, child))
            {
                continue;
            }

            bool requiredBinding = withinRequiredBinding || ElementTreeEnumerator.IsRequiredBound(child.Type);
            if (!(requiredBinding && ReplacesCodings(fault)) && IsCandidate(fault, child, parent, localCodeSystem))
            {
                found.Add(child);
            }

            Collect(child, fault, localCodeSystem, requiredBinding, found);
        }
    }

    // Faults that leave an element without a code from its value set, which a required binding does not allow.
    private static bool ReplacesCodings(FaultKind fault) => fault is FaultKind.FreeTextCode or FaultKind.CodeSystemFallback;

    // The base invariants of a Range (rng-2) and of a Period with both bounds (per-1) compare the bounds, which fails when a
    // number, unit or precision changes on one side only.
    private static bool ChangesComparedBounds(FaultKind fault, IElement element) => element.InstanceType switch
    {
        "Range" => fault is FaultKind.UnitVariant or FaultKind.MissingUnit or FaultKind.SentinelValue or FaultKind.FloatNoise,
        "Period" => fault is FaultKind.ReducedDatePrecision && Child(element, "start") is not null && Child(element, "end") is not null,
        _ => false,
    };

    private static bool IsCandidate(FaultKind fault, IElement element, IElement parent, string? localCodeSystem) => fault switch
    {
        FaultKind.UnitVariant => element.Name == "unit" && IsQuantity(parent) && StringValue(element) is { } unit && UnitVariants.Of(unit).Count > 0,
        FaultKind.MissingUnit => IsQuantity(element) && !CodedQuantityTypes.Contains(element.InstanceType) && NumberLiteral(Child(element, "value")) is not null && element.Children().Any(child => child.Name is "unit" or "system" or "code"),
        FaultKind.SentinelValue => element.Name == "value" && IsQuantity(parent) && NumberLiteral(element) is { } value && value != SentinelLiteral,
        FaultKind.FloatNoise => element.InstanceType == "decimal" && parent.InstanceType != "Count" && NumberLiteral(element) is { } literal && CanCarryNoise(literal) && !IsCertainProbability(element, literal),
        FaultKind.ReducedDatePrecision => element.InstanceType == "dateTime" && StringValue(element) is { } dateTime && IsDateTimeWithTime(dateTime),
        FaultKind.TrailingWhitespace => element.InstanceType == "string" && element.Name is "display" or "text" && StringValue(element) is { Length: > 0 } text && !char.IsWhiteSpace(text[^1]),
        FaultKind.PlaceholderText => element.InstanceType == "string" && element.Name == "text" && StringValue(element) is { } text && text != FaultValues.Placeholder,
        FaultKind.FreeTextCode => element.InstanceType == "CodeableConcept" && element.Children("coding").Count > 0 && FreeText(element) is not null,
        FaultKind.CodeSystemFallback => element.Name == "system" && parent.InstanceType == "Coding" && StringValue(element) is { } system && system != localCodeSystem && !string.IsNullOrWhiteSpace(StringValue(Child(parent, "code"))),
        FaultKind.CorrectedStatus => element.Name == "status" && parent.InstanceType is "Observation" or "DiagnosticReport" && StringValue(element) == "final",
        _ => throw Unsupported(fault),
    };

    private static bool IsQuantity(IElement element) => QuantityTypes.Contains(element.InstanceType);

    private static (string?, string?, string, Action) ReplaceUnit(IElement unit, Func<int, int> choose)
    {
        IReadOnlyList<string> variants = UnitVariants.Of(RequiredString(unit));
        if (variants.Count == 0)
        {
            throw Malformed(unit, "a unit with a variant spelling");
        }

        return ReplaceString(unit, variants[choose(variants.Count)], "Unit written as a variant spelling.");
    }

    private static (string?, string?, string, Action) DropUnit(IElement quantity)
    {
        JsonObject node = ObjectNode(quantity);
        string? before = StringValue(Child(quantity, "unit")) ?? StringValue(Child(quantity, "code"));
        return (before, null, "Quantity unit, system and code removed.", () =>
        {
            foreach (string name in (string[])["unit", "_unit", "system", "_system", "code", "_code"])
            {
                node.Remove(name);
            }
        });
    }

    private static (string?, string?, string, Action) DropCodings(IElement concept)
    {
        JsonObject node = ObjectNode(concept);
        string text = FreeText(concept) ?? throw Malformed(concept, "a text or coding display");
        string before = node["coding"]?.ToJsonString() ?? throw Malformed(concept, "codings");
        return (before, text, "Codings removed, leaving free text only.", () =>
        {
            node.Remove("coding");
            node.Remove("_coding");
            node["text"] = text;
        });
    }

    // The concept's text, else its first coding's display: what a free-text concept keeps.
    private static string? FreeText(IElement concept) =>
        StringValue(Child(concept, "text"))
        ?? concept.Children("coding").Select(coding => StringValue(Child(coding, "display"))).FirstOrDefault(display => display is not null);

    private static IElement? Child(IElement element, string name) => element.Children(name) is { Count: > 0 } children ? children[0] : null;

    private static (string?, string?, string, Action) ReplaceString(IElement leaf, string after, string description)
    {
        JsonValue node = RequiredValueNode(leaf);
        string location = leaf.Location;
        return (StringValue(leaf), after, description, () => JsonLeaf.Replace(node, JsonValue.Create(after), location));
    }

    private static (string?, string?, string, Action) ReplaceNumber(IElement leaf, string literal, string description)
    {
        JsonValue node = RequiredValueNode(leaf);
        string location = leaf.Location;
        JsonNode replacement = JsonNode.Parse(literal)!;
        return (NumberLiteral(leaf), literal, description, () => JsonLeaf.Replace(node, replacement, location));
    }

    // The date of a dateTime that has a time, which is what reducing its precision keeps.
    private static string DatePart(IElement leaf)
    {
        string dateTime = RequiredString(leaf);
        return IsDateTimeWithTime(dateTime) ? dateTime[..10] : throw Malformed(leaf, "a FHIR dateTime with a time on a calendar date");
    }

    // The lexical grammar alone admits impossible dates such as 2025-02-29, which are not a date to reduce to.
    private static bool IsDateTimeWithTime(string dateTime) =>
        DateTimeWithTime().IsMatch(dateTime)
        && DateOnly.TryParseExact(dateTime.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    // A predicted probability may not exceed 100 (ras-2), which noise on 100 would.
    private static bool IsCertainProbability(IElement element, string literal) =>
        element.Location.EndsWith(".probabilityDecimal", StringComparison.Ordinal)
        && double.Parse(literal, NumberStyles.Float, CultureInfo.InvariantCulture) == 100;

    // The noisy double, written in shortest round-trip form: the noise of a binary floating-point export.
    private static string WithFloatNoise(IElement leaf)
    {
        string literal = NumberLiteral(leaf) is { } number && CanCarryNoise(number) ? number : throw Malformed(leaf, "a finite non-zero number whose noisy form is finite");
        return FaultValues.WithFloatNoise(double.Parse(literal, NumberStyles.Float, CultureInfo.InvariantCulture)).ToString("R", CultureInfo.InvariantCulture);
    }

    // Noise on double.MaxValue overflows to infinity, which JSON cannot represent.
    private static bool CanCarryNoise(string literal) =>
        double.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
        && double.IsFinite(value)
        && value != 0
        && double.IsFinite(FaultValues.WithFloatNoise(value));

    private static JsonValue? ValueNode(IElement? leaf) => leaf is null ? null : JsonLeaf.ResolveValueNode(leaf);

    private static JsonValue RequiredValueNode(IElement leaf) => ValueNode(leaf) ?? throw Malformed(leaf, "a JSON value");

    private static string? StringValue(IElement? leaf) =>
        ValueNode(leaf) is { } value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static string RequiredString(IElement leaf) => StringValue(leaf) ?? throw Malformed(leaf, "a string value");

    private static string? NumberLiteral(IElement? leaf) =>
        ValueNode(leaf) is { } value && value.GetValueKind() == JsonValueKind.Number ? value.ToJsonString() : null;

    private static JsonObject ObjectNode(IElement element) =>
        element.Meta<JsonNode>() as JsonObject
        ?? throw new InvalidOperationException($"Element '{element.Location}' has no backing JSON object.");

    private static InvalidOperationException Malformed(IElement element, string expected) =>
        new($"Element '{element.Location}' does not hold {expected}.");

    // The R4 dateTime grammar, restricted to values with a time (which then carry seconds and a time zone).
    [GeneratedRegex(
        @"^([0-9]([0-9]([0-9][1-9]|[1-9]0)|[1-9]00)|[1-9]000)-(0[1-9]|1[0-2])-(0[1-9]|[12][0-9]|3[01])T([01][0-9]|2[0-3]):[0-5][0-9]:([0-5][0-9]|60)(\.[0-9]+)?(Z|[+-]((0[0-9]|1[0-3]):[0-5][0-9]|14:00))\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex DateTimeWithTime();
}
