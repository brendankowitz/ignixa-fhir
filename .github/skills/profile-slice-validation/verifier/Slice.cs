namespace Ignixa.ProfileSliceValidationVerifier;

/// <summary>
/// One slice of <c>Patient.telecom</c>. A null <paramref name="System"/> or <paramref name="HasPeriod"/> means that the
/// slicing has no such discriminator. A null <paramref name="Max"/> is <c>*</c>.
/// </summary>
internal sealed record Slice(string? System, bool? HasPeriod, int Min, int? Max)
{
    public string Name => string.Join('-', new[]
    {
        System,
        HasPeriod switch { true => "with-period", false => "without-period", null => null },
    }.OfType<string>());
}
