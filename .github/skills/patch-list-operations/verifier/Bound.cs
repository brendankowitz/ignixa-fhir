using System.Collections.Immutable;

namespace Ignixa.PatchListOperationsVerifier;

/// <summary>Start lists of 0 to 3 items, and at each step every operation with every index up to the first one past the end.</summary>
internal static class Bound
{
    internal const int Steps = 3;

    private static readonly string[] NewValues = ["X", "Y", "Z"];

    internal static IEnumerable<ImmutableList<Item>> Starts(Field field)
    {
        // Only a primitive has its extension stored apart from its value, in the parallel "_given" array.
        ImmutableList<Item> full = [new("A"), new("B", field.IsPrimitive ? "eB" : null), new("C")];
        return Enumerable.Range(0, full.Count + 1).Select(count => full.GetRange(0, count));
    }

    internal static IEnumerable<Operation> Operations(int count, int step)
    {
        var value = NewValues[step];
        yield return new Operation(Kind.Add, Value: value);
        for (var index = 0; index <= count + 1; index++)
        {
            yield return new Operation(Kind.Insert, index, Value: value);
        }

        for (var index = 0; index <= count; index++)
        {
            yield return new Operation(Kind.Delete, index);
            yield return new Operation(Kind.Replace, index, Value: value);
            yield return new Operation(Kind.MovePathToList, index);
            for (var destination = 0; destination <= count; destination++)
            {
                yield return new Operation(Kind.Move, index, destination);
                yield return new Operation(Kind.MovePathToIndex, index, destination);
            }
        }
    }
}
