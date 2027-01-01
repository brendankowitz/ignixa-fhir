using System.Collections.Concurrent;
using System.Diagnostics;
using Ignixa.SearchIncludePagingVerifier;

if (args is not [var repositoryRoot, .. var options]
    || options.Except(["--sql", "--first"]).Any()
    || Environment.GetEnvironmentVariable("IGNIXA_PAGING_SQL") is not { Length: > 0 } connectionString)
{
    Console.Error.WriteLine("Usage: run.sh [--first] [--sql]. run.sh supplies the repository root and IGNIXA_PAGING_SQL.");
    return 2;
}

using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(30));
var clock = Stopwatch.StartNew();
IReadOnlyList<World> worlds = World.EnumerateAll();
IReadOnlyList<Query> queries = Query.EnumerateAll();

await using GraphDatabase database = await GraphDatabase.CreateAsync(connectionString, repositoryRoot, cancellation.Token);
var sql = new DirectSqlExecution(database.ConnectionString);
using var client = new SearchClient(sql);
await database.LoadAsync(worlds, client.ParameterUrl, cancellation.Token);
await client.PreloadAsync(cancellation.Token);
Console.WriteLine($"Loaded {worlds.Count} graphs in {clock.Elapsed.TotalSeconds:F0}s. Checking {queries.Count} queries.");

// Dates cannot change the answer to an unsorted search, so those run only on the graphs without dates.
List<(Query Query, World World)> searches = [.. from query in queries from world in worlds where query.Sort is not null || world.DateMask == 0 select (query, world)];
var checker = new Checker(client);
var violations = new ConcurrentBag<Violation>();
await Parallel.ForEachAsync(
    searches,
    new ParallelOptions { MaxDegreeOfParallelism = 12, CancellationToken = cancellation.Token },
    async (search, cancellationToken) =>
    {
        if (options.Contains("--first") && !violations.IsEmpty)
        {
            return;
        }

        foreach (Violation violation in await checker.CheckAsync(search.World, search.Query, trace: null, cancellationToken))
        {
            violations.Add(violation);
        }
    });

Console.WriteLine($"{searches.Count} searches, {checker.Bundles} bundles read, {checker.ExpectedIncludes} includes expected ({clock.Elapsed.TotalSeconds:F0}s).");
if (violations.IsEmpty)
{
    Console.WriteLine("PASS: every page held exactly its own matches and their includes.");
    return 0;
}

int failed = violations.Select(v => (v.World, v.Query)).Distinct().Count();
Console.WriteLine($"FAIL: {failed} of {searches.Count} searches{(options.Contains("--first") ? ", stopped at the first" : string.Empty)}. Smallest example of each kind:");
foreach (IGrouping<ViolationKind, Violation> kind in violations.GroupBy(v => v.Kind).OrderBy(g => g.Key))
{
    foreach (IGrouping<bool, Violation> group in kind.GroupBy(v => v.Query.Sort is not null).OrderBy(g => g.Key))
    {
        Violation smallest = group.OrderBy(v => v.World.Weight).ThenBy(v => v.Query.QueryString(v.World).Length).ThenBy(v => v.World.Number).First();
        Console.WriteLine($"\n  {kind.Key}, {(group.Key ? "with _sort" : "without _sort")}: {group.Count()} violations. {smallest.Detail}");
        Console.WriteLine($"    {smallest.World.Describe()}");
        sql.Trace = options.Contains("--sql") ? Console.WriteLine : null;
        await checker.CheckAsync(smallest.World, smallest.Query, line => Console.WriteLine($"    {line}"), cancellation.Token);
        sql.Trace = null;
    }
}

return 1;
