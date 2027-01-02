namespace Ignixa.FhirPathDateArithmeticVerifier;

/// <summary>
/// The wrong answers already known at the sync commit, each described by the exact wrong answer it gives. Any other
/// wrong answer is new.
/// </summary>
internal static class Finding
{
    public static string? Match(Operand operand, bool add, Amount amount, Tier unit, string actual)
    {
        if (Oracle.IsUnsupported(operand.Kind, unit))
        {
            return null;
        }

        var literal = operand.Resource is null;
        if (literal && operand.Kind == Kind.DateTime && operand.Precision <= Tier.Day && actual == Oracle.Empty)
        {
            return "trailing-T-literal-gives-empty";
        }

        if (literal && operand.Precision == Tier.Hour && actual == Oracle.Empty)
        {
            return "hour-literal-gives-empty";
        }

        if (unit < Tier.Second)
        {
            return null;
        }

        var exact = (add ? 1 : -1) * (unit == Tier.Second ? amount.Thousandths : amount.Thousandths / 1000);
        if (operand.Precision == Tier.Second && !add && exact % 1000 != 0 && actual == Text(operand, exact))
        {
            return "part-second-subtracts-whole-second";
        }

        return operand.Precision == Tier.Millisecond && add && unit == Tier.Second && actual == Text(operand, exact - 1)
            ? "fraction-loses-millisecond"
            : null;
    }

    private static string Text(Operand operand, long milliseconds)
        => $"{operand.Kind}:{operand.Value.AddMilliseconds(milliseconds).Format(operand.Kind, operand.Precision)}{operand.Zone}";
}
