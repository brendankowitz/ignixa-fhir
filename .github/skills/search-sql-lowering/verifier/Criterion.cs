namespace Ignixa.SearchSqlLoweringVerifier;

/// <summary>
/// One query-string criterion with its FHIR meaning. <see cref="Holds"/> is the independent oracle: it evaluates
/// the graph directly and never looks at the compiler's expressions, plan or SQL.
/// </summary>
internal abstract record Criterion(string Key, string Value)
{
    public abstract bool Holds(World world, GraphResource resource);
}
