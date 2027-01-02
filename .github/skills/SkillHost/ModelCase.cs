namespace Ignixa.Skills;

/// <summary>One TLC run: the invariant checked under these constants, and whether it must hold or be violated.</summary>
public sealed record ModelCase(string Name, string Expected, string Invariant, IReadOnlyList<(string Name, string Value)> Constants);
