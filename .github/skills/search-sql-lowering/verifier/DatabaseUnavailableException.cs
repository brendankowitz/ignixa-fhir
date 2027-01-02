namespace Ignixa.SearchSqlLoweringVerifier;

/// <summary>No connection to SQL Server could be opened, so the statement never ran: no answer, not a rejected statement.</summary>
internal sealed class DatabaseUnavailableException(Exception inner)
    : Exception($"Could not open a connection to SQL Server: {inner.Message}", inner);
