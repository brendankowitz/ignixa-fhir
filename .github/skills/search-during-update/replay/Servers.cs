namespace Ignixa.SearchDuringUpdateReplay;

/// <summary>One server and database per isolation setting, started on first use and shared by the facts.</summary>
public sealed class Servers : IAsyncLifetime
{
    private readonly Dictionary<bool, ReplayFixture> _started = [];

    internal async Task<ReplayFixture> GetAsync(bool rowVersioning)
    {
        if (!_started.TryGetValue(rowVersioning, out var fixture))
        {
            fixture = new ReplayFixture();
            _started.Add(rowVersioning, fixture);
            await fixture.StartAsync(rowVersioning);
        }

        return fixture;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var fixture in _started.Values)
        {
            await fixture.DisposeAsync();
        }
    }
}
