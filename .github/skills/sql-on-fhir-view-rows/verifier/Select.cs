namespace Ignixa.SqlOnFhirViewRowsVerifier;

/// <summary>
/// One selection structure. <paramref name="Column"/> is null for a select without columns. Otherwise the select has two
/// columns: <c>i{Column}</c> with path <c>id</c>, and <c>r{Column}</c> with path <c>%rowIndex</c>.
/// </summary>
internal sealed record Select(Iteration Iteration, int? Column, IReadOnlyList<Select> Selects, IReadOnlyList<Select> Unions);
