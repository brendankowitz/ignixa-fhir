namespace Ignixa.SearchSqlLoweringVerifier;

/// <summary>_has:Observation:subject:X -- some current source that references this resource satisfies X.</summary>
internal sealed record ReverseChainCriterion(string SourceType, string Reference, Criterion Inner)
    : Criterion($"_has:{SourceType}:{Reference}:{Inner.Key}", Inner.Value)
{
    public override bool Holds(World world, GraphResource resource)
        => world.Resources.Any(source =>
            !source.Deleted
            && source.Type == SourceType
            && source.Edges.Any(e => e.Parameter == Reference && ReferenceEquals(world.Follow(e), resource))
            && Inner.Holds(world, source));
}
