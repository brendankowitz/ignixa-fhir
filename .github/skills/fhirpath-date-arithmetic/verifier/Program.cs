using System.Globalization;
using Ignixa.FhirPathDateArithmeticVerifier;

// Exit 0: no violation. 1: exactly the known violations. 3: anything else is wrong. Other codes: no answer.
var known = File.ReadLines(args[0])
    .Where(line => line.Length > 0 && line[0] != '#')
    .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
    .ToDictionary(parts => parts[0], parts => int.Parse(parts[1], CultureInfo.InvariantCulture), StringComparer.Ordinal);

var engine = new Engine(Bound.Patient("gender", "male"));
var failures = new SortedDictionary<string, (int Count, string First)>(StringComparer.Ordinal);
var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);

void Check(string part, Operand operand, string expression, HashSet<string> allowed, Func<string, string?> finding)
{
    counts[part] = counts.GetValueOrDefault(part) + 1;
    var actual = engine.Evaluate(expression, operand.Resource);
    if (allowed.Contains(actual))
    {
        return;
    }

    var name = finding(actual) ?? $"{part} {operand.Kind}({operand.Precision})";
    var where = operand.Resource is null ? string.Empty : $", where the element is {operand.Text},";
    failures[name] = failures.TryGetValue(name, out var seen)
        ? (seen.Count + 1, seen.First)
        : (1, $"{expression}{where} gave {actual}; the specification allows {string.Join(" or ", allowed)}");
}

void CheckSum(string part, Operand operand, bool add, Amount amount, string spelling, Tier unit)
    => Check(part, operand, $"{operand.Path} {(add ? '+' : '-')} {amount} {spelling}",
        Oracle.Allowed(operand, add, amount, unit), actual => Finding.Match(operand, add, amount, unit, actual));

var operands = Bound.Operands();
foreach (var operand in operands)
{
    foreach (var add in new[] { true, false })
    {
        foreach (var (spelling, unit) in Bound.Units)
        {
            foreach (var amount in Bound.Amounts(unit))
            {
                CheckSum("calendar", operand, add, amount, spelling, unit);
            }
        }

        foreach (var (spelling, unit) in Bound.OtherSpellings)
        {
            CheckSum("spelling", operand, add, new Amount(25_000), spelling, unit);
        }

        // "Attempting to perform arithmetic with ... 'a' ... or 'mo' ... will signal an error".
        var sign = add ? '+' : '-';
        foreach (var code in new[] { "'a'", "'mo'" })
        {
            Check("spelling", operand, $"{operand.Path} {sign} 1 {code}", [Oracle.Error], _ => null);
        }

        // "If either or both arguments are empty ({ }), the result is empty".
        Check("empty", operand, $"{operand.Path} {sign} {{}}", [Oracle.Empty], _ => null);
        Check("empty", operand, $"{{}} {sign} 1 {(operand.Kind == Kind.Time ? "hour" : "day")}", [Oracle.Empty], _ => null);
    }
}

// Every thousandth of a second in a minute, on values that can hold the answer exactly.
foreach (var operand in operands.Where(Bound.IsFractionAnchor))
{
    foreach (var add in new[] { true, false })
    {
        for (var thousandths = 0; thousandths < 60_000; thousandths++)
        {
            CheckSum("fraction", operand, add, new Amount(thousandths), "seconds", Tier.Second);
        }
    }
}

var isNew = false;
foreach (var (name, (count, first)) in failures)
{
    var expected = known.GetValueOrDefault(name);
    isNew |= count != expected;
    var label = count == expected ? "KNOWN  " : expected == 0 ? "NEW    " : $"CHANGED (was {expected})";
    Console.WriteLine($"{label} {name} {count}\n        {first}");
}

foreach (var name in known.Keys.Where(name => !failures.ContainsKey(name)).Order(StringComparer.Ordinal))
{
    Console.WriteLine($"GONE    {name}");
}

Console.WriteLine($"{operands.Count} operands; expressions: "
    + string.Join(", ", counts.Select(part => $"{part.Value} {part.Key}")) + $"; {counts.Values.Sum()} in all");
Console.WriteLine(failures.Count == 0 ? "PASS" : $"FAIL    {failures.Values.Sum(item => item.Count)} expressions");
return failures.Count == 0 ? 0 : isNew ? 3 : 1;
