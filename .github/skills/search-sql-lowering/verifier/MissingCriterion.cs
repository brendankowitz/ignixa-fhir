namespace Ignixa.SearchSqlLoweringVerifier;

/// <summary>:missing on the token parameter, or on a reference parameter, where a dangling or external reference is present.</summary>
internal sealed record MissingCriterion(string Parameter, bool IsReference, bool Missing)
    : Criterion(Parameter + ":missing", Missing ? "true" : "false")
{
    public override bool Holds(World world, GraphResource resource)
    {
        bool present = IsReference
            ? resource.Edges.Any(e => e.Parameter == Parameter)
            : resource.Codes.Count > 0;
        return present != Missing;
    }
}
