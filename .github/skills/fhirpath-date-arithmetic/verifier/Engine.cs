using Ignixa.Abstractions;
using Ignixa.FhirPath.Evaluation;
using Ignixa.FhirPath.Parser;

namespace Ignixa.FhirPathDateArithmeticVerifier;

/// <summary>Runs an expression through the production parser and interpreter and names the outcome.</summary>
internal sealed class Engine(IElement placeholder)
{
    private readonly FhirPathParser _parser = new();
    private readonly FhirPathEvaluator _evaluator = new();

    public string Evaluate(string expression, IElement? resource)
    {
        // A parse failure is not an answer to the question, so it propagates and stops the run.
        var parsed = _parser.Parse(expression);
        List<IElement> result;
        try
        {
            result = _evaluator.Evaluate(resource ?? placeholder, parsed).ToList();
        }
        catch (FhirPathEvaluationException)
        {
            return Oracle.Error;
        }

        return result.Count switch
        {
            0 => Oracle.Empty,
            1 => Describe(result[0]),
            _ => $"{result.Count} items"
        };
    }

    // Spelling differences that denote the same value are removed: 'Z' for +00:00, a leading T on a time, and the
    // trailing T of a partial dateTime.
    private static string Describe(IElement element)
    {
        var kind = element.InstanceType switch
        {
            "date" => Kind.Date.ToString(),
            "dateTime" => Kind.DateTime.ToString(),
            "time" => Kind.Time.ToString(),
            _ => element.InstanceType ?? "untyped"
        };
        var text = (element.Value?.ToString() ?? string.Empty).TrimStart('@').TrimStart('T').TrimEnd('T');
        return $"{kind}:{(text.EndsWith('Z') ? text[..^1] + "+00:00" : text)}";
    }
}
