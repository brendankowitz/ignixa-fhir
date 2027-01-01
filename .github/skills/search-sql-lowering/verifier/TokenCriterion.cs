namespace Ignixa.SearchSqlLoweringVerifier;

/// <summary>code=a,b or code:not=a,b. Not means no indexed code is in the list, so a resource with no code matches.</summary>
internal sealed record TokenCriterion(string Parameter, IReadOnlyList<string> Codes, bool Negated)
    : Criterion(Parameter + (Negated ? ":not" : string.Empty), string.Join(",", Codes))
{
    public override bool Holds(World world, GraphResource resource)
        => resource.Codes.Any(Codes.Contains) != Negated;
}
