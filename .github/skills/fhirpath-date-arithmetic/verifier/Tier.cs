namespace Ignixa.FhirPathDateArithmeticVerifier;

/// <summary>The components of a temporal value, coarsest first. Week exists only as a quantity unit.</summary>
internal enum Tier
{
    Year,
    Month,
    Week,
    Day,
    Hour,
    Minute,
    Second,
    Millisecond
}
