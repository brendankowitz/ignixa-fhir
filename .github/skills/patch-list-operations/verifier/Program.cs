using System.Collections.Immutable;
using System.Diagnostics;
using Ignixa.Abstractions;
using Ignixa.PatchListOperationsVerifier;

// Exit codes: 0 nothing found, 1 exactly the known findings, 2 did not run, 3 something new or changed.
if (args is ["--probe"])
{
    await Probe();
    return 0;
}

SelfTest.CheckOracle();
var clock = Stopwatch.StartNew();
var report = new List<string>();
foreach (var (version, field) in new[] { (FhirVersion.R4, Field.Telecom), (FhirVersion.R4, Field.Given), (FhirVersion.R5, Field.Telecom) })
{
    var search = new Search(new Server(version), field);
    await search.RunAsync();
    Console.WriteLine($"{version} {field.Path}: {search.Patches} patches, {search.Correct} correct, {clock.Elapsed.TotalSeconds:F0} s so far");
    report.Add($"{version} {field.Path}: {search.Patches} patches, {search.Correct} correct");
    report.AddRange(search.Findings.OrderBy(finding => finding.Key, StringComparer.Ordinal)
        .Select(finding => $"{version} {field.Path} | {finding.Key} | {finding.Value.Count} times | {finding.Value.Shortest}"));
}

var known = File.ReadAllLines(args[0]).Where(line => line.Length > 0 && line[0] != '#').ToList();
if (args is [_, "--accept"])
{
    var header = File.ReadAllLines(args[0]).TakeWhile(line => line.StartsWith('#'));
    File.WriteAllLines(args[0], [.. header, .. report]);
    Console.WriteLine("known-findings.txt rewritten.");
    return 0;
}

foreach (var line in report)
{
    Console.WriteLine($"{(known.Contains(line) ? "  known  " : "  NEW    ")}{line}");
}

foreach (var line in known.Except(report))
{
    Console.WriteLine($"  GONE   {line}");
}

if (!report.Any(line => line.Contains(" | ", StringComparison.Ordinal)))
{
    Console.WriteLine("PASS: every patch in the bound gave the specified list.");
    return 0;
}

var same = report.SequenceEqual(known);
Console.WriteLine(same ? "KNOWN FINDINGS ONLY." : "CHANGED: see the NEW and GONE lines.");
return same ? 1 : 3;

static async Task Probe()
{
    var server = new Server(FhirVersion.R4);
    Item[] abc = [new("A"), new("B"), new("C")];
    foreach (var field in new[] { Field.Telecom, Field.Given })
    {
        foreach (var operation in new Operation[]
                 {
                     new(Kind.Add, Value: "X"), new(Kind.Insert, 1, Value: "X"), new(Kind.Insert, 3, Value: "X"),
                     new(Kind.Insert, 4, Value: "X"), new(Kind.Delete, 1), new(Kind.Delete, 3), new(Kind.Replace, 1, Value: "X"),
                     new(Kind.Replace, 3, Value: "X"), new(Kind.Move, 0, 2), new(Kind.MovePathToList), new(Kind.MovePathToIndex, 0, 1),
                     new(Kind.MovePathToIndex, 0, 2)
                 })
        {
            await Show(field, [.. abc], operation);
        }

        await Show(field, [new("A")], new Operation(Kind.Delete));
        await Show(field, [], new Operation(Kind.Insert, Value: "X"));
        await Show(field, [], new Operation(Kind.Add, Value: "X"));
        await Show(field, [], new Operation(Kind.Delete));
    }

    foreach (var operation in new Operation[] { new(Kind.Insert, Value: "X"), new(Kind.Delete), new(Kind.Delete, 1), new(Kind.Replace, 1, Value: "X"), new(Kind.MovePathToList, 1) })
    {
        await Show(Field.Given, [new("A"), new("B", "eB"), new("C")], operation);
    }

    async Task Show(Field field, ImmutableList<Item> start, Operation operation)
    {
        var (saved, refusal) = await server.PatchAsync(field.Patient(start), [field.Parameter(operation)]);
        Console.WriteLine($"{field.Name} [{string.Join(",", start)}] {operation} -> {saved?.ToJsonString()} {refusal?.GetType().Name} {refusal?.Message}");
    }
}
