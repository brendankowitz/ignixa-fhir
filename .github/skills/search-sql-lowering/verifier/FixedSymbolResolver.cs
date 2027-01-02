using System.Collections.Concurrent;
using Ignixa.Search.Models;
using Ignixa.Search.Sql.Symbols;

namespace Ignixa.SearchSqlLoweringVerifier;

/// <summary>Hands the compiler and the loader the same surrogate ids. Parameters are keyed by definition URL, as in dbo.SearchParam.</summary>
internal sealed class FixedSymbolResolver : ISymbolResolver
{
    private readonly ConcurrentDictionary<string, short> _parameterIds = new(StringComparer.Ordinal);
    private int _lastParameterId = 100;

    public static short TypeId(string resourceType) => resourceType switch
    {
        "Observation" => 10,
        "Patient" => 11,
        "Practitioner" => 12,
        _ => throw new InvalidOperationException($"The bound has no resource type '{resourceType}'."),
    };

    public short ParameterId(SearchParameterInfo parameter)
        => _parameterIds.GetOrAdd(parameter.Url!.ToString(), _ => (short)Interlocked.Increment(ref _lastParameterId));

    public Task<short?> GetSearchParamIdAsync(SearchParameterInfo parameter, CancellationToken cancellationToken)
        => Task.FromResult<short?>(ParameterId(parameter));

    public Task<short?> GetResourceTypeIdAsync(string resourceType, CancellationToken cancellationToken)
        => Task.FromResult<short?>(TypeId(resourceType));

    public Task<int?> GetSystemIdAsync(string system, CancellationToken cancellationToken) => Task.FromResult<int?>(null);

    public Task<int?> GetQuantityCodeIdAsync(string code, CancellationToken cancellationToken) => Task.FromResult<int?>(null);
}
