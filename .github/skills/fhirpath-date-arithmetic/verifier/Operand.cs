using Ignixa.Abstractions;

namespace Ignixa.FhirPathDateArithmeticVerifier;

/// <summary>
/// A temporal value and one way to reach it: as an @-literal, or as an element of a parsed R4 resource.
/// </summary>
internal sealed record Operand(Kind Kind, Tier Precision, Civil Value, string Zone, string Path, IElement? Resource, string Text);
