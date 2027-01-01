namespace Ignixa.SearchIncludePagingVerifier;

/// <summary>One search shape, and the FHIR meaning of its includes stated directly on a graph.</summary>
internal sealed record Query(bool Include, bool RevInclude, int Count, string? Sort, int? IncludesCount)
{
    private static readonly (bool Include, bool RevInclude)[] Directions = [(true, false), (false, true), (true, true)];
    private static readonly string?[] Sorts = [null, "date", "-date"];
    private static readonly int?[] IncludesCounts = [null, 1];

    public static IReadOnlyList<Query> EnumerateAll()
        => [.. from direction in Directions
               from count in Enumerable.Range(1, World.Size)
               from sort in Sorts
               from includesCount in IncludesCounts
               select new Query(direction.Include, direction.RevInclude, count, sort, includesCount)];

    public string QueryString(World world)
        => $"code={world.Code}"
            + (Include ? "&_include=Observation:has-member" : string.Empty)
            + (RevInclude ? "&_revinclude=Observation:has-member" : string.Empty)
            + $"&_count={Count}"
            + (Sort is null ? string.Empty : $"&_sort={Sort}")
            + (IncludesCount is null ? string.Empty : $"&_includesCount={IncludesCount}");

    /// <summary>The oracle: resources one reference away from a match on this page that are not matches on this page.</summary>
    public HashSet<string> ExpectedIncludes(World world, IReadOnlyCollection<string> matches)
    {
        var expected = new HashSet<string>();
        foreach ((int from, int to) in world.Edges)
        {
            if (Include && matches.Contains(world.Id(from)))
            {
                expected.Add(world.Id(to));
            }

            if (RevInclude && matches.Contains(world.Id(to)))
            {
                expected.Add(world.Id(from));
            }
        }

        expected.ExceptWith(matches);
        return expected;
    }
}
