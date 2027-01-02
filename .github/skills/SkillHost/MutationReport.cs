namespace Ignixa.Skills;

/// <summary>What <see cref="Mutations"/> prints from the check's output after each patch.</summary>
/// <param name="After">The lines printed after each line matching the mutation's pattern, or null to print none of those lines.</param>
/// <param name="Summary">A pattern for other lines to print, or null.</param>
/// <param name="FirstMatchOnly">Whether to print only the first line matching the mutation's pattern.</param>
public sealed record MutationReport(int? After, string? Summary, bool FirstMatchOnly = false);
