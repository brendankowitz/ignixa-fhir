using Ignixa.Abstractions;
using Ignixa.Search.Definition;
using Ignixa.Search.Expressions.Parsers;
using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Search.Parsing;
using Ignixa.Search.Sql;
using Ignixa.Specification.Generated;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ignixa.SearchSqlLoweringVerifier;

/// <summary>The production path from query string to SQL: parser, R4 definitions, binder, Resolve, Lower and Emit.</summary>
internal sealed class QueryCompiler
{
    private readonly QueryParameterParser _parser = new();
    private readonly SearchParameterDefinitionManager _definitions;
    private readonly SearchSqlCompiler _compiler;

    public QueryCompiler()
    {
        var schema = new R4CoreSchemaProvider();
        _definitions = new(schema, NullLogger<SearchParameterDefinitionManager>.Instance);
        var expressionParser = new SearchParameterExpressionParser(new ReferenceSearchValueParser(schema, NullFhirBaseUriProvider.Instance), schema);
        var optionsBuilder = new SearchOptionsBuilder(new ExpressionParser(() => _definitions, expressionParser, schema), _definitions);
        _compiler = new(Symbols, optionsBuilder, searchParameterDefinitionManager: _definitions);
    }

    public FixedSymbolResolver Symbols { get; } = new();

    public short ParameterId(string resourceType, string code)
        => Symbols.ParameterId(_definitions.GetSearchParameter(resourceType, code));

    public async Task<CompiledSearch> CompileAsync(Query query, CancellationToken cancellationToken)
    {
        SearchPlan plan = await _compiler.CreatePlanAsync(
            query.ResourceType,
            _parser.Parse(query.QueryString),
            cancellationToken: cancellationToken);
        return plan.Compile();
    }
}
