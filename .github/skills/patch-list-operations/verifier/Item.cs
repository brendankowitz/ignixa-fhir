namespace Ignixa.PatchListOperationsVerifier;

/// <summary>One element of the list. <paramref name="Extension"/> is only used for primitives (given names).</summary>
internal sealed record Item(string Value, string? Extension = null)
{
    public override string ToString() => Extension == null ? Value : $"{Value}+{Extension}";
}
