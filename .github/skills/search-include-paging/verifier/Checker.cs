using Microsoft.Data.SqlClient;

namespace Ignixa.SearchIncludePagingVerifier;

/// <summary>Walks one search the way a client does and compares every page with the oracle.</summary>
internal sealed class Checker(SearchClient client)
{
    private const int SqlTimeout = -2;
    private const int MaxLinks = World.Size + 2;

    private long _bundles;
    private long _includes;

    public long Bundles => _bundles;

    public long ExpectedIncludes => _includes;

    public async Task<List<Violation>> CheckAsync(World world, Query query, Action<string>? trace, CancellationToken cancellationToken)
    {
        var violations = new List<Violation>();
        void Report(ViolationKind kind, string detail) => violations.Add(new Violation(kind, world, query, detail));

        var pages = new List<(List<string> Matches, List<string> Includes)>();
        try
        {
            string? url = $"{SearchClient.BaseUrl}/Observation?{query.QueryString(world)}";
            while (url is not null)
            {
                if (pages.Count == MaxLinks)
                {
                    Report(ViolationKind.EndlessLinks, "next");
                    return violations;
                }

                BundlePage page = await GetAsync(url, trace, cancellationToken);
                List<string> matches = [.. page.Entries.Where(e => e.Mode == "match").Select(e => e.Id)];
                List<string> includes = [.. page.Entries.Where(e => e.Mode == "include").Select(e => e.Id)];
                if (matches.Count + includes.Count != page.Entries.Count)
                {
                    Report(ViolationKind.WrongIncludesPage, $"unexpected search.mode on page {pages.Count + 1}: {page}");
                }

                if (includes.Count > (query.IncludesCount ?? int.MaxValue))
                {
                    Report(ViolationKind.WrongIncludesPage, $"page {pages.Count + 1} holds {includes.Count} includes");
                }

                int followed = 0;
                for (string? related = page.Related; related is not null;)
                {
                    if (followed++ == MaxLinks)
                    {
                        Report(ViolationKind.EndlessLinks, "related");
                        return violations;
                    }

                    BundlePage more = await GetAsync(related, trace, cancellationToken);
                    if (more.Entries.Any(e => e.Mode != "include") || more.Entries.Count > (query.IncludesCount ?? int.MaxValue))
                    {
                        Report(ViolationKind.WrongIncludesPage, $"$includes for page {pages.Count + 1}: {more}");
                    }

                    includes.AddRange(more.Entries.Select(e => e.Id));
                    related = more.Related;
                }

                pages.Add((matches, includes));
                url = page.Next;
            }
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or SqlException { Class: > 16 }) && !IsUnavailable(exception))
        {
            Report(ViolationKind.Failed, exception.Message);
            return violations;
        }

        Compare(world, query, pages, Report);
        return violations;
    }

    // No connection, or SQL Server timed out, was busy or could not be reached, so the search says nothing about paging.
    // The numbers are those SqlExecutionService.IsTransient lists. The product may wrap the exception.
    private static bool IsUnavailable(Exception exception) => exception is DatabaseUnavailableException or SqlException
    {
        Number: SqlTimeout or 1205 or 4060 or 4221 or 615 or 926 or 10928 or 10929 or 40197 or 40501 or 40613
            or 49918 or 49919 or 49920 or 233 or 64 or 10053 or 10054 or 10060 or 258
    } || exception.InnerException is { } inner && IsUnavailable(inner);

    private void Compare(World world, Query query, List<(List<string> Matches, List<string> Includes)> pages, Action<ViolationKind, string> report)
    {
        IEnumerable<string> all = Enumerable.Range(0, World.Size).Select(world.Id);
        IEnumerable<int> sizes = Enumerable.Range(0, World.Size).Chunk(query.Count).Select(c => c.Length);
        if (!pages.SelectMany(p => p.Matches).Order().SequenceEqual(all) || !pages.Select(p => p.Matches.Count).SequenceEqual(sizes))
        {
            report(ViolationKind.WrongMatches, string.Join(" | ", pages.Select(p => string.Join(", ", p.Matches))));
        }

        for (int i = 0; i < pages.Count; i++)
        {
            (List<string> matches, List<string> includes) = pages[i];
            HashSet<string> expected = query.ExpectedIncludes(world, matches);
            Interlocked.Add(ref _includes, expected.Count);

            string? nextMatch = i + 1 < pages.Count ? pages[i + 1].Matches.FirstOrDefault() : null;
            foreach (string id in expected.Except(includes))
            {
                report(id == nextMatch ? ViolationKind.MissingIncludeIsNextMatch : ViolationKind.MissingInclude, $"page {i + 1} lacks {id}");
            }

            foreach (string id in includes.Except(expected))
            {
                report(ViolationKind.UnexpectedInclude, $"page {i + 1} has {id}");
            }

            foreach (IGrouping<string, string> group in includes.GroupBy(id => id).Where(g => g.Count() > 1))
            {
                report(ViolationKind.DuplicateInclude, $"page {i + 1} has {group.Key} {group.Count()} times");
            }
        }
    }

    private async Task<BundlePage> GetAsync(string url, Action<string>? trace, CancellationToken cancellationToken)
    {
        BundlePage page = await client.GetAsync(url, cancellationToken);
        Interlocked.Increment(ref _bundles);
        trace?.Invoke($"GET {Uri.UnescapeDataString(url[SearchClient.BaseUrl.Length..])}\n      {page}");
        return page;
    }
}
