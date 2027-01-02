namespace Ignixa.Skills;

/// <summary>
/// The running skill script: where it is, and its exit codes. A check answers 0, 1 or 3; 2 means it gave no answer.
/// </summary>
public static class Skill
{
    public const int NoAnswer = 2;

    private static int _interrupted;

    private static readonly Lazy<string> _here = new(() =>
        AppContext.GetData("EntryPointFileDirectoryPath") as string
        ?? throw new InvalidOperationException("Start a skill script with: dotnet run <script>.cs"));

    // The first Ctrl+C reaches the programs the script runs and stops it starting more, so it cleans up and exits 2
    // whatever they returned. A second one ends it at once.
    static Skill() => Console.CancelKeyPress += (_, e) => e.Cancel = Interlocked.Exchange(ref _interrupted, 1) == 0;

    /// <summary>Gets a value indicating whether Ctrl+C was pressed, after which the script can no longer answer.</summary>
    public static bool Interrupted => Volatile.Read(ref _interrupted) == 1;

    /// <summary>Gets the directory of the running script, which is its skill's directory.</summary>
    public static string Here => _here.Value;

    /// <summary>Gets the root of the repository the script is in.</summary>
    public static string Root => Path.GetFullPath(Path.Combine(Here, "..", "..", ".."));

    /// <summary>Runs a script body. Whatever stops it from answering is printed, and exits 2.</summary>
    public static int Main(Func<int> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        try
        {
            int status = body();
            return Interrupted ? NoAnswer : status;
        }
        catch (NoAnswerException e)
        {
            Console.Error.WriteLine(e.Message);
            return NoAnswer;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return NoAnswer;
        }
    }

    /// <summary>Runs <paramref name="body"/> like <see cref="Main"/>, with everything it and its programs print going to a log file.</summary>
    public static int Logged(string logPath, Func<int> body)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        TextWriter output = Console.Out;
        TextWriter errors = Console.Error;
        using StreamWriter file = new(logPath) { AutoFlush = true };
        using TextWriter log = TextWriter.Synchronized(file);
        Console.SetOut(log);
        Console.SetError(log);
        try
        {
            return Main(body);
        }
        finally
        {
            Console.SetOut(output);
            Console.SetError(errors);
        }
    }

    /// <summary>Stops a script that takes no arguments when it is given some, before it does anything else.</summary>
    public static void NoArguments(IReadOnlyCollection<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Count > 0)
        {
            throw new NoAnswerException("This script takes no arguments.");
        }
    }

    /// <summary>Returns <paramref name="status"/> when it is one of <paramref name="answers"/>; otherwise reports it and returns 2.</summary>
    public static int Answer(int status, params int[] answers)
    {
        if (answers.Contains(status))
        {
            return status;
        }

        Console.Error.WriteLine($"DID NOT RUN: exit code {status}.");
        return NoAnswer;
    }
}
