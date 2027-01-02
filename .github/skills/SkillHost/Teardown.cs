namespace Ignixa.Skills;

/// <summary>Cleanup that runs once: when disposed, or earlier if the script is stopped with Ctrl+C or SIGTERM.</summary>
public sealed class Teardown : IDisposable
{
    private static readonly Lock _gate = new();
    private static readonly HashSet<Teardown> _pending = [];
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

        Interlocked.Exchange(ref _action, null)?.Invoke();
    }

    private static void RunPending()
    {
        Teardown[] pending;
        lock (_gate)
        {
            pending = [.. _pending];
        }

        foreach (Teardown teardown in pending)
        {
            teardown.Dispose();
        }
    }
}
