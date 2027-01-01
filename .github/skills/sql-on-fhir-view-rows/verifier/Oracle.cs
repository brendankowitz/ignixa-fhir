namespace Ignixa.SqlOnFhirViewRowsVerifier;

/// <summary>
/// The rows a view must give, from "Processing Algorithm" in the SQL on FHIR v2 notes (commit and quotes in SKILL.md).
/// It works on <see cref="Select"/> and <see cref="Element"/> only: no JSON, no FHIRPath, no Ignixa code.
/// </summary>
/// <param name="nullRowForWholeSelect">
/// How forEachOrNull treats an empty collection. False: run the select once on an absent element, as the conformance
/// fixtures and the reference implementation do. True: one row with every column null, as step 3 of the text says.
/// </param>
internal sealed class Oracle(bool nullRowForWholeSelect)
{
    /// <summary>Each row as sorted <c>name=value</c> pairs, sorted: a multiset, because row order is not guaranteed.</summary>
    public List<string> Rows(IReadOnlyList<Select> view, Element resource)
        => Canonical(Product(view.Select(select => Process(select, resource, 0))));

    public static List<string> Canonical(IEnumerable<IEnumerable<(string Name, string Value)>> rows)
        => [.. rows.Select(row => string.Join(' ', row.Select(cell => $"{cell.Name}={cell.Value}").Order(StringComparer.Ordinal)))
            .Order(StringComparer.Ordinal)];

    private List<List<(string Name, string Value)>> Process(Select select, Element? node, int rowIndex)
    {
        List<(Element? Element, int Index)> foci = select.Iteration switch
        {
            Iteration.None => [(node, rowIndex)],
            Iteration.ForEachItem or Iteration.ForEachOrNullItem => Indexed(node?.Items ?? []),
            Iteration.ForEachCode or Iteration.ForEachOrNullCode => Indexed(node?.Codes ?? []),
            _ => Indexed(Descendants(node)),
        };

        if (foci.Count == 0 && select.Iteration is (Iteration.ForEachOrNullItem or Iteration.ForEachOrNullCode))
        {
            if (nullRowForWholeSelect)
            {
                return [[.. Columns(select).SelectMany(column => Cells(column, null, 0))]];
            }

            foci = [(null, 0)];
        }

        var rows = new List<List<(string Name, string Value)>>();
        foreach (var (focus, index) in foci)
        {
            var parts = new List<List<List<(string Name, string Value)>>>();
            if (select.Column is { } column)
            {
                parts.Add([Cells(column, focus, index)]);
            }

            parts.AddRange(select.Selects.Select(child => Process(child, focus, index)));
            if (select.Unions.Count > 0)
            {
                parts.Add([.. select.Unions.SelectMany(branch => Process(branch, focus, index))]);
            }

            rows.AddRange(Product(parts));
        }

        return rows;
    }

    private static List<List<(string Name, string Value)>> Product(IEnumerable<List<List<(string Name, string Value)>>> parts)
    {
        List<List<(string Name, string Value)>> rows = [[]];
        foreach (var part in parts)
        {
            rows = [.. from row in rows from partial in part select row.Concat(partial).ToList()];
        }

        return rows;
    }

    private static List<(string Name, string Value)> Cells(int column, Element? focus, int rowIndex)
        => [($"i{column}", focus?.Id ?? "null"), ($"r{column}", $"{rowIndex}")];

    private static List<(Element? Element, int Index)> Indexed(IEnumerable<Element> elements)
        => [.. elements.Select((element, index) => ((Element?)element, index))];

    private static IEnumerable<Element> Descendants(Element? node)
        => (node?.Items ?? []).SelectMany(item => Descendants(item).Prepend(item));

    private static IEnumerable<int> Columns(Select select)
        => (select.Column is { } column ? new[] { column } : [])
            .Concat(select.Selects.SelectMany(Columns))
            .Concat(select.Unions.Take(1).SelectMany(Columns));
}
