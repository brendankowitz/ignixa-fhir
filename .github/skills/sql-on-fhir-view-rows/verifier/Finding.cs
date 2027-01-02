namespace Ignixa.SqlOnFhirViewRowsVerifier;

/// <summary>Recognises a known finding by its exact wrong answer. Any other wrong answer is new.</summary>
internal static class Finding
{
    public const string Error = "error: ";

    public static string? Match(IReadOnlyList<Select> view, List<string> actual, Func<IReadOnlyList<Select>, List<string>> rows)
    {
        if (IsError(actual))
        {
            return actual[0].StartsWith($"{Error}All SELECT expressions in unionAll must have the same columns", StringComparison.Ordinal)
                && view.Any(HasBranchesWithDifferentOwnColumns)
                ? "union-branch-with-nested-columns-rejected"
                : null;
        }

        var withoutNested = view.Select((select, index) => index > 0 && IsDropped(select) ? select with { Selects = [] } : select);
        return view.Skip(1).Any(IsDropped) && actual.SequenceEqual(rows([.. withoutNested]))
            ? "later-plain-select-drops-nested-selects"
            : null;
    }

    public static bool IsError(List<string> actual) => actual is [var only] && only.StartsWith(Error, StringComparison.Ordinal);

    private static bool IsDropped(Select select)
        => select is { Iteration: Iteration.None, Selects.Count: > 0, Unions.Count: 0 };

    private static bool HasBranchesWithDifferentOwnColumns(Select select)
        => select.Unions.Select(OwnColumn).Distinct().Count() > 1
            || select.Selects.Concat(select.Unions).Any(HasBranchesWithDifferentOwnColumns);

    /// <summary>The columns GetEffectiveColumns sees: the select's own, or those of the first innermost union branch.</summary>
    private static int? OwnColumn(Select select) => select.Unions is [var first, ..] ? OwnColumn(first) : select.Column;
}
