using System.Collections.Immutable;

namespace Ignixa.PatchListOperationsVerifier;

/// <summary>
/// The list cases of test/Ignixa.FhirPath.Tests/TestData/fhir-test-cases/r4/patch/fhir-patch-tests.xml, which the oracle
/// must give. They are the published meaning of 'insert', 'delete' and 'move'.
/// </summary>
internal static class SelfTest
{
    internal static void CheckOracle()
    {
        Check("Add to list", "12", "123", new Operation(Kind.Add, Value: "3"));
        Check("Insert in list #1", "12", "132", new Operation(Kind.Insert, 1, Value: "3"));
        Check("Insert in list #2", "12", "312", new Operation(Kind.Insert, Value: "3"));
        Check("Delete from List #1", "123", "23", new Operation(Kind.Delete));
        Check("Delete from List #2", "123", "13", new Operation(Kind.Delete, 1));
        Check("Delete from List #3", "123", "12", new Operation(Kind.Delete, 2));
        Check("Reorder List #1", "1234", "1423", new Operation(Kind.Move, 3, 1));
        Check("Reorder List #2", "1234", "4123", new Operation(Kind.Move, 3, 0));
        Check("Reorder List #3", "1234", "1243", new Operation(Kind.Move, 3, 2));
        Check("Reorder List #4", "1234", "2341", new Operation(Kind.Move, 0, 3));
        Check("Reorder List #5", "1234", "2314", new Operation(Kind.Move, 1, 0), new Operation(Kind.Move, 2, 1));
        Check("Reorder List #6", "1234", "4321",
            new Operation(Kind.Move, 3, 0), new Operation(Kind.Move, 3, 1), new Operation(Kind.Move, 3, 2));
    }

    private static void Check(string name, string start, string expected, params Operation[] operations)
    {
        var list = operations.Aggregate(
            start.Select(value => new Item(value.ToString())).ToImmutableList(),
            (current, operation) => Oracle.Allowed(current, operation)[0]!);
        if (string.Concat(list.Select(item => item.Value)) != expected)
        {
            throw new InvalidOperationException($"The oracle disagrees with the published case '{name}'.");
        }
    }
}
