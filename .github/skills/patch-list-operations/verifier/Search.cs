using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Ignixa.Application.Features.Resource;
using Ignixa.Serialization.Abstractions;
using Ignixa.Validation;

namespace Ignixa.PatchListOperationsVerifier;

/// <summary>
/// Sends every sequence in the bound as one PATCH, shortest first. A sequence is made longer only while the server and
/// the oracle still agree on the list, so each finding is caused by the last operation shown.
/// </summary>
internal sealed partial class Search(Server server, Field field)
{
    private sealed record Node(ImmutableList<Item> Start, ImmutableList<Operation> Operations, ImmutableList<Item> List);

    internal int Patches { get; private set; }

    internal int Correct { get; private set; }

    internal Dictionary<string, (int Count, string Shortest)> Findings { get; } = [];

    internal async Task RunAsync()
    {
        var level = Bound.Starts(field).Select(start => new Node(start, [], start)).ToList();
        for (var step = 0; step < Bound.Steps; step++)
        {
            var next = new List<Node>();
            foreach (var node in level)
            {
                foreach (var operation in Bound.Operations(node.List.Count, step))
                {
                    if (await CheckAsync(node, operation) is { } list)
                    {
                        next.Add(new Node(node.Start, node.Operations.Add(operation), list));
                    }
                }
            }

            level = next;
        }
    }

    /// <summary>Returns the list to continue from, or null when the patch ended here.</summary>
    private async Task<ImmutableList<Item>?> CheckAsync(Node node, Operation operation)
    {
        var operations = node.Operations.Add(operation);
        var allowed = Oracle.Allowed(node.List, operation);
        var (saved, refusal) = await server.PatchAsync(field.Patient(node.Start), operations.Select(field.Parameter));
        Patches++;

        if (refusal != null)
        {
            var problem = saved != null ? "refused, but something was saved"
                : refusal is not FhirException ? $"server error: {Shape(refusal)}"
                : allowed.Contains(null) ? null
                : $"refused: {Shape(refusal)}";
            if (problem == null)
            {
                Correct++;
                return null;
            }

            Report(problem);

            // The list was emptied as specified and only the save was refused, so a longer sequence is still meaningful.
            return allowed[0] is { Count: 0 } emptied && operation.Index < node.List.Count ? emptied : null;
        }

        if (saved == null)
        {
            Report("answered success, but nothing was saved");
            return null;
        }

        var (list, emptyArray) = field.Read(saved);
        if (list != null && allowed.Any(outcome => outcome != null && outcome.SequenceEqual(list)))
        {
            if (emptyArray)
            {
                Report("saved an empty array");
            }
            else
            {
                Correct++;
            }

            return list;
        }

        Report(Describe(list, node.List, operation, allowed), list == null ? saved.ToJsonString() : Show(list));
        return null;

        void Report(string problem, string? got = null)
        {
            var key = $"{operation.Kind}: {problem}";
            var expected = string.Join(" or ", allowed.Select(outcome => outcome == null ? "refused" : Show(outcome)).Distinct());
            var story = $"{Show(node.Start)}: {string.Join("; ", operations)} -> expected {expected}, got {got ?? "the above"}";
            Findings[key] = Findings.TryGetValue(key, out var earlier) ? (earlier.Count + 1, earlier.Shortest) : (1, story);
        }
    }

    private static string Describe(
        ImmutableList<Item>? got, ImmutableList<Item> before, Operation operation, IReadOnlyList<ImmutableList<Item>?> allowed)
    {
        if (got == null)
        {
            return "saved something that is not this list";
        }

        if (allowed.All(outcome => outcome == null))
        {
            return "saved a patch that must be refused";
        }

        if (allowed.Any(outcome => outcome != null && outcome.Select(item => item.Value).SequenceEqual(got.Select(item => item.Value))))
        {
            return "saved the right values with an extension lost or on another value";
        }

        return operation.Kind is Kind.Move or Kind.MovePathToIndex
            && got.SequenceEqual(before.RemoveAt(operation.Index).Add(before[operation.Index]))
                ? "saved the element at the end of the list"
                : "saved another list";
    }

    private static string Show(IEnumerable<Item> list) => $"[{string.Join(", ", list)}]";

    /// <summary>The exception's text, or the failed validation rules, without indices and list lengths.</summary>
    private static string Shape(Exception exception)
    {
        var text = exception is ValidationException validation
            ? string.Join("; ", validation.ValidationResult.Issues
                .Where(issue => issue.Severity is IssueSeverity.Error or IssueSeverity.Fatal)
                .Select(issue => $"{issue.Code} at {issue.Path}")
                .Distinct()
                .Order(StringComparer.Ordinal))
            : exception.Message.ReplaceLineEndings(" ");
        return $"{exception.GetType().Name}: {Digits().Replace(text, "#")}";
    }

    [GeneratedRegex(@"(?<=[\[ ])\d+")]
    private static partial Regex Digits();
}
