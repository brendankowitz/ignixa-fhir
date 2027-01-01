namespace Ignixa.FhirPathDateArithmeticVerifier;

/// <summary>
/// FHIRPath "Date/Time Arithmetic", written from the specification text. Each rule quotes the sentence it encodes.
/// </summary>
internal static class Oracle
{
    public const string Error = "error";
    public const string Empty = "empty";

    /// <summary>
    /// The unit table: Date takes year to day, DateTime takes all, Time takes hour to millisecond. "an unsupported unit
    /// for the type ... will end and signal an error ... This includes attempting to add date components to a Time."
    /// </summary>
    public static bool IsUnsupported(Kind kind, Tier unit)
        => (kind == Kind.Date && unit > Tier.Day) || (kind == Kind.Time && unit < Tier.Hour);

    /// <summary>Returns every answer the specification allows; more than one only where its text is not decisive.</summary>
    public static HashSet<string> Allowed(Operand operand, bool add, Amount amount, Tier unit)
    {
        if (IsUnsupported(operand.Kind, unit))
        {
            return [Error];
        }

        var sign = add ? 1 : -1;
        if (unit >= Tier.Second && operand.Precision >= Tier.Second)
        {
            // "The decimal portion of the time-valued quantity is only applied for second or millisecond precisions".
            var exact = sign * (unit == Tier.Second ? amount.Thousandths : amount.Thousandths / 1000);
            var allowed = Render(operand, operand.Value.AddMilliseconds(exact), Tier.Millisecond);
            if (operand.Precision == Tier.Second)
            {
                // Seconds and milliseconds are one precision for comparison, but the partial-value rule says
                // "(truncating any decimal fraction)". Both the exact sum and the truncated quantity are accepted.
                allowed.UnionWith(Render(operand, operand.Value.AddMilliseconds(exact / 1000 * 1000), Tier.Second));
            }

            return allowed;
        }

        // "for all other precisions, the decimal portion is ignored"; "The week ... is multiplied by 7".
        var whole = unit >= Tier.Second ? amount.Thousandths : amount.Thousandths / 1000 * 1000;
        var steps = sign * ToPrecision(whole, unit, operand.Precision, out var step);
        var result = step switch
        {
            Tier.Year => operand.Value.AddMonths(12 * steps),
            Tier.Month => operand.Value.AddMonths(steps),
            Tier.Day => operand.Value.AddDays(steps),
            Tier.Hour => operand.Value.AddMilliseconds(steps * 3_600_000),
            _ => operand.Value.AddMilliseconds(steps * 60_000)
        };

        return Render(operand, result, operand.Precision);
    }

    /// <summary>
    /// "converting the time-valued quantity to the highest precision in the partial (truncating any decimal fraction)",
    /// with the calendar factors of toQuantity: 1 year = 12 months or 365 days, 1 month = 30 days.
    /// </summary>
    private static long ToPrecision(long thousandths, Tier unit, Tier precision, out Tier step)
    {
        var (days, month, year) = (86_400_000L, 30 * 86_400_000L, 365 * 86_400_000L);
        step = unit == Tier.Week ? Tier.Day : unit;
        if (step > precision)
        {
            step = precision;
        }

        if (unit == Tier.Year)
        {
            return thousandths / 1000;
        }

        if (unit == Tier.Month)
        {
            return thousandths / 1000 / (step == Tier.Year ? 12 : 1);
        }

        var milliseconds = thousandths * unit switch
        {
            Tier.Week => 7 * days,
            Tier.Day => days,
            Tier.Hour => 3_600_000,
            Tier.Minute => 60_000,
            Tier.Second => 1000,
            _ => 1
        } / 1000;

        return milliseconds / step switch
        {
            Tier.Year => year,
            Tier.Month => month,
            Tier.Day => days,
            Tier.Hour => 3_600_000,
            _ => 60_000
        };
    }

    private static HashSet<string> Render(Operand operand, Civil result, Tier precision)
    {
        if (operand.Kind == Kind.Time || result.InRange)
        {
            return [$"{operand.Kind}:{result.Format(operand.Kind, precision)}{operand.Zone}"];
        }

        // The year row says "an error is thrown"; the Math section says overflow "will result in empty".
        return [Error, Empty];
    }
}
