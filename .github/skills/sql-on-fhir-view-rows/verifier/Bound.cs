using System.Text.Json.Nodes;

namespace Ignixa.SqlOnFhirViewRowsVerifier;

/// <summary>Every view and every resource in the bound, smallest first.</summary>
internal static class Bound
{
    private static readonly Select[] _none = [];

    /// <summary>Every list of top-level selects holding <paramref name="size"/> selection structures in total.</summary>
    public static IEnumerable<IReadOnlyList<Select>> Views(int size)
    {
        var forests = new List<List<IReadOnlyList<Select>>> { new() { _none } };
        var trees = new List<List<Select>> { new() };
        for (var n = 1; n <= size; n++)
        {
            trees.Add(Trees(n, forests).ToList());
            forests.Add([.. Enumerable.Range(1, n).SelectMany(first =>
                trees[first].SelectMany(head => forests[n - first].Select(IReadOnlyList<Select> (rest) => [head, .. rest])))]);
        }

        foreach (var forest in forests[size])
        {
            var next = 0;
            var named = forest.Select(select => Name(select, ref next)).ToList();
            if (named.All(select => select is not null))
            {
                yield return named!;
            }
        }
    }

    /// <summary>Every Questionnaire holding <paramref name="size"/> items and codes in total.</summary>
    public static IEnumerable<Element> Resources(int size)
        => Descendants(size).Select((element, index) => Identify(element, $"q{size}-{index}"));

    public static string Json(IReadOnlyList<Select> view)
        => new JsonObject { ["resource"] = "Questionnaire", ["status"] = "active", ["select"] = Json(view, Json) }.ToJsonString();

    public static string Json(Element questionnaire)
    {
        var json = Json(questionnaire, item: false);
        json.Insert(0, "resourceType", "Questionnaire");
        json["status"] = "active";
        return json.ToJsonString();
    }

    private static IEnumerable<Select> Trees(int size, List<List<IReadOnlyList<Select>>> forests)
        => from iteration in Enum.GetValues<Iteration>()
           from inSelects in Enumerable.Range(0, size)
           from selects in forests[inSelects]
           from unions in forests[size - 1 - inSelects]
           from column in size == 1 ? new int?[] { 0 } : [0, null]
           select new Select(iteration, column, selects, unions);

    /// <summary>
    /// Gives each column pair a number, so names are unique, and equal and in the same order in the branches of a
    /// unionAll. Null when the branches have different numbers of columns, which the specification does not allow.
    /// </summary>
    private static Select? Name(Select select, ref int next)
    {
        int? column = select.Column is null ? null : next++;
        var selects = new List<Select>();
        foreach (var child in select.Selects)
        {
            if (Name(child, ref next) is not { } named)
            {
                return null;
            }

            selects.Add(named);
        }

        var first = next;
        var unions = new List<Select>();
        foreach (var branch in select.Unions)
        {
            var end = first;
            if (Name(branch, ref end) is not { } named || (unions.Count > 0 && end != next))
            {
                return null;
            }

            next = end;
            unions.Add(named);
        }

        return select with { Column = column, Selects = selects, Unions = unions };
    }

    private static IEnumerable<Element> Descendants(int size)
        => from codes in Enumerable.Range(0, size + 1)
           from items in ItemLists(size - codes)
           select new Element(string.Empty, [.. Enumerable.Repeat(new Element(string.Empty, [], []), codes)], items);

    private static IEnumerable<IReadOnlyList<Element>> ItemLists(int size)
        => size == 0
            ? [[]]
            : from first in Enumerable.Range(1, size)
              from head in Descendants(first - 1)
              from rest in ItemLists(size - first)
              select (IReadOnlyList<Element>)[head, .. rest];

    private static Element Identify(Element element, string id) => new(
        id,
        [.. element.Codes.Select((code, index) => Identify(code, $"{id}.c{index}"))],
        [.. element.Items.Select((item, index) => Identify(item, $"{id}.i{index}"))]);

    private static JsonArray Json<T>(IEnumerable<T> values, Func<T, JsonNode> json) => new([.. values.Select(json)]);

    private static JsonObject Json(Select select)
    {
        var json = new JsonObject();
        switch (select.Iteration)
        {
            case Iteration.ForEachItem: json["forEach"] = "item"; break;
            case Iteration.ForEachCode: json["forEach"] = "code"; break;
            case Iteration.ForEachOrNullItem: json["forEachOrNull"] = "item"; break;
            case Iteration.ForEachOrNullCode: json["forEachOrNull"] = "code"; break;
            case Iteration.RepeatItem: json["repeat"] = new JsonArray("item"); break;
        }

        if (select.Column is { } column)
        {
            json["column"] = new JsonArray(
                new JsonObject { ["name"] = $"i{column}", ["path"] = "id" },
                new JsonObject { ["name"] = $"r{column}", ["path"] = "%rowIndex" });
        }

        if (select.Selects.Count > 0)
        {
            json["select"] = Json(select.Selects, Json);
        }

        if (select.Unions.Count > 0)
        {
            json["unionAll"] = Json(select.Unions, Json);
        }

        return json;
    }

    private static JsonObject Json(Element element, bool item)
    {
        var json = new JsonObject { ["id"] = element.Id };
        if (item)
        {
            json["linkId"] = element.Id;
            json["type"] = "group";
        }

        if (element.Codes.Count > 0)
        {
            json["code"] = Json(element.Codes, code => new JsonObject { ["id"] = code.Id });
        }

        if (element.Items.Count > 0)
        {
            json["item"] = Json(element.Items, child => Json(child, item: true));
        }

        return json;
    }
}
