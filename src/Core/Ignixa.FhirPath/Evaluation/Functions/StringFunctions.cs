/*
 * Copyright (c) 2025, Ignixa Contributors
 *
 * FhirPath string manipulation function implementations (Phase 23, Week 4).
 * Implements indexOf(), substring(), startsWith(), endsWith(), upper(), lower(),
 * length(), replace(), matches(), replaceMatches(), toChars(), join().
 */

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ignixa.Abstractions;
using Ignixa.FhirPath.Attributes;
using Ignixa.FhirPath.Expressions;

namespace Ignixa.FhirPath.Evaluation.Functions;

/// <summary>
/// String manipulation function implementations for FhirPath expressions.
/// </summary>
internal static class StringFunctions
{
    /// <summary>
    /// indexOf() - Returns the 0-based index of the first occurrence of a substring.
    /// Returns -1 if substring is not found.
    /// </summary>
    [FhirPathFunction("indexOf",
        SupportedContexts = "string-integer",
        ReturnType = "integer",
        MinArguments = 1,
        MaxArguments = 1,
        Category = "String",
        Description = "Returns the 0-based index of the first occurrence of a substring")]
    public static IEnumerable<IElement> IndexOf(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        if (arguments.Count == 0)
            throw new FhirPathEvaluationException("indexOf() requires a substring argument");

        if (!FunctionHelpers.TryGetSingleString(focus, "indexOf", context.Budget, out var str))
            return [];

        // Non-scoped function: evaluate argument in outer context (don't change $this)
        var substringResult = FunctionHelpers.SingleArgument("indexOf", evaluateExpression(context.Focus, arguments[0], context));
        if (substringResult?.Value is not string substring)
            return [];

        var index = str.IndexOf(substring, StringComparison.Ordinal);
        return [FunctionHelpers.CreateInteger(index)];
    }

    /// <summary>
    /// lastIndexOf() - Returns the 0-based index of the last occurrence of a substring.
    /// Returns -1 if substring is not found.
    /// If substring is empty string, returns the length of the input string.
    /// </summary>
    [FhirPathFunction("lastIndexOf",
        SupportedContexts = "string-integer",
        ReturnType = "integer",
        MinArguments = 1,
        MaxArguments = 1,
        Category = "String",
        Description = "Returns the 0-based index of the last occurrence of a substring")]
    public static IEnumerable<IElement> LastIndexOf(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        if (arguments.Count == 0)
            throw new FhirPathEvaluationException("lastIndexOf() requires a substring argument");

        if (!FunctionHelpers.TryGetSingleString(focus, "lastIndexOf", context.Budget, out var str))
            return [];

        // Non-scoped function: evaluate argument in outer context (don't change $this)
        var substringResult = FunctionHelpers.SingleArgument("lastIndexOf", evaluateExpression(context.Focus, arguments[0], context));
        if (substringResult?.Value is not string substring)
            return [];

        if (substring.Length == 0)
            return [FunctionHelpers.CreateInteger(str.Length)];

        var index = str.LastIndexOf(substring, StringComparison.Ordinal);
        return [FunctionHelpers.CreateInteger(index)];
    }

    /// <summary>
    /// substring() - Extracts a substring starting at a 0-based index.
    /// Optionally accepts a length parameter.
    /// </summary>
    [FhirPathFunction("substring",
        SupportedContexts = "string-string",
        ReturnType = "string",
        MinArguments = 1,
        MaxArguments = 2,
        Category = "String",
        Description = "Extracts a substring starting at a 0-based index")]
    public static IEnumerable<IElement> Substring(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        if (arguments.Count == 0)
            throw new FhirPathEvaluationException("substring() requires a start argument");

        if (!FunctionHelpers.TryGetSingleString(focus, "substring", context.Budget, out var str))
            return [];

        // Non-scoped function: evaluate arguments in outer context (don't change $this)
        var startResult = FunctionHelpers.SingleArgument("substring", evaluateExpression(context.Focus, arguments[0], context));
        if (startResult?.Value is not int start)
            return [];

        if (start < 0 || start >= str.Length)
            return [];

        int? length = null;
        if (arguments.Count > 1)
        {
            var lengthResult = FunctionHelpers.SingleArgument("substring", evaluateExpression(context.Focus, arguments[1], context));
            if (lengthResult?.Value is int len)
                length = len;
        }

        if (length.HasValue && length.Value <= 0)
            return [FunctionHelpers.CreateString(string.Empty)];

        var result = length.HasValue
            ? str.Substring(start, Math.Min(length.Value, str.Length - start))
            : str.Substring(start);

        return [FunctionHelpers.CreateString(result)];
    }

    /// <summary>
    /// startsWith() - Tests if a string starts with a given prefix.
    /// </summary>
    [FhirPathFunction("startsWith",
        SupportedContexts = "string-boolean",
        ReturnType = "boolean",
        MinArguments = 1,
        MaxArguments = 1,
        Category = "String",
        Description = "Tests if a string starts with a given prefix")]
    public static IEnumerable<IElement> StartsWith(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        if (arguments.Count == 0)
            throw new FhirPathEvaluationException("startsWith() requires a prefix argument");

        if (!FunctionHelpers.TryGetSingleString(focus, "startsWith", context.Budget, out var str))
            return [];

        // Non-scoped function: evaluate argument in outer context (don't change $this)
        var prefixResult = FunctionHelpers.SingleArgument("startsWith", evaluateExpression(context.Focus, arguments[0], context));
        if (prefixResult?.Value is not string prefix)
            return [];

        return FunctionHelpers.ReturnBoolean(str.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>
    /// endsWith() - Tests if a string ends with a given suffix.
    /// </summary>
    [FhirPathFunction("endsWith",
        SupportedContexts = "string-boolean",
        ReturnType = "boolean",
        MinArguments = 1,
        MaxArguments = 1,
        Category = "String",
        Description = "Tests if a string ends with a given suffix")]
    public static IEnumerable<IElement> EndsWith(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        if (arguments.Count == 0)
            throw new FhirPathEvaluationException("endsWith() requires a suffix argument");

        if (!FunctionHelpers.TryGetSingleString(focus, "endsWith", context.Budget, out var str))
            return [];

        // Non-scoped function: evaluate argument in outer context (don't change $this)
        var suffixResult = FunctionHelpers.SingleArgument("endsWith", evaluateExpression(context.Focus, arguments[0], context));
        if (suffixResult?.Value is not string suffix)
            return [];

        return FunctionHelpers.ReturnBoolean(str.EndsWith(suffix, StringComparison.Ordinal));
    }

    /// <summary>
    /// upper() - Converts a string to uppercase.
    /// </summary>
    [FhirPathFunction("upper",
        SupportedContexts = "string-string",
        ReturnType = "string",
        MinArguments = 0,
        MaxArguments = 0,
        Category = "String",
        Description = "Converts a string to uppercase")]
    public static IEnumerable<IElement> Upper(IEnumerable<IElement> focus, EvaluationContext context)
    {
        if (!FunctionHelpers.TryGetSingleString(focus, "upper", context.Budget, out var str))
            return [];

        return [FunctionHelpers.CreateString(str.ToUpperInvariant())];
    }

    /// <summary>
    /// lower() - Converts a string to lowercase.
    /// </summary>
    [FhirPathFunction("lower",
        SupportedContexts = "string-string",
        ReturnType = "string",
        MinArguments = 0,
        MaxArguments = 0,
        Category = "String",
        Description = "Converts a string to lowercase")]
    public static IEnumerable<IElement> Lower(IEnumerable<IElement> focus, EvaluationContext context)
    {
        if (!FunctionHelpers.TryGetSingleString(focus, "lower", context.Budget, out var str))
            return [];

        // FhirPath lower() function explicitly requires lowercase, ToLowerInvariant is intentional
#pragma warning disable CA1308 // Normalize strings to uppercase
        return [FunctionHelpers.CreateString(str.ToLowerInvariant())];
#pragma warning restore CA1308 // Normalize strings to uppercase
    }

    /// <summary>
    /// length() - Returns the number of characters in a string.
    /// </summary>
    [FhirPathFunction("length",
        SupportedContexts = "string-integer",
        ReturnType = "integer",
        MinArguments = 0,
        MaxArguments = 0,
        Category = "String",
        Description = "Returns the number of characters in a string")]
    public static IEnumerable<IElement> Length(IEnumerable<IElement> focus, EvaluationContext context)
    {
        if (!FunctionHelpers.TryGetSingleString(focus, "length", context.Budget, out var str))
            return [];

        return [FunctionHelpers.CreateInteger(str.Length)];
    }

    /// <summary>
    /// replace() - Replaces all occurrences of a pattern string with a substitution string.
    /// </summary>
    [FhirPathFunction("replace",
        SupportedContexts = "string-string",
        ReturnType = "string",
        MinArguments = 2,
        MaxArguments = 2,
        Category = "String",
        Description = "Replaces all occurrences of a pattern string with a substitution string")]
    public static IEnumerable<IElement> Replace(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        if (arguments.Count < 2)
            throw new FhirPathEvaluationException("replace() requires pattern and substitution arguments");

        if (!FunctionHelpers.TryGetSingleString(focus, "replace", context.Budget, out var str))
            return [];

        // Non-scoped function: evaluate arguments in outer context (don't change $this)
        var patternResult = FunctionHelpers.SingleArgument("replace", evaluateExpression(context.Focus, arguments[0], context));
        var substitutionResult = FunctionHelpers.SingleArgument("replace", evaluateExpression(context.Focus, arguments[1], context));

        if (patternResult?.Value is not string pattern || substitutionResult?.Value is not string substitution)
            return [];

        // Checked before building: an empty pattern multiplies the input by the substitution's length, so three
        // nested calls square and cube it.
        context.Budget.EnsureStringLength(ReplacedLength(str, pattern, substitution), "replace()");

        // Empty pattern: insert substitution between every character (per FHIRPath spec)
        // Example: 'abc'.replace('', 'x') → 'xaxbxcx'
        if (string.IsNullOrEmpty(pattern))
        {
            if (string.IsNullOrEmpty(str))
                return [FunctionHelpers.CreateString(substitution)];

            var result = new StringBuilder(substitution);
            foreach (var ch in str)
            {
                result.Append(ch);
                result.Append(substitution);
            }
            return [FunctionHelpers.CreateString(result.ToString())];
        }

        var replaced = str.Replace(pattern, substitution, StringComparison.Ordinal);
        return [FunctionHelpers.CreateString(replaced)];
    }

    /// <summary>
    /// The exact length <c>replace()</c> will produce, computed without building it.
    /// </summary>
    /// <remarks>
    /// Counts non-overlapping ordinal occurrences left to right, which is how
    /// <see cref="string.Replace(string, string, StringComparison)"/> finds them. An empty pattern matches before
    /// every character and at the end. Linear in the input, so it costs no more than the replacement.
    /// </remarks>
    private static long ReplacedLength(string input, string pattern, string substitution)
    {
        if (pattern.Length == 0)
        {
            return input.Length + ((long)input.Length + 1) * substitution.Length;
        }

        long occurrences = 0;
        var index = input.IndexOf(pattern, StringComparison.Ordinal);
        while (index >= 0)
        {
            occurrences++;
            index = input.IndexOf(pattern, index + pattern.Length, StringComparison.Ordinal);
        }

        return input.Length + occurrences * ((long)substitution.Length - pattern.Length);
    }

    /// <summary>
    /// matches() - Tests if a string matches a regular expression pattern.
    /// Per FHIRPath spec, uses single-line mode where '.' matches any character including newlines.
    /// </summary>
    [FhirPathFunction("matches",
        SupportedContexts = "string-boolean",
        ReturnType = "boolean",
        MinArguments = 1,
        MaxArguments = 1,
        Category = "String",
        Description = "Tests if a string matches a regular expression pattern")]
    public static IEnumerable<IElement> Matches(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        if (arguments.Count == 0)
            throw new FhirPathEvaluationException("matches() requires a regex argument");

        if (!FunctionHelpers.TryGetSingleString(focus, "matches", context.Budget, out var str))
            return [];

        // Non-scoped function: evaluate argument in outer context (don't change $this)
        var regexResult = FunctionHelpers.SingleArgument("matches", evaluateExpression(context.Focus, arguments[0], context));
        if (regexResult?.Value is not string pattern)
            return [];

        // FHIRPath uses single-line mode where '.' matches any character including newlines
        var regex = FhirPathRegex.Get(pattern, RegexOptions.Singleline, "matches", context.Budget);
        return FunctionHelpers.ReturnBoolean(FhirPathRegex.IsMatch(regex, pattern, str, "matches", context.Budget));
    }

    /// <summary>
    /// matchesFull() - Tests if the entire input string matches a regular expression pattern.
    /// Unlike matches(), this requires the entire string to match, not just a partial match.
    /// </summary>
    [FhirPathFunction("matchesFull",
        SupportedContexts = "string-boolean",
        ReturnType = "boolean",
        MinArguments = 1,
        MaxArguments = 2,
        Category = "String",
        Description = "Tests if the entire input string matches a regular expression pattern")]
    public static IEnumerable<IElement> MatchesFull(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        if (arguments.Count == 0)
            throw new FhirPathEvaluationException("matchesFull() requires a regex argument");

        if (!FunctionHelpers.TryGetSingleString(focus, "matchesFull", context.Budget, out var str))
            return [];

        // Non-scoped function: evaluate arguments in outer context (don't change $this)
        var regexResult = FunctionHelpers.SingleArgument("matchesFull", evaluateExpression(context.Focus, arguments[0], context));
        if (regexResult?.Value is not string pattern)
            return [];

        var options = RegexOptions.None;
        if (arguments.Count > 1)
        {
            var flagsResult = FunctionHelpers.SingleArgument("matchesFull", evaluateExpression(context.Focus, arguments[1], context));
            if (flagsResult?.Value is string flags)
            {
                options = ParseRegexFlags(flags);
            }
        }

        var regex = FhirPathRegex.GetAnchored(pattern, options, "matchesFull", context.Budget);
        return FunctionHelpers.ReturnBoolean(FhirPathRegex.IsMatch(regex, pattern, str, "matchesFull", context.Budget));
    }

    private static RegexOptions ParseRegexFlags(string flags)
    {
        var options = RegexOptions.None;
        foreach (var c in flags)
        {
            options |= c switch
            {
                'i' => RegexOptions.IgnoreCase,
                'm' => RegexOptions.Multiline,
                's' => RegexOptions.Singleline,
                'x' => RegexOptions.IgnorePatternWhitespace,
                _ => RegexOptions.None
            };
        }
        return options;
    }

    /// <summary>
    /// replaceMatches() - Replaces all regex pattern matches with a substitution string.
    /// </summary>
    [FhirPathFunction("replaceMatches",
        SupportedContexts = "string-string",
        ReturnType = "string",
        MinArguments = 2,
        MaxArguments = 2,
        Category = "String",
        Description = "Replaces all regex pattern matches with a substitution string")]
    public static IEnumerable<IElement> ReplaceMatches(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        if (arguments.Count < 2)
            throw new FhirPathEvaluationException("replaceMatches() requires pattern and substitution arguments");

        if (!FunctionHelpers.TryGetSingleString(focus, "replaceMatches", context.Budget, out var str))
            return [];

        // Non-scoped function: evaluate arguments in outer context (don't change $this)
        var patternResult = FunctionHelpers.SingleArgument("replaceMatches", evaluateExpression(context.Focus, arguments[0], context));
        var substitutionResult = FunctionHelpers.SingleArgument("replaceMatches", evaluateExpression(context.Focus, arguments[1], context));

        if (patternResult?.Value is not string pattern || substitutionResult?.Value is not string substitution)
            return [];

        // Empty pattern: return original string unchanged (regex behavior)
        if (string.IsNullOrEmpty(pattern))
            return [FunctionHelpers.CreateString(str)];

        var budget = context.Budget;
        // The linear engine's capture phase ignores the match timeout, so its input is bounded up front.
        if (FhirPathRegex.NeedsCaptures(substitution) && str.Length > budget.Limits.MaxRegexCaptureInputLength)
        {
            throw new FhirPathResourceLimitExceededException(string.Create(
                CultureInfo.InvariantCulture,
                $"replaceMatches() with a reference in its substitution accepts at most {budget.Limits.MaxRegexCaptureInputLength} characters of input, but was given {str.Length}."));
        }

        var regex = FhirPathRegex.Get(pattern, RegexOptions.None, "replaceMatches", budget);
        var result = FhirPathRegex.Replace(regex, pattern, str, substitution, "replaceMatches", budget);
        return [FunctionHelpers.CreateString(result)];
    }

    /// <summary>
    /// toChars() - Splits a string into individual characters.
    /// Returns a collection of single-character strings.
    /// </summary>
    [FhirPathFunction("toChars",
        SupportedContexts = "string-string",
        ReturnType = "string",
        SupportsCollections = true,
        MinArguments = 0,
        MaxArguments = 0,
        Category = "String",
        Description = "Splits a string into individual characters")]
    public static IEnumerable<IElement> ToChars(IEnumerable<IElement> focus, EvaluationContext context)
    {
        if (!FunctionHelpers.TryGetSingleString(focus, "toChars", context.Budget, out var str))
            return [];

        context.Budget.EnsureCollectionSize(str.Length, "toChars()");
        context.Budget.Charge(str.Length);
        return str.Select(c => FunctionHelpers.CreateString(c.ToString()));
    }

    /// <summary>
    /// join() - Concatenates a collection of strings with an optional separator.
    /// If separator is not provided, concatenates without separator.
    /// </summary>
    [FhirPathFunction("join",
        SupportedContexts = "string-string",
        ReturnType = "string",
        SupportsCollections = true,
        MinArguments = 0,
        MaxArguments = 1,
        Category = "String",
        Description = "Concatenates a collection of strings with an optional separator")]
    public static IEnumerable<IElement> Join(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        var focusElements = focus.ToList();

        // Get the separator (default to empty string if not provided)
        var separator = string.Empty;
        if (arguments.Count > 0)
        {
            var sepResult = FunctionHelpers.SingleArgument("join", evaluateExpression(focusElements, arguments[0], context));
            if (sepResult?.Value is string sepStr)
            {
                separator = sepStr;
            }
        }

        // Concatenate all string values with the separator
        var strings = focusElements
            .Select(e => WireValue.AsWireString(e.Value))
            .OfType<string>()
            .ToList();

        // Per FHIRPath, join() over an empty input collection yields empty ({}),
        // rendered as a null cell by SQL-on-FHIR. Matches the canonical sql-on-fhir.js
        // conformance suite (fn_join.json) and fhirpath.js's empty-guard in joinFn.
        if (focusElements.Count == 0)
        {
            return [];
        }

        // Each item costs a step on top of the characters it contributes: a million one-character items cost far
        // more than a million-character string.
        context.Budget.Charge(focusElements.Count);
        var joinedLength = strings.Sum(text => (long)text.Length) + (long)separator.Length * Math.Max(0, strings.Count - 1);
        context.Budget.EnsureStringLength(joinedLength, "join()");

        var result = string.Join(separator, strings);
        return [FunctionHelpers.CreateString(result)];
    }

    /// <summary>
    /// trim() - Removes leading and trailing whitespace from a string.
    /// </summary>
    [FhirPathFunction("trim",
        SupportedContexts = "string-string",
        ReturnType = "string",
        MinArguments = 0,
        MaxArguments = 0,
        Category = "String",
        Description = "Removes leading and trailing whitespace")]
    public static IEnumerable<IElement> Trim(IEnumerable<IElement> focus, EvaluationContext context)
    {
        if (!FunctionHelpers.TryGetSingleString(focus, "trim", context.Budget, out var str))
            return [];

        return [FunctionHelpers.CreateString(str.Trim())];
    }

    /// <summary>
    /// split() - Splits a string by a delimiter into a collection of strings.
    /// </summary>
    [FhirPathFunction("split",
        SupportedContexts = "string-string",
        ReturnType = "string",
        SupportsCollections = true,
        MinArguments = 1,
        MaxArguments = 1,
        Category = "String",
        Description = "Splits a string by a delimiter")]
    public static IEnumerable<IElement> Split(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        if (arguments.Count == 0)
            throw new FhirPathEvaluationException("split() requires a delimiter argument");

        if (!FunctionHelpers.TryGetSingleString(focus, "split", context.Budget, out var str))
            return [];

        // Non-scoped function: evaluate argument in outer context (don't change $this)
        var delimiterResult = FunctionHelpers.SingleArgument("split", evaluateExpression(context.Focus, arguments[0], context));
        if (delimiterResult?.Value is not string delimiter)
            return [];

        // Counted and charged before splitting, so a result over the limit or a cancelled scan stops without building it.
        EnsureSplitFits(str, delimiter, context.Budget);
        var parts = str.Split(delimiter, StringSplitOptions.None);
        return parts.Select(p => FunctionHelpers.CreateString(p));
    }

    /// <summary>
    /// Counts the parts <see cref="string.Split(string?, StringSplitOptions)"/> would return, charging each part
    /// during the scan so cancellation, the deadline, the step budget, and the collection limit are enforced before
    /// the array is allocated.
    /// </summary>
    internal static void EnsureSplitFits(string text, string delimiter, EvaluationBudget budget)
    {
        long parts = 1;
        budget.EnsureCollectionSize(parts, "split()");
        budget.Step();

        if (delimiter.Length == 0)
            return;

        var index = 0;
        while ((index = text.IndexOf(delimiter, index, StringComparison.Ordinal)) >= 0)
        {
            budget.EnsureCollectionSize(++parts, "split()");
            budget.Step();
            index += delimiter.Length;
        }
    }

    /// <summary>
    /// contains() - Tests if a string contains a substring (case-sensitive).
    /// </summary>
    [FhirPathFunction("contains",
        SupportedContexts = "string-boolean",
        ReturnType = "boolean",
        MinArguments = 1,
        MaxArguments = 1,
        Category = "String",
        Description = "Tests if a string contains a substring")]
    public static IEnumerable<IElement> Contains(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        if (arguments.Count == 0)
            throw new FhirPathEvaluationException("contains() requires a substring argument");

        if (!FunctionHelpers.TryGetSingleString(focus, "contains", context.Budget, out var str))
            return [];

        // Non-scoped function: evaluate argument in outer context (don't change $this)
        var substringResult = FunctionHelpers.SingleArgument("contains", evaluateExpression(context.Focus, arguments[0], context));
        if (substringResult?.Value is not string substring)
            return [];

        return FunctionHelpers.ReturnBoolean(str.Contains(substring, StringComparison.Ordinal));
    }

    /// <summary>
    /// encode() - Encodes the string using the specified encoding.
    /// Supports base64, urlbase64, and hex encodings.
    /// </summary>
    [FhirPathFunction("encode",
        SupportedContexts = "string-string",
        ReturnType = "string",
        MinArguments = 1,
        MaxArguments = 1,
        Category = "String",
        Description = "Encodes the string using the specified encoding")]
    public static IEnumerable<IElement> Encode(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        var element = FunctionHelpers.SingleInput("encode", focus);
        if (element?.Value is not string str)
            return [];

        context.Budget.ChargeText(str.Length);

        // Non-scoped function: evaluate argument in outer context (don't change $this)
        var encodingTypeResult = FunctionHelpers.SingleArgument("encode", evaluateExpression(context.Focus, arguments[0], context));
        var encodingType = encodingTypeResult?.Value?.ToString();

        if (encodingType is null)
            return [];

        // Base64 and hex both lengthen the input, so the length is checked before encoding.
        context.Budget.EnsureStringLength(EncodedLength(str, encodingType), "encode()");

#pragma warning disable CA1308 // Normalize strings to uppercase
        return encodingType.ToLowerInvariant() switch
        {
            "urlbase64" => [FunctionHelpers.CreateString(Convert.ToBase64String(Encoding.UTF8.GetBytes(str)).Replace('+', '-').Replace('/', '_'))],
            "base64" => [FunctionHelpers.CreateString(Convert.ToBase64String(Encoding.UTF8.GetBytes(str)))],
            "hex" => [FunctionHelpers.CreateString(Convert.ToHexString(Encoding.UTF8.GetBytes(str)).ToLowerInvariant())],
            _ => []
        };
#pragma warning restore CA1308 // Normalize strings to uppercase
    }

    private static long EncodedLength(string input, string encodingType)
    {
        long utf8Bytes = Encoding.UTF8.GetByteCount(input);
        return encodingType.Equals("hex", StringComparison.OrdinalIgnoreCase)
            ? 2 * utf8Bytes
            : (utf8Bytes + 2) / 3 * 4;
    }

    /// <summary>
    /// decode() - Decodes the string using the specified encoding.
    /// Supports base64, urlbase64, and hex encodings.
    /// </summary>
    [FhirPathFunction("decode",
        SupportedContexts = "string-string",
        ReturnType = "string",
        MinArguments = 1,
        MaxArguments = 1,
        Category = "String",
        Description = "Decodes the string using the specified encoding")]
    public static IEnumerable<IElement> Decode(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        var element = FunctionHelpers.SingleInput("decode", focus);
        if (element?.Value is not string str)
            return [];

        context.Budget.ChargeText(str.Length);

        // Non-scoped function: evaluate argument in outer context (don't change $this)
        var encodingTypeResult = FunctionHelpers.SingleArgument("decode", evaluateExpression(context.Focus, arguments[0], context));
        var encodingType = encodingTypeResult?.Value?.ToString();

        if (encodingType is null)
            return [];

        try
        {
#pragma warning disable CA1308 // Normalize strings to uppercase
            return encodingType.ToLowerInvariant() switch
            {
                "urlbase64" => [FunctionHelpers.CreateString(Encoding.UTF8.GetString(Convert.FromBase64String(str.Replace('-', '+').Replace('_', '/'))))],
                "base64" => [FunctionHelpers.CreateString(Encoding.UTF8.GetString(Convert.FromBase64String(str)))],
                "hex" => [FunctionHelpers.CreateString(Encoding.UTF8.GetString(Convert.FromHexString(str)))],
                _ => []
            };
#pragma warning restore CA1308 // Normalize strings to uppercase
        }
        catch (FormatException)
        {
            // Not valid base64 / hex: there is no decoded value. Convert.From*String throws only this for bad input.
            return [];
        }
    }

    /// <summary>
    /// escape() - Escapes the string using the specified escape type.
    /// Supports html, json, and url escape types.
    /// </summary>
    [FhirPathFunction("escape",
        SupportedContexts = "string-string",
        ReturnType = "string",
        MinArguments = 1,
        MaxArguments = 1,
        Category = "String",
        Description = "Escapes the string using the specified escape type")]
    public static IEnumerable<IElement> Escape(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        var element = FunctionHelpers.SingleInput("escape", focus);
        if (element?.Value is not string str)
            return [];

        context.Budget.ChargeText(str.Length);

        // Non-scoped function: evaluate argument in outer context (don't change $this)
        var escapeTypeResult = FunctionHelpers.SingleArgument("escape", evaluateExpression(context.Focus, arguments[0], context));
        var escapeType = escapeTypeResult?.Value?.ToString();

        if (escapeType is null)
            return [];

#pragma warning disable CA1308 // Normalize strings to uppercase
        var kind = escapeType.ToLowerInvariant();
#pragma warning restore CA1308 // Normalize strings to uppercase

        // Escaping lengthens its input - json doubles a run of backslashes - so the result is bounded before it is
        // built, or aggregate($total.escape('json'), '\\') doubles a string per item.
        context.Budget.EnsureStringLength(EscapedLengthBound(str, kind), "escape()");

        return kind switch
        {
            "html" => [FunctionHelpers.CreateString(WebUtility.HtmlEncode(str))],
            "json" => [FunctionHelpers.CreateString(EscapeJsonString(str))],
            "url" => [FunctionHelpers.CreateString(Uri.EscapeDataString(str))],
            _ => []
        };
    }

    /// <summary>
    /// An upper bound on the length <c>escape()</c> produces: exact for json, and the longest replacement each
    /// character can get for html (a numeric character reference) and url (three percent-encoded UTF-8 bytes per
    /// byte).
    /// </summary>
    private static long EscapedLengthBound(string text, string kind)
    {
        long length = 0;
        foreach (var c in text)
        {
            length += kind switch
            {
                "json" => c switch
                {
                    '"' or '\\' or '\b' or '\f' or '\n' or '\r' or '\t' => 2,
                    < (char)0x20 => 6,
                    _ => 1,
                },
                "html" => c switch
                {
                    '&' or '\'' => 5,
                    '<' or '>' => 4,
                    '"' => 6,
                    < (char)0xA0 => 1,
                    _ => 10,
                },
                "url" => c < 0x80 ? 3 : 9,
                _ => 1,
            };
        }

        return length;
    }

    /// <summary>
    /// Escapes a string for JSON using minimal escaping (only control characters, quotes, and backslashes).
    /// Unlike JsonSerializer, this does not escape characters like &lt; as \u003C.
    /// </summary>
    private static string EscapeJsonString(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20)
                    {
                        sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// unescape() - Unescapes the string using the specified escape type.
    /// Supports html, json, and url escape types.
    /// </summary>
    [FhirPathFunction("unescape",
        SupportedContexts = "string-string",
        ReturnType = "string",
        MinArguments = 1,
        MaxArguments = 1,
        Category = "String",
        Description = "Unescapes the string using the specified escape type")]
    public static IEnumerable<IElement> Unescape(
        IEnumerable<IElement> focus,
        IReadOnlyList<Expression> arguments,
        EvaluationContext context,
        Func<IEnumerable<IElement>, Expression, EvaluationContext, IEnumerable<IElement>> evaluateExpression)
    {
        var element = FunctionHelpers.SingleInput("unescape", focus);
        if (element?.Value is not string str)
            return [];

        context.Budget.ChargeText(str.Length);

        // Non-scoped function: evaluate argument in outer context (don't change $this)
        var escapeTypeResult = FunctionHelpers.SingleArgument("unescape", evaluateExpression(context.Focus, arguments[0], context));
        var escapeType = escapeTypeResult?.Value?.ToString();

        if (escapeType is null)
            return [];

        // No try/catch: HtmlDecode, UnescapeDataString and UnescapeJsonString all leave a malformed escape
        // in place rather than throwing, so the only exceptions left to catch here are ones that must surface.
#pragma warning disable CA1308 // Normalize strings to uppercase
        return escapeType.ToLowerInvariant() switch
        {
            "html" => [FunctionHelpers.CreateString(WebUtility.HtmlDecode(str))],
            "json" => [FunctionHelpers.CreateString(UnescapeJsonString(str))],
            "url" => [FunctionHelpers.CreateString(Uri.UnescapeDataString(str))],
            _ => []
        };
#pragma warning restore CA1308 // Normalize strings to uppercase
    }

    /// <summary>
    /// Unescapes a JSON-escaped string by converting JSON escape sequences to their corresponding characters.
    /// </summary>
    private static string UnescapeJsonString(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length)
            {
                var next = s[i + 1];
                switch (next)
                {
                    case '"': sb.Append('"'); i++; break;
                    case '\\': sb.Append('\\'); i++; break;
                    case '/': sb.Append('/'); i++; break;
                    case 'b': sb.Append('\b'); i++; break;
                    case 'f': sb.Append('\f'); i++; break;
                    case 'n': sb.Append('\n'); i++; break;
                    case 'r': sb.Append('\r'); i++; break;
                    case 't': sb.Append('\t'); i++; break;
                    case 'u':
                        if (i + 5 < s.Length)
                        {
                            var hex = s.Substring(i + 2, 4);
                            if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var codepoint))
                            {
                                sb.Append((char)codepoint);
                                i += 5;
                                break;
                            }
                        }
                        sb.Append(s[i]); // Invalid escape, keep as-is
                        break;
                    default:
                        sb.Append(s[i]); // Unknown escape, keep backslash
                        break;
                }
            }
            else
            {
                sb.Append(s[i]);
            }
        }
        return sb.ToString();
    }
}
