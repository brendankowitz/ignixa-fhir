using System.Collections.Immutable;

namespace Ignixa.PatchListOperationsVerifier;

/// <summary>
/// The list each operation must produce, from https://hl7.org/fhir/R4/fhirpatch.html (R5 has the same text). A null
/// outcome means that the server must refuse the patch. Uses no Ignixa code.
/// </summary>
internal static class Oracle
{
    /// <summary>The allowed outcomes, the most direct reading first.</summary>
    internal static IReadOnlyList<ImmutableList<Item>?> Allowed(ImmutableList<Item> list, Operation operation)
    {
        var (index, count) = (operation.Index, list.Count);
        var item = new Item(operation.Value);
        switch (operation.Kind)
        {
            // "The content will be appended to the element identified in the path, using the name specified."
            case Kind.Add:
                return [list.Add(item)];

            // "The content will be inserted into the nominated list at the index specified (0 based). The index is
            // mandatory and must be equal or less than the number of elements in the list."
            case Kind.Insert:
                // An absent list also matches "it is an error if no element matches the specified path", so both are allowed.
                return index > count ? [null] : count == 0 ? [[item], null] : [list.Insert(index, item)];

            // "Path of the element to delete (if found)"; "Except for the delete operation, it is an error if no element
            // matches the specified path".
            case Kind.Delete:
                return [index < count ? list.RemoveAt(index) : list];

            case Kind.Replace when index >= count:
                return [null];

            // The new value has no extension. Keeping the old element's extension is not clearly wrong, so it is allowed.
            case Kind.Replace:
                return [list.SetItem(index, item), list.SetItem(index, item with { Extension = list[index].Extension })];

            // Not FHIR: MoveOperationExecutorTests move to a list path and expect the element at its end.
            case Kind.MovePathToList:
                return [index < count ? list.RemoveAt(index).Add(list[index]) : null];

            // "list index to move from", "list index to move to". The cases "Reorder List #1" to "#6" in fhir-test-cases
            // show that the destination is the element's index afterwards.
            case Kind.Move or Kind.MovePathToIndex:
                var moved = index < count && operation.Destination < count
                    ? list.RemoveAt(index).Insert(operation.Destination, list[index])
                    : null;
                // The path form is not FHIR, so refusing it is always allowed.
                return operation.Kind == Kind.MovePathToIndex && moved != null ? [moved, null] : [moved];

            default:
                throw new InvalidOperationException($"No rule for {operation.Kind}.");
        }
    }
}
