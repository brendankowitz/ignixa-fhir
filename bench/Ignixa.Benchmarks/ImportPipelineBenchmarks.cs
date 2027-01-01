using System.Reflection;
using BenchmarkDotNet.Attributes;
using Ignixa.Abstractions;
using Ignixa.Search.Definition;
using Ignixa.Search.Indexing;
using Ignixa.Search.Models;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Specification.Generated;
using Ignixa.Validation;
using Ignixa.Validation.Abstractions;
using Ignixa.Validation.Schema;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ignixa.Benchmarks;

/// <summary>
/// The <c>$import</c> write path as separate stages and end to end: parse, <see cref="ValidationDepth.Compatibility"/>
/// validation with terminology skipped, <c>meta</c> mutation and re-serialization, and search parameter extraction.
/// </summary>
/// <remarks>
/// The isolated stages run against an already stamped resource whose element tree <see cref="GlobalSetup"/> materialized,
/// so each measures its own work only. <see cref="EndToEndImportPipeline"/> parses fresh on every invocation and rebuilds the element tree after the
/// <c>meta</c> edit, as an importer must. The gap between it and the sum of the stages is the cost of lazy materialization
/// and of <see cref="ResourceJsonNode.InvalidateCaches"/> discarding the tree validation built.
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(BenchmarkDotNet.Jobs.RuntimeMoniker.Net10_0)]
[MarkdownExporter]
public class ImportPipelineBenchmarks
{
    private static readonly DateTimeOffset ImportedAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly ValidationSettings _importValidation = new()
    {
        Depth = ValidationDepth.Compatibility,
        SkipTerminologyValidation = true,
    };

    private R4CoreSchemaProvider _schema = null!;
    private IValidationSchemaResolver _schemaResolver = null!;
    private ISearchIndexer _indexer = null!;
    private string _json = null!;
    private ResourceJsonNode _resource = null!;
    private IElement _element = null!;
    private ValidationSchema _validationSchema = null!;

    [Params("patient-small", "observation-medium", "bundle-large")]
    public string Fixture { get; set; } = null!;

    [GlobalSetup]
    public void GlobalSetup()
    {
        _schema = new R4CoreSchemaProvider();
        _schemaResolver = new CachedValidationSchemaResolver(new StructureDefinitionSchemaResolver(_schema));
        _indexer = SearchIndexerFactory.CreateInstance(
            _schema,
            NullLoggerFactory.Instance,
            new SearchParameterDefinitionManager(_schema, NullLogger<SearchParameterDefinitionManager>.Instance),
            NullFhirBaseUriProvider.Instance);

        _json = ReadEmbeddedResource($"Ignixa.Benchmarks.TestData.{Fixture}.json");
        _resource = JsonSourceNodeFactory.Parse(_json);
        StampAndSerialize(_resource);
        _element = _resource.ToElement(_schema);
        _validationSchema = SchemaFor(_element);

        EnsureValid(_validationSchema.Validate(_element, _importValidation));
        if (_indexer.Extract(_element).Count == 0)
        {
            throw new InvalidOperationException($"Fixture '{Fixture}' produced no search index entries.");
        }

        _ = EndToEndImportPipeline();
    }

    [Benchmark(Description = "Stage: parse")]
    public ResourceJsonNode ParseOnly()
    {
        return JsonSourceNodeFactory.Parse(_json);
    }

    [Benchmark(Description = "Stage: Compatibility validation")]
    public ValidationResult CompatibilityValidation()
    {
        return _validationSchema.Validate(_element, _importValidation);
    }

    [Benchmark(Description = "Stage: meta mutate + re-serialize")]
    public string MetaMutateAndReserialize()
    {
        return StampAndSerialize(_resource);
    }

    [Benchmark(Description = "Stage: search indexing")]
    public IReadOnlyCollection<SearchIndexEntry> SearchIndexing()
    {
        return _indexer.Extract(_element);
    }

    [Benchmark(Baseline = true, Description = "End to end: parse, validate, stamp, serialize, index")]
    public int EndToEndImportPipeline()
    {
        var resource = JsonSourceNodeFactory.Parse(_json);
        var element = resource.ToElement(_schema);
        EnsureValid(SchemaFor(element).Validate(element, _importValidation));

        var stored = StampAndSerialize(resource);
        var entries = _indexer.Extract(resource.ToElement(_schema));
        return stored.Length + entries.Count;
    }

    // The stages are only comparable on the happy path: an importer stops at the first invalid resource.
    private void EnsureValid(ValidationResult validation)
    {
        if (!validation.IsValid)
        {
            throw new InvalidOperationException(
                $"Fixture '{Fixture}' fails Compatibility validation: {string.Join("; ", validation.Issues.Select(i => $"{i.Code}@{i.Path}"))}");
        }
    }

    private static string StampAndSerialize(ResourceJsonNode resource)
    {
        resource.Meta.VersionId = "1";
        resource.Meta.LastUpdatedOffset = ImportedAt;
        resource.InvalidateCaches();
        return resource.SerializeToString();
    }

    private ValidationSchema SchemaFor(IElement element) =>
        _schemaResolver.GetSchema($"http://hl7.org/fhir/StructureDefinition/{element.InstanceType}")
            ?? throw new InvalidOperationException($"No R4 schema for '{element.InstanceType}'.");

    private static string ReadEmbeddedResource(string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Resource not found: {resourceName}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
