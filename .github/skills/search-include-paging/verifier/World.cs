namespace Ignixa.SearchIncludePagingVerifier;

/// <summary>Three Observations: which has-member references exist between them, and which of them have a date.</summary>
internal sealed record World(int Number, int EdgeMask, int DateMask)
{
    public const int Size = 3;

    // Each resource's day of the month, so date order differs from surrogate id order.
    private static readonly int[] Days = [2, 3, 1];

    private static readonly (int From, int To)[] PossibleEdges = [(0, 1), (0, 2), (1, 0), (1, 2), (2, 0), (2, 1)];

    /// <summary>The token that restricts a search to this graph, since all graphs share one database.</summary>
    public string Code => $"g{Number}";

    public IEnumerable<(int From, int To)> Edges => PossibleEdges.Where((_, i) => (EdgeMask & (1 << i)) != 0);

    public int Weight => int.PopCount(EdgeMask) * 10 + int.PopCount(DateMask);

    public static IReadOnlyList<World> EnumerateAll()
        => [.. from edges in Enumerable.Range(0, 1 << 6)
               from dates in Enumerable.Range(0, 1 << Size)
               select new World((edges << Size) + dates, edges, dates)];

    public static long SurrogateId(int world, int resource) => ((long)world * 10) + resource + 1;

    public string Id(int resource) => $"{Code}-{(char)('a' + resource)}";

    public int? Day(int resource) => (DateMask & (1 << resource)) != 0 ? Days[resource] : null;

    public string Describe()
    {
        string edges = string.Join(", ", Edges.Select(e => $"{Id(e.From)} has-member {Id(e.To)}"));
        string dates = string.Join(", ", Enumerable.Range(0, Size).Where(i => Day(i) is not null).Select(i => $"{Id(i)}=2024-01-0{Day(i)}"));
        return $"Observations {string.Join(", ", Enumerable.Range(0, Size).Select(Id))}; {(edges.Length > 0 ? edges : "no references")}; dates: {(dates.Length > 0 ? dates : "none")}";
    }
}
