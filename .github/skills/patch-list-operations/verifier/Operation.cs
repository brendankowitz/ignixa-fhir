namespace Ignixa.PatchListOperationsVerifier;

internal enum Kind
{
    /// <summary>'add' with a 'name' part.</summary>
    Add,

    /// <summary>'insert' at <see cref="Operation.Index"/>.</summary>
    Insert,

    /// <summary>'delete' of path[Index].</summary>
    Delete,

    /// <summary>'replace' of path[Index].</summary>
    Replace,

    /// <summary>The FHIR form of 'move': a path, an integer source (Index) and an integer destination.</summary>
    Move,

    /// <summary>The repository's own form: source path[Index], destination is the list path. Appends.</summary>
    MovePathToList,

    /// <summary>The repository's own form: source path[Index], destination path[Destination].</summary>
    MovePathToIndex
}

internal sealed record Operation(Kind Kind, int Index = 0, int Destination = 0, string Value = "")
{
    public override string ToString() => Kind switch
    {
        Kind.Add => $"add {Value}",
        Kind.Insert => $"insert {Value} at {Index}",
        Kind.Delete => $"delete [{Index}]",
        Kind.Replace => $"replace [{Index}] with {Value}",
        Kind.Move => $"move {Index} to {Destination}",
        Kind.MovePathToList => $"move path[{Index}] to path",
        _ => $"move path[{Index}] to path[{Destination}]"
    };
}
