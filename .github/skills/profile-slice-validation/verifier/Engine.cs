using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ignixa.PackageManagement.Infrastructure.Snapshot;
using Ignixa.PackageManagement.Models;
using Ignixa.PackageManagement.Validation;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Generated;
using Ignixa.Validation;
using Ignixa.Validation.Abstractions;

namespace Ignixa.ProfileSliceValidationVerifier;

/// <summary>
/// The production path: profiles loaded as package resources, then <c>meta.profile</c> resolved and validated at Full depth.
/// </summary>
internal sealed partial class Engine(IEnumerable<(string Url, Form Form, Slicing Slicing)> profiles)
{
    private static readonly R4CoreSchemaProvider Core = new();
    private static readonly ValidationSettings Full = new() { Depth = ValidationDepth.Full };

    private readonly PackageBackedValidationSetup _setup = PackageBackedValidator.Create(new PackageValidationOptions
    {
        BaseSchemaProvider = Core,
        PackageResources =
        [
            .. profiles.Select(profile => new ExtractedResource
            {
                ResourceType = "StructureDefinition",
                Canonical = profile.Url,
                ResourceId = profile.Url[(profile.Url.LastIndexOf('/') + 1)..],
                ResourceJson = Bound.Profile(profile.Url, profile.Form,
                    profile.Form == Form.Snapshot ? Snapshot(profile.Slicing) : Bound.Elements(profile.Slicing)),
                FhirVersion = "4.0.1",
            }),
        ],
    });

    /// <summary>
    /// The broken slicing rules that the product reports, sorted. A slicing it says it did not enforce is <c>deferred</c>.
    /// Any other problem means that the check itself is wrong, so it throws.
    /// </summary>
    public List<string> Broken(string patient)
    {
        var element = JsonNodeSourceNode.Create(JsonNode.Parse(patient)!).ToElement(_setup.SchemaProvider);
        var schema = _setup.SchemaResolver.ResolveForElement(element) ?? throw new InvalidOperationException("No schema.");
        var result = schema.Validate(element, Full);
        var broken = result.Issues.Select(Rule).OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList();
        return result.IsValid == broken.All(rule => rule == "deferred")
            ? broken
            : throw new InvalidOperationException($"IsValid is {result.IsValid}, but the issues are {string.Join("; ", broken)}.");
    }

    /// <summary>The R4 Patient snapshot, which has one telecom element and no children under it, with that element sliced.</summary>
    private static JsonArray Snapshot(Slicing slicing)
    {
        var patient = JsonNode.Parse("""{"baseDefinition":"http://hl7.org/fhir/StructureDefinition/Patient"}""")!.AsObject();
        var elements = new SnapshotGenerator().GenerateSnapshotElements(patient, new PackageSnapshotBaseResolver([], Core))
            ?? throw new InvalidOperationException("No Patient snapshot.");
        var telecom = elements.Single(element => ((string)element!["path"]!).StartsWith("Patient.telecom", StringComparison.Ordinal))!;
        var at = elements.IndexOf(telecom);
        elements.RemoveAt(at);
        foreach (var element in Bound.Elements(slicing))
        {
            elements.Insert(at++, element!.DeepClone());
        }

        return elements;
    }

    private static string? Rule(ValidationIssue issue)
    {
        switch (issue.Code)
        {
            case "slicing-deferred":
                return "deferred";
            case "slicing-out-of-order":
                return "out-of-order";
            case "slicing-unmatched" when Item().Match(issue.Path) is { Success: true } item:
                return $"not-allowed {item.Value}";
            case "slicing-cardinality" when Cardinality().Match(issue.Message) is { Success: true } match:
                return $"{(match.Groups[2].Value == "least" ? "too-few" : "too-many")} {match.Groups[1].Value}";
        }

        var isProblem = issue.Severity is IssueSeverity.Error or IssueSeverity.Fatal
            || issue.Code == "unresolvable-profile" || issue.Code.StartsWith("slicing", StringComparison.Ordinal);
        return isProblem ? throw new InvalidOperationException($"Unexpected {issue.Code} at {issue.Path}: {issue.Message}") : null;
    }

    [GeneratedRegex(@"telecom\[\d+\]$")]
    private static partial Regex Item();

    [GeneratedRegex("^Slice '([^']+)' .* at (least|most) ")]
    private static partial Regex Cardinality();
}
