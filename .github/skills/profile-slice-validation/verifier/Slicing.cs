namespace Ignixa.ProfileSliceValidationVerifier;

/// <summary>A slicing of <c>Patient.telecom</c>. <paramref name="Rules"/> is <c>open</c>, <c>closed</c> or <c>openAtEnd</c>.</summary>
internal sealed record Slicing(string Rules, bool Ordered, IReadOnlyList<Slice> Slices)
{
    public bool OnSystem => Slices[0].System is not null;

    public bool OnPeriod => Slices[0].HasPeriod is not null;
}
