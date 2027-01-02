namespace Ignixa.Skills;

/// <summary>A patch, and what the check must do with it applied: exit <paramref name="Expected"/> and print a line matching <paramref name="Pattern"/>.</summary>
public sealed record Mutation(string Name, int Expected, string Pattern)
{
    /// <summary>Gets the folder of the patch: mutations, which break the product, or diagnostics, which fix it.</summary>
    public string Folder { get; init; } = "mutations";

    public IReadOnlyList<string> Arguments { get; init; } = [];
}
