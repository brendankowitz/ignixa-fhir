namespace Ignixa.SearchIncludePagingVerifier;

/// <summary>No connection to SQL Server could be opened, so no statement ran: no answer, not a paging violation.</summary>
internal sealed class DatabaseUnavailableException(Exception inner)
    : Exception($"Could not open a connection to SQL Server: {inner.Message}", inner);
