using Ignixa.Abstractions;
using Ignixa.Application.Features.Bundle.Serialization;
using Ignixa.Application.Features.Resource;
using Ignixa.Application.Infrastructure;
using Ignixa.DataLayer.SqlServer.Compression;
using Ignixa.DataLayer.SqlServer.Indexing;
using Ignixa.DataLayer.SqlServer.Search;
using Ignixa.Domain.Abstractions;
using Ignixa.Search.Definition;
using Ignixa.Search.Expressions.Parsers;
using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Search.Models;
using Ignixa.Search.Parsing;
using Ignixa.Specification.Generated;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IO;

namespace Ignixa.SearchIncludePagingVerifier;

/// <summary>
/// The production path from URL to bundle, without HTTP. The two routes repeat the wiring of
/// FhirEndpoints.HandleSearchResource and OperationEndpoints.HandleIncludesOperation.
/// </summary>
internal sealed class SearchClient : ISearchServiceFactory, IDisposable
{
    public const string BaseUrl = "http://localhost";

    private const int TenantId = 1;
    private const int DefaultIncludesPageSize = 1000;

    private readonly QueryParameterParser _parser = new();
    private readonly R4CoreSchemaProvider _schema = new();
    private readonly FhirRequestContextAccessor _context = new();
    private readonly SearchParameterDefinitionManager _definitions;
    private readonly SearchOptionsBuilder _optionsBuilder;
    private readonly SqlServerSearchIndexReferenceDataCache _cache;
    private readonly SqlServerCompiledSearchService _service;
    private readonly SearchResourcesHandler _search;
    private readonly IncludesResourceHandler _includes;

    public SearchClient(DirectSqlExecution sql)
    {
        _definitions = new(_schema, NullLogger<SearchParameterDefinitionManager>.Instance);
        var expressionParser = new SearchParameterExpressionParser(new ReferenceSearchValueParser(_schema, NullFhirBaseUriProvider.Instance), _schema);
        _optionsBuilder = new(new ExpressionParser(() => _definitions, expressionParser, _schema), _definitions);
        _cache = new(sql, TenantId, NullLogger<SqlServerSearchIndexReferenceDataCache>.Instance);
        _service = new(
            sql,
            TenantId,
            new SqlServerSymbolResolver(_cache),
            new CompartmentDefinitionManager(FhirVersion.R4),
            _definitions,
            new GzipResourceCompressor(new RecyclableMemoryStreamManager()),
            NullLogger<SqlServerCompiledSearchService>.Instance);

        var partitions = new IsolatedModePartitionStrategy(NullLogger<IsolatedModePartitionStrategy>.Instance);
        var strategy = new PassthroughExecutionStrategy(this, NullLogger<PassthroughExecutionStrategy>.Instance);
        _search = new(partitions, strategy, _context, NullLogger<SearchResourcesHandler>.Instance);
        _includes = new(partitions, strategy, _context, NullLogger<IncludesResourceHandler>.Instance);
    }

    public string ParameterUrl(string code) => _definitions.GetSearchParameter("Observation", code).Url.OriginalString;

    public async Task PreloadAsync(CancellationToken cancellationToken)
    {
        await _cache.PreloadResourceTypesAsync(cancellationToken);
        await _cache.EnsureSearchParametersPreloadedAsync(cancellationToken);
    }

    public Task<ISearchService> GetSearchServiceAsync(int tenantId, CancellationToken ct = default) => Task.FromResult<ISearchService>(_service);

    public async Task<BundlePage> GetAsync(string url, CancellationToken cancellationToken)
    {
        _context.RequestContext = new FhirRequestContext { TenantId = TenantId };
        var uri = new Uri(url);
        SearchOptions options = _optionsBuilder.Build("Observation", _parser.Parse(uri.Query.TrimStart('?')), _schema);
        if (options.UnsupportedParams is { Count: > 0 })
        {
            throw new InvalidOperationException($"Unsupported parameters in {url}");
        }

        SearchResourcesResult result;
        if (uri.AbsolutePath.EndsWith("/$includes", StringComparison.Ordinal))
        {
            options.IncludesContinuationToken = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query)["_includesContinuationToken"];
            options.IncludesMaxItemCount ??= DefaultIncludesPageSize;
            result = await _includes.HandleAsync(new IncludesResourceQuery("Observation", options), cancellationToken);
        }
        else
        {
            result = await _search.HandleAsync(new SearchResourcesQuery("Observation", options), cancellationToken);
        }

        using var body = new MemoryStream();
        await StreamingBundleSerializer.SerializeWithPaginationAsync(
            outputStream: body,
            bundleType: "searchset",
            total: result.Total,
            entries: result.Resources,
            searchOptions: result.SearchOptions!,
            baseUrl: $"{BaseUrl}{uri.AbsolutePath}",
            queryString: uri.Query,
            schemaProvider: _schema,
            pretty: false,
            cancellationToken: cancellationToken);
        return BundlePage.Parse(body.ToArray());
    }

    public void Dispose() => _cache.Dispose();
}
