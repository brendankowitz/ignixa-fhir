namespace Ignixa.Skills;

/// <summary>
/// Cleanup that runs once: when disposed, or earlier if the script is stopped with Ctrl+C or SIGTERM. Then the latest
/// runs first, as nested using blocks do.
/// </summary>
public sealed class Teardown : IDisposable
{
    private static readonly Lock _gate = new();
    private static readonly List<Teardown> _pending = [];
    private readonly Lock _running = new();
    private Action? _action;

    static Teardown()
    {
        Console.CancelKeyPress += (_, _) => RunPending();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RunPending();
    }

    public Teardown(Action action)
    {
        _action = action;
        lock (_gate)
        {
            _pending.Add(this);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _pending.Remove(this);
        }

        // A second caller, such as the using block after Ctrl+C started the cleanup, returns only once it has finished.
        lock (_running)
        {
            Action? action = _action;
            _action = null;
            action?.Invoke();
        }
    }

    private static void RunPending()
    {
        Teardown[] pending;
        lock (_gate)
        {
            pending = [.. Enumerable.Reverse(_pending)];
        }

        foreach (Teardown teardown in pending)
        {
            teardown.Dispose();
        }
    }
}
