namespace Ignixa.SqlOnFhirViewRowsVerifier;

/// <summary>A Questionnaire, one of its items, or a Coding. A Coding has no children.</summary>
internal sealed record Element(string Id, IReadOnlyList<Element> Codes, IReadOnlyList<Element> Items);
