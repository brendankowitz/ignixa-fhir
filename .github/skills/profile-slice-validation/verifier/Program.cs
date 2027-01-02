using System.Collections.Concurrent;
using System.Globalization;
using Ignixa.ProfileSliceValidationVerifier;

const int ProfilesPerPackage = 60;

// Each known finding is recorded once per array length.
// Exit 0: no violation. 1: exactly the known violations. 3: anything else is wrong. Other codes: no answer.
var most = int.Parse(args[1], CultureInfo.InvariantCulture);
var known = File.ReadLines(args[0])
    .Where(line => line.StartsWith($"{most} ", StringComparison.Ordinal))
    .Select(line => line[2..].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries))
    .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);

var slicings = Bound.Slicings().ToList();
var profiles = Enum.GetValues<Form>().SelectMany(form => slicings.Select(slicing => (Form: form, Slicing: slicing))).ToList();
var wrong = new ConcurrentBag<(string Name, int Profile, int Length, int Array, bool Rejects, bool Accepts, string Text)>();
var expectedRules = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
long checks = 0, valid = 0;

Parallel.ForEach(Enumerable.Range(0, profiles.Count).Chunk(ProfilesPerPackage), package =>
{
    static string Url(int p) => $"http://example.org/StructureDefinition/sliced-{p}";
    var engine = new Engine(package.Select(p => (Url(p), profiles[p].Form, profiles[p].Slicing)));
    foreach (var p in package)
    {
        var (form, slicing) = profiles[p];
        var array = 0;
        foreach (var contacts in Bound.Arrays(slicing.OnSystem, slicing.OnPeriod, most))
        {
            var patient = Bound.Patient(contacts, Url(p));
            var expected = Oracle.Broken(slicing, contacts);
            var actual = engine.Broken(patient);
            Interlocked.Increment(ref checks);
            Interlocked.Add(ref valid, expected.Count == 0 ? 1 : 0);
            foreach (var rule in expected.Select(rule => rule.Split(' ')[0]).Distinct())
            {
                expectedRules.AddOrUpdate(rule, 1, (_, count) => count + 1);
            }

            if (!actual.SequenceEqual(expected))
            {
                wrong.Add((Finding.Match(slicing, form, contacts, actual) ?? "new", p, contacts.Count, array,
                    expected.Count == 0 && actual.Any(rule => rule != "deferred"),
                    expected.Count > 0 && actual.All(rule => rule == "deferred"),
                    $"""
                    {(form == Form.Snapshot ? "snapshot    " : "differential")} {Text(slicing)}
                            telecom      [{string.Join(", ", contacts.Select(Text))}]
                            gave         {Rules(actual)}
                            expected     {Rules(expected)}
                    """));
            }

            array++;
        }
    }
});

static string Text(object part) => part switch
{
    Slicing slicing => $"{slicing.Rules}{(slicing.Ordered ? " ordered" : "")}: {string.Join(", ", slicing.Slices.Select(Text))}",
    Slice slice => $"{slice.Name} {slice.Min}..{slice.Max?.ToString(CultureInfo.InvariantCulture) ?? "*"}",
    Contact contact => contact.System + (contact.HasPeriod ? "+period" : ""),
    _ => throw new ArgumentOutOfRangeException(nameof(part)),
};

static string Rules(List<string> rules) => rules.Count == 0 ? "valid" : string.Join("; ", rules);

var isNew = false;
var groups = wrong.GroupBy(each => each.Name).OrderBy(group => group.Key, StringComparer.Ordinal).ToList();
foreach (var group in groups)
{
    var count = string.Create(CultureInfo.InvariantCulture, $"{group.Select(each => each.Profile).Distinct().Count()} profiles {group.Count()} checks {group.Count(each => each.Rejects)} valid rejected {group.Count(each => each.Accepts)} invalid accepted");
    var before = known.GetValueOrDefault(group.Key);
    isNew |= count != before;
    var label = count == before ? "KNOWN  " : before is null ? "NEW    " : $"CHANGED (was {before})";
    Console.WriteLine($"{label} {group.Key} {count}");
    foreach (var example in new[]
    {
        group.Where(each => each.Rejects), group.Where(each => each.Accepts), group.Where(each => !each.Rejects && !each.Accepts),
    })
    {
        if (example.Any())
        {
            Console.WriteLine($"        {example.MinBy(each => (each.Length, each.Profile, each.Array)).Text}");
        }
    }
}

foreach (var name in known.Keys.Where(name => groups.All(group => group.Key != name)).Order(StringComparer.Ordinal))
{
    Console.WriteLine($"GONE    {name}");
}

Console.WriteLine($"BOUND   {slicings.Count} slicings, {profiles.Count} profiles, {checks} checks, {valid} expected valid");
Console.WriteLine($"SEEN    {string.Join(", ", expectedRules.OrderBy(rule => rule.Key, StringComparer.Ordinal).Select(rule => $"{rule.Key} {rule.Value}"))}");
Console.WriteLine(wrong.IsEmpty ? "PASS" : $"FAIL    {wrong.Count} violations");
return wrong.IsEmpty ? 0 : isNew ? 3 : 1;
