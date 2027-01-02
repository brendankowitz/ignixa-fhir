using System.Diagnostics;
using System.Security.Cryptography;

namespace Ignixa.Skills;

/// <summary>A throwaway SQL Server in a container, removed when disposed or when the script is stopped.</summary>
public sealed class SqlContainer : IDisposable
{
    // mcr.microsoft.com/mssql/server:2025-CU2-GDR1-ubuntu-22.04, the tag docker-compose.test.yml uses.
    private const string Image = "mcr.microsoft.com/mssql/server@sha256:5ab08dea5af8a9f3ebf207b71a08f235bd465d5046e6d9504281e2b04d9b1149";
    private const string PasswordVariable = "MSSQL_SA_PASSWORD";
    private static readonly TimeSpan _collationWait = TimeSpan.FromSeconds(45);
    private readonly Teardown _removal;

    private SqlContainer(Teardown removal, string connectionString)
    {
        _removal = removal;
        ConnectionString = connectionString;
    }

    public string ConnectionString { get; }

    /// <summary>
    /// Runs <paramref name="body"/> with the variables to give its programs: none when <paramref name="variable"/> is
    /// already set, otherwise <paramref name="variable"/> set to a new throwaway server followed by <paramref name="options"/>.
    /// </summary>
    public static int Provide(
        string variable,
        string options,
        bool utf8Collation,
        int attempts,
        Func<IReadOnlyDictionary<string, string>, int> body)
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)))
        {
            return body(ProcOptions.NoVariables);
        }

        using SqlContainer server = Start(utf8Collation, attempts);
        return body(new Dictionary<string, string> { [variable] = server.ConnectionString + options });
    }

    /// <param name="utf8Collation">
    /// Whether the server changes its collation to UTF-8 first. This image hangs in that change in about half of cold starts,
    /// so a server that has not finished it in 45 seconds is replaced, up to <paramref name="attempts"/> times.
    /// </param>
    public static SqlContainer Start(bool utf8Collation, int attempts)
    {
        ContainerEngine engine = ContainerEngine.Find(publishesPorts: true);
        string password = "Aa1-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        Dictionary<string, string> environment = new() { [PasswordVariable] = password };
        List<string> arguments =
        [
            "--rm", "--memory", "3g", "-p", "127.0.0.1::1433",
            "-e", "ACCEPT_EULA=Y", "-e", "MSSQL_PID=Developer", "-e", "MSSQL_MEMORY_LIMIT_MB=2048",
        ];
        if (utf8Collation)
        {
            arguments.AddRange(["-e", "MSSQL_COLLATION=Latin1_General_100_CI_AS_SC_UTF8"]);
        }

        arguments.AddRange(["-e", PasswordVariable, Image]);
        for (int attempt = 1; ; attempt++)
        {
            string container = engine.Start(arguments, environment);
            Teardown removal = new(() => engine.Remove(container));
            try
            {
                if (!utf8Collation || ChangedCollation(engine, container))
                {
                    return Ready(engine, container, removal, utf8Collation, password);
                }
            }
            catch
            {
                removal.Dispose();
                throw;
            }

            removal.Dispose();
            if (attempt == attempts)
            {
                throw new NoAnswerException($"SQL Server did not start in {attempts} attempts.");
            }

            Console.Error.WriteLine("SQL Server hung while starting; replacing it.");
        }
    }

    public void Dispose() => _removal.Dispose();

    private static bool ChangedCollation(ContainerEngine engine, string container)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (clock.Elapsed < _collationWait)
        {
            if (engine.Logs(container).Contains("default collation was successfully changed", StringComparison.Ordinal))
            {
                return true;
            }

            Thread.Sleep(TimeSpan.FromSeconds(1));
        }

        return false;
    }

    private static SqlContainer Ready(ContainerEngine engine, string container, Teardown removal, bool queried, string password)
    {
        if (queried && engine.Exec(container, ["bash", "-c",
                "SQLCMDPASSWORD=\"$MSSQL_SA_PASSWORD\" /opt/mssql-tools18/bin/sqlcmd -S localhost -C -l 30 -U sa -Q \"SELECT 1\" -b"]) != 0)
        {
            throw new NoAnswerException("SQL Server started but did not answer a query.");
        }

        int port = engine.HostPort(container);
        return new(removal, $"Server=127.0.0.1,{port};User ID=sa;Password={password};TrustServerCertificate=True");
    }
}
