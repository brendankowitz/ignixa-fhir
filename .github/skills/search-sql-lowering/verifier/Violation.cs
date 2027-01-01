using Ignixa.Search.Sql;
using Ignixa.Search.Sql.Ast;

namespace Ignixa.SearchSqlLoweringVerifier;

/// <summary>One query that did not run, or whose rows differ from the oracle on the smallest graph that shows it.</summary>
internal sealed record Violation(Query Query, string Detail)
{
    /// <summary>Returns null when the rows are exactly the expected set with no duplicates.</summary>
    public static Violation? Find(
        Query query,
        CompiledSearch compiled,
        List<(short Type, long SurrogateId)> rows,
        HashSet<long> expected,
        IReadOnlyList<World> worlds)
    {
        short type = FixedSymbolResolver.TypeId(query.ResourceType);
        var returned = rows.Where(r => r.Type == type).Select(r => r.SurrogateId).ToHashSet();
        List<long> missing = [.. expected.Where(id => !returned.Contains(id))];
        List<long> extra = [.. rows.Where(r => r.Type != type || !expected.Contains(r.SurrogateId)).Select(r => r.SurrogateId)];
        List<long> duplicated = [.. rows.GroupBy(r => r).Where(g => g.Count() > 1).Select(g => g.Key.SurrogateId)];

        World? smallest = missing.Concat(extra).Concat(duplicated).Select(id => worlds[World.NumberOf(id)]).MinBy(w => w.Weight);
        if (smallest is null)
        {
            return null;
        }

        string InSmallest(IEnumerable<long> ids)
            => string.Join(", ", ids.Where(id => World.NumberOf(id) == smallest.Number).Order());

        return new Violation(
            query,
            $"    across all graphs: {missing.Count} missing, {extra.Count} extra, {duplicated.Count} duplicated. Smallest graph:\n" +
            $"{smallest.Describe()}\n" +
            $"    must return [{InSmallest(expected)}], returned [{InSmallest(rows.Select(r => r.SurrogateId))}]\n" +
            $"    plan:\n      {compiled.Query.Explain().Replace("\n", "\n      ", StringComparison.Ordinal)}");
    }
}
