using Ignixa.Abstractions;
using Ignixa.FhirPath.Evaluation;
using Ignixa.FhirPath.Parser;

namespace Ignixa.FhirPathDateArithmeticVerifier;

/// <summary>Runs an expression through the production parser and interpreter and names the outcome.</summary>
internal sealed class Engine(IElement placeholder)
{
    private readonly FhirPathParser _parser = new();
    private readonly FhirPathEvaluator _evaluator = new();

    /// <summary>
    /// The value, <c>empty</c>, <c>error</c> for a FHIRPath error, or <c>threw</c> and the type for any other exception,
    /// which no rule allows.
    /// </summary>
    public string Evaluate(string expression, IElement? resource)
    {
        List<IElement> result;
        try
        {
            result = _evaluator.Evaluate(resource ?? placeholder, _parser.Parse(expression)).ToList();
        }
        catch (FhirPathEvaluationException)
        {
            return Oracle.Error;
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
        {
            return $"threw {exception.GetType().Name}";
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
