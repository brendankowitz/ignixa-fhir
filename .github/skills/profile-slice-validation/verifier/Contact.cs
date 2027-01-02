namespace Ignixa.ProfileSliceValidationVerifier;

/// <summary>One <c>Patient.telecom</c> item: its <c>system</c>, and whether it has a <c>period</c>.</summary>
internal sealed record Contact(string System, bool HasPeriod);
