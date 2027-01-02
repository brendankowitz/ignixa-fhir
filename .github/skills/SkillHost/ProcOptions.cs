namespace Ignixa.Skills;

/// <summary>How <see cref="Proc"/> starts a program. Output and errors default to the console's current writers.</summary>
public sealed record ProcOptions
{
    public static readonly IReadOnlyDictionary<string, string> NoVariables = new Dictionary<string, string>();

    public string? WorkingDirectory { get; init; }

    /// <summary>Gets variables set for the program on top of this process's own.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = NoVariables;

    /// <summary>Gets the program's standard input, which is closed after it. Without it the program reads an empty input.</summary>
    public ReadOnlyMemory<byte> Input { get; init; }

    public TextWriter? Output { get; init; }

    public TextWriter? Errors { get; init; }

    /// <summary>Gets a value indicating whether the program cleans up, so it starts even after Ctrl+C.</summary>
    public bool Cleanup { get; init; }
}
