namespace Ignixa.SearchSqlLoweringVerifier;

/// <summary>One indexed reference. An external edge names another server's resource with the same type and id.</summary>
internal sealed record Edge(string Parameter, string TargetType, string TargetId, bool External = false);
