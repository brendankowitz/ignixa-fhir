using System.Collections.Immutable;
using Ignixa.Abstractions;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification;
using Ignixa.Specification.Extensions;

namespace Ignixa.FhirPathDateArithmeticVerifier;

/// <summary>The finite set of operands, units and amounts that the check covers.</summary>
internal static class Bound
{
    private static readonly Tier[] _precisions = [Tier.Year, Tier.Month, Tier.Day, Tier.Hour, Tier.Minute, Tier.Second, Tier.Millisecond];

    private static readonly (long Year, int Month, int Day)[] _days =
    [
        (1, 1, 1), (1900, 3, 1), (2000, 2, 29), (2023, 2, 28), (2023, 12, 31), (2024, 1, 31), (2024, 2, 29), (2024, 3, 31),
        (2100, 2, 28), (9999, 12, 31)
    ];

    // Midnight, the last millisecond of a day, and an ordinary time with a fraction.
    private static readonly long[] _times = [0, 86_399_999, 45_030_500];

    private static readonly long[] _whole =
    [
        0, 1, 2, 3, 4, 6, 7, 11, 12, 13, 23, 24, 25, 27, 28, 29, 30, 31, 32, 48, 52, 53, 59, 60, 61, 89, 90, 91, 100, 119, 120,
        121, 359, 360, 364, 365, 366, 399, 400, 500, 729, 730, 731, 999, 1000, 1001, 1439, 1440, 1441, 1500, 3599, 3600, 3601,
        59_999, 60_000, 60_001, 86_399, 86_400, 86_401
    ];

    // Thousandths: 0.5, 0.999, 1.5, 1.999, 23.9, 42.53, 59.999, 364.999.
    private static readonly long[] _fractional = [500, 999, 1500, 1999, 23_900, 42_530, 59_999, 364_999];

    public static ImmutableArray<(string Spelling, Tier Unit)> Units { get; } =
    [
        ("year", Tier.Year), ("month", Tier.Month), ("week", Tier.Week), ("day", Tier.Day), ("hour", Tier.Hour),
        ("minute", Tier.Minute), ("second", Tier.Second), ("millisecond", Tier.Millisecond)
    ];

    public static ImmutableArray<(string Spelling, Tier Unit)> OtherSpellings { get; } =
    [
        ("years", Tier.Year), ("months", Tier.Month), ("weeks", Tier.Week), ("days", Tier.Day), ("hours", Tier.Hour),
        ("minutes", Tier.Minute), ("seconds", Tier.Second), ("milliseconds", Tier.Millisecond), ("'wk'", Tier.Week),
        ("'d'", Tier.Day), ("'h'", Tier.Hour), ("'min'", Tier.Minute), ("'s'", Tier.Second), ("'ms'", Tier.Millisecond)
    ];

    public static IEnumerable<Amount> Amounts(Tier unit)
    {
        // The step size is one millisecond, so a fraction of one is outside the types.
        var fractions = unit == Tier.Millisecond ? [] : _fractional;
        long[] large = unit switch { Tier.Second => [31_536_000], Tier.Millisecond => [86_400_000], _ => [] };
        return _whole.Concat(large).Select(whole => new Amount(whole * 1000)).Concat(fractions.Select(value => new Amount(value)));
    }

    public static List<Operand> Operands()
    {
        var operands = new List<Operand>();
        foreach (var (year, month, day) in _days)
        {
            foreach (var time in _times)
            {
                var value = new Civil(year, month, day, time);
                foreach (var precision in _precisions)
                {
                    Add(operands, value, precision, atEdge: year is 1 or 9999);
                }
            }
        }

        return operands.DistinctBy(operand => (operand.Text, operand.Kind, FromResource: operand.Resource is not null)).ToList();
    }

    public static bool IsFractionAnchor(Operand operand)
        => operand is { Precision: Tier.Millisecond, Zone: "", Resource: null }
            && (operand.Kind == Kind.Time || operand.Value is { Year: 2024, Month: 2 });

    private static void Add(List<Operand> operands, Civil value, Tier precision, bool atEdge)
    {
        value = Truncate(value, precision);
        if (precision <= Tier.Day)
        {
            var text = value.Format(Kind.Date, precision);
            operands.Add(new(Kind.Date, precision, value, string.Empty, "@" + text, null, text));
            operands.Add(new(Kind.DateTime, precision, value, string.Empty, $"@{text}T", null, text));
            operands.Add(new(Kind.Date, precision, value, string.Empty, "Patient.birthDate", Patient("birthDate", text), text));
            operands.Add(new(Kind.DateTime, precision, value, string.Empty, "Patient.deceased", Patient("deceasedDateTime", text), text));
            return;
        }

        // A zone at year 1 or 9999 can put the instant outside the range in UTC, so the edges are checked without one.
        // The FHIRPath grammar here gives an hour-only literal no zone.
        string[] zones = atEdge || precision == Tier.Hour ? [""] : ["", "+00:00", "-05:00"];
        foreach (var zone in zones)
        {
            var text = value.Format(Kind.DateTime, precision) + zone;
            operands.Add(new(Kind.DateTime, precision, value, zone, "@" + text, null, text));
            if (precision >= Tier.Second && zone.Length > 0)
            {
                operands.Add(new(Kind.DateTime, precision, value, zone, "Patient.deceased", Patient("deceasedDateTime", text), text));
            }
        }

        // A time of day has no calendar date; the anchor only gives the oracle somewhere to count from.
        var clock = new Civil(5000, 1, 1, value.MillisecondOfDay);
        var clockText = clock.Format(Kind.Time, precision);
        operands.Add(new(Kind.Time, precision, clock, string.Empty, "@T" + clockText, null, clockText));
        if (precision >= Tier.Second)
        {
            var resource = Parse($$"""{"resourceType":"Observation","status":"final","code":{"text":"x"},"valueTime":"{{clockText}}"}""");
            operands.Add(new(Kind.Time, precision, clock, string.Empty, "Observation.value", resource, clockText));
        }
    }

    private static Civil Truncate(Civil value, Tier precision) => precision switch
    {
        Tier.Year => new(value.Year, 1, 1, 0),
        Tier.Month => value with { Day = 1, MillisecondOfDay = 0 },
        Tier.Day => value with { MillisecondOfDay = 0 },
        _ => value with { MillisecondOfDay = value.MillisecondOfDay - (value.MillisecondOfDay % Size(precision)) }
    };

    private static long Size(Tier precision) => precision switch
    {
        Tier.Hour => 3_600_000,
        Tier.Minute => 60_000,
        Tier.Second => 1000,
        _ => 1
    };

    public static IElement Patient(string element, string value)
        => Parse($$"""{"resourceType":"Patient","{{element}}":"{{value}}"}""");

    private static IElement Parse(string json) => ResourceJsonNode.Parse(json).ToElement(FhirVersion.R4.GetSchemaProvider());
}
