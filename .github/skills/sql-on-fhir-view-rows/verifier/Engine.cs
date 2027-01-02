using System.Globalization;
using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Extensions;
using Ignixa.SqlOnFhir.Evaluation;

#pragma warning disable CS0618 // ISourceNavigator is what the public evaluator accepts.

namespace Ignixa.SqlOnFhirViewRowsVerifier;

/// <summary>The production runner: JSON view and R4 resources in, rows out.</summary>
internal sealed class Engine(IReadOnlyList<Element> resources)
{
    private static readonly IFhirSchemaProvider _schema =
        FhirSpecificationExtensions.FromVersionString("4.0.1").GetSchemaProvider();

    private readonly SqlOnFhirEvaluator _evaluator = new();
    private readonly List<IElement> _resources =
        [.. resources.Select(resource => ResourceJsonNode.Parse(Bound.Json(resource)).ToElement(_schema))];

    public static ISourceNavigator Parse(string view) => JsonNodeSourceNode.Create(JsonNode.Parse(view)!, "ViewDefinition");

    /// <summary>The rows for one resource, or for all of them in one batch when <paramref name="index"/> is null.</summary>
    public List<string> Rows(ISourceNavigator view, int? index)
    {
        try
        {
            var rows = index is { } one ? _evaluator.Evaluate(view, _resources[one]) : _evaluator.EvaluateBatch(view, _resources);
            return Oracle.Canonical(rows.Select(row => row.Select(cell =>
                (cell.Key, Convert.ToString(cell.Value, CultureInfo.InvariantCulture) is { Length: > 0 } text ? text : "null"))));
        }
        catch (InvalidOperationException ex)
        {
            return [$"{Finding.Error}{ex.GetBaseException().Message}"];
        }
    }
}
