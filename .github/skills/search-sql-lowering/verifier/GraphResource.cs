namespace Ignixa.SearchSqlLoweringVerifier;

/// <summary>The current version of one resource. A deleted one keeps its row but, like MergeResources, no index rows.</summary>
internal sealed record GraphResource(
    long SurrogateId,
    string Type,
    string Id,
    bool Deleted,
    IReadOnlyList<string> Codes,
    IReadOnlyList<Edge> Edges);
