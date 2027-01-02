namespace Ignixa.SearchIncludePagingVerifier;

internal sealed record Violation(ViolationKind Kind, World World, Query Query, string Detail);
