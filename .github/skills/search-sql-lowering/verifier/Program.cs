using System.Collections.Concurrent;
using System.Diagnostics;
using Ignixa.Search.Sql;
using Ignixa.SearchSqlLoweringVerifier;
using Microsoft.Data.SqlClient;

const int ReportedViolations = 5;
const int SqlTimeout = -2;

if (args is not [var repositoryRoot]
    || Environment.GetEnvironmentVariable("IGNIXA_LOWERING_SQL") is not { Length: > 0 } connectionString)
{
    Console.Error.WriteLine("Use run.cs, which supplies the repository root and IGNIXA_LOWERING_SQL.");
    return 2;
}

using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(30));
var clock = Stopwatch.StartNew();
IReadOnlyList<World> worlds = World.EnumerateAll();
IReadOnlyList<Query> queries = Query.EnumerateAll();
var compiler = new QueryCompiler();
await using GraphDatabase database = await GraphDatabase.CreateAsync(connectionString, repositoryRoot, worlds, compiler, cancellation.Token);
Console.WriteLine($"Loaded {worlds.Count} graphs holding {worlds.Sum(w => w.Resources.Count)} resources in {clock.Elapsed.TotalSeconds:F0}s. Checking {queries.Count} queries.");

var violations = new ConcurrentBag<Violation>();
var nodeKinds = new ConcurrentDictionary<string, int>();
var undecided = new ConcurrentBag<Query>();
var neverMatching = new ConcurrentBag<Query>();
long matches = 0;

await Parallel.ForEachAsync(
    queries,
    new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = cancellation.Token },
    async (query, cancellationToken) =>
    {
        CompiledSearch compiled;
        try
        {
            compiled = await compiler.CompileAsync(query, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            violations.Add(new Violation(query, $"    did not compile: {exception.Message}"));
            return;
        }

        foreach (string kind in compiled.Query.Ctes.Select(cte => cte.GetType().Name))
        {
            nodeKinds.AddOrUpdate(kind, 1, (_, count) => count + 1);
        }

        HashSet<long> expected = query.Expected(worlds);
        Interlocked.Add(ref matches, expected.Count);
        if (expected.Count == 0)
        {
            neverMatching.Add(query);
        }

        List<(short Type, long SurrogateId)> rows;
        try
        {
            rows = await database.RunAsync(compiled, cancellationToken);
        }
        catch (SqlException exception) when (exception.Number == SqlTimeout)
        {
            undecided.Add(query);
            return;
        }
        catch (SqlException exception) when (exception.Class is >= 11 and <= 16 && exception.Number > 0 && !IsTransient(exception.Number))
        {
            violations.Add(new Violation(query, $"    SQL Server rejected the statement: {exception.Message}\n{compiled.Sql}"));
            return;
        }

        if (Violation.Find(query, compiled, rows, expected, worlds) is { } violation)
        {
            violations.Add(violation);
        }
    });

Console.WriteLine($"Expected rows compared: {matches}. Queries no graph can match: {neverMatching.Count}.");
Console.WriteLine($"Plan nodes executed: {string.Join(", ", nodeKinds.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key} {k.Value}"))}.");

foreach (Query query in undecided)
{
    Console.WriteLine($"UNDECIDED: timed out before returning rows: {query}");
}

if (violations.IsEmpty && !undecided.IsEmpty)
{
    return 2;
}

if (violations.IsEmpty)
{
    Console.WriteLine($"PASS: every query returned exactly the expected resources, once each ({clock.Elapsed.TotalSeconds:F0}s).");
    return 0;
}

Console.WriteLine($"FAIL: {violations.Count} of {queries.Count} queries failed or returned the wrong resources ({clock.Elapsed.TotalSeconds:F0}s). Shortest first:");
foreach (Violation violation in violations.OrderBy(v => v.Query.QueryString.Length).ThenBy(v => v.Query.ToString(), StringComparer.Ordinal).Take(ReportedViolations))
{
    Console.WriteLine($"\n  {violation.Query}\n{violation.Detail}");
}

return 1;

// SQL Server was busy or unavailable, which says nothing about the statement. The numbers SqlExecutionService.IsTransient lists.
static bool IsTransient(int number) => number is 1205 or 4060 or 4221 or 615 or 926 or 10928 or 10929 or 40197 or 40501 or 40613
    or 49918 or 49919 or 49920 or 233 or 64 or 10053 or 10054 or 10060 or 258;
