using System.Globalization;

namespace Ignixa.FhirPathDateArithmeticVerifier;

/// <summary>A quantity's number, held as whole thousandths so that the oracle never rounds.</summary>
internal readonly record struct Amount(long Thousandths)
{
    public override string ToString()
        => Thousandths % 1000 == 0
            ? (Thousandths / 1000).ToString(CultureInfo.InvariantCulture)
            : (Thousandths / 1000m).ToString("0.###", CultureInfo.InvariantCulture);
}
