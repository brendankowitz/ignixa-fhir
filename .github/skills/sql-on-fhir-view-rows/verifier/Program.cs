using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Ignixa.SqlOnFhirViewRowsVerifier;

const int ResourceSize = 3;
const int ReferenceViewSize = 4;
const int ReferenceResourceSize = 2;

var fixtureReading = new Oracle(nullRowForWholeSelect: false);
var textReading = new Oracle(nullRowForWholeSelect: true);

// --cases writes the same views on fewer resources, with the expected rows, for reference/compare.mjs.
if (args[0] == "--cases")
{
    var small = Enumerable.Range(0, ReferenceResourceSize + 1).SelectMany(Bound.Resources).ToList();
    Console.WriteLine($"[{string.Join(',', small.Select(Bound.Json))}]");
    foreach (var view in Enumerable.Range(1, ReferenceViewSize).SelectMany(Bound.Views))
    {
        var expected = small.Select(resource => fixtureReading.Rows(view, resource));
        Console.WriteLine($$"""{"view":{{Bound.Json(view)}},"expected":{{JsonSerializer.Serialize(expected)}}}""");
    }

    return 0;
}

// Each known finding is recorded once per view size.
// Exit 0: no violation. 1: exactly the known violations. 3: anything else is wrong. Other codes: no answer.
var viewSize = int.Parse(args[1], CultureInfo.InvariantCulture);
var known = File.ReadLines(args[0])
    .Where(line => line.StartsWith($"{viewSize} ", StringComparison.Ordinal))
    .Select(line => line[2..].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries))
    .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);

var resources = Enumerable.Range(0, ResourceSize + 1).SelectMany(Bound.Resources).ToList();
var views = Enumerable.Range(1, viewSize).SelectMany(Bound.Views).ToList();
var wrong = new ConcurrentBag<(string Name, int View, int Resource, bool OtherCount, string Text)>();
long checks = 0, rowsSeen = 0, readingsDiffer = 0;

using var engines = new ThreadLocal<Engine>(() => new Engine(resources));
Parallel.For(0, views.Count, v =>
{
    var engine = engines.Value!;
    var view = views[v];
    var json = Bound.Json(view);
    var node = Engine.Parse(json);
    long rowCount = 0, differ = 0;

    void Check(int? resource)
    {
        List<string> Expected(Oracle oracle, IReadOnlyList<Select> selects) => resource is { } one
            ? oracle.Rows(selects, resources[one])
            : [.. resources.SelectMany(each => oracle.Rows(selects, each)).Order(StringComparer.Ordinal)];

        var expected = Expected(fixtureReading, view);
        var actual = engine.Rows(node, resource);
        rowCount += expected.Count;
        differ += resource is not null && !expected.SequenceEqual(Expected(textReading, view)) ? 1 : 0;
        if (actual.SequenceEqual(expected))
        {
            return;
        }

        var name = Finding.Match(view, actual, selects => Expected(fixtureReading, selects))
            ?? (resource is null ? "batch" : "single");
        var on = resource is { } index ? Bound.Json(resources[index]) : "all resources in one batch";
        wrong.Add((name, v, resource ?? resources.Count, actual.Count != expected.Count && !Finding.IsError(actual),
            $"view     {json}\n        resource {on}\n        gave     {Text(actual)}\n        expected {Text(expected)}"));
    }

    for (var r = 0; r < resources.Count; r++)
    {
        Check(r);
    }

    Check(null);
    Interlocked.Add(ref checks, resources.Count + 1);
    Interlocked.Add(ref rowsSeen, rowCount);
    Interlocked.Add(ref readingsDiffer, differ);
});

static string Text(List<string> rows) => $"{rows.Count} row(s): {string.Join(" | ", rows.Take(6))}{(rows.Count > 6 ? " | ..." : "")}";

var isNew = false;
var groups = wrong.GroupBy(each => each.Name).OrderBy(group => group.Key, StringComparer.Ordinal).ToList();
foreach (var group in groups)
{
    var count = string.Create(CultureInfo.InvariantCulture, $"{group.Select(each => each.View).Distinct().Count()} views {group.Count()} checks {group.Count(each => each.OtherCount)} with another number of rows");
    var before = known.GetValueOrDefault(group.Key);
    isNew |= count != before;
    var label = count == before ? "KNOWN  " : before is null ? "NEW    " : $"CHANGED (was {before})";
    Console.WriteLine($"{label} {group.Key} {count}\n        {group.MinBy(each => (each.View, each.Resource)).Text}");
}

foreach (var name in known.Keys.Where(name => groups.All(group => group.Key != name)).Order(StringComparer.Ordinal))
{
    Console.WriteLine($"GONE    {name}");
}

Console.WriteLine($"BOUND   {views.Count} views, {resources.Count} resources, {checks} checks, {rowsSeen} expected rows");
Console.WriteLine($"NOTE    the text's own forEachOrNull rule gives other rows in {readingsDiffer} checks (SKILL.md)");
Console.WriteLine(wrong.IsEmpty ? "PASS" : $"FAIL    {wrong.Count} violations");
return wrong.IsEmpty ? 0 : isNew ? 3 : 1;
