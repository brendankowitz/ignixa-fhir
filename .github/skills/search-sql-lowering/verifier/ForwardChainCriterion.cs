namespace Ignixa.SearchSqlLoweringVerifier;

/// <summary>subject:Patient.X -- some reachable target satisfies X. A negation inside X applies to that target.</summary>
internal sealed record ForwardChainCriterion(string Reference, string TargetType, Criterion Inner)
    : Criterion($"{Reference}:{TargetType}.{Inner.Key}", Inner.Value)
{
    public override bool Holds(World world, GraphResource resource)
        => resource.Edges.Any(e =>
            e.Parameter == Reference
            && e.TargetType == TargetType
            && world.Follow(e) is { } target
            && Inner.Holds(world, target));
}
