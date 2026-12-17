// -------------------------------------------------------------------------------------------------
// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Medino;
using Microsoft.Extensions.Logging;
using Ignixa.Domain.Abstractions;
using Ignixa.FhirMappingLanguage.Parser;
using Ignixa.FhirMappingLanguage.Evaluation;
using Ignixa.FhirMappingLanguage.Expressions;
using Ignixa.FhirMappingLanguage.Registry;
using Ignixa.FhirMappingLanguage.Mutator;
using Ignixa.FhirPath;
using Ignixa.FhirPath.Evaluation;
using Ignixa.FhirPath.Parser;
using Ignixa.Models;
using Ignixa.Serialization;
using Ignixa.Serialization.SourceNodes;
using Ignixa.Abstractions;
using Ignixa.Application.Features.Search;
using ISchema = Ignixa.Abstractions.ISchema;
using Ignixa.Application.Infrastructure;
using System.Text.Json.Nodes;

namespace Ignixa.Application.Features.Experimental.Transform;

/// <summary>
/// Handler for StructureMap $transform operation.
/// Executes FHIR Mapping Language transformations using the Ignixa.FhirMappingLanguage library.
///
/// Flow:
/// 1. Validate Content parameter (required)
/// 2. Resolve StructureMap (from URL, inline resource, or FML text)
/// 3. Parse to MapExpression AST
/// 4. Register supporting maps in MapRegistry
/// 5. Create MappingContext with FHIR resource and callbacks
/// 6. Execute transformation using MappingEvaluator
/// 7. Return transformed resource
/// </summary>
public class TransformResourceHandler(
    MapRegistryCache mapCache,
    MappingParser mappingParser,
    StructureMapParser structureMapParser,
    ConceptMapResolverService conceptMapService,
    FhirPathParser fhirPathParser,
    FhirPathEvaluator fhirPathEvaluator,
    FhirPathEvaluatorWithTimeout fhirPathEvaluatorWithTimeout,
    IFhirVersionContext versionContext,
    IFhirRequestContextAccessor contextAccessor,
    ILogger<TransformResourceHandler> logger) : IRequestHandler<TransformResourceCommand, ResourceJsonNode>
{
    // Schema instance for current transformation (set in HandleAsync)
    private ISchema? _currentSchema;

    public async Task<ResourceJsonNode> HandleAsync(
        TransformResourceCommand request,
        CancellationToken cancellationToken)
    {
        // Step 1: Validate required parameters
        if (request.Content == null)
        {
            throw new InvalidOperationException("Content parameter is required for $transform operation");
        }

        logger.LogInformation(
            "Executing StructureMap $transform operation on {ResourceType}/{ResourceId}",
            request.Content.ResourceType,
            request.Content.Id);

        // Step 2: Resolve the mapping (priority: SrcMaps → SourceMap → Source URL)
        var map = await ResolveMapAsync(request, cancellationToken);

        logger.LogDebug(
            "Resolved StructureMap: {MapUrl} (Identifier: {MapIdentifier})",
            map.Url,
            map.Identifier);

        // Step 3: Register supporting maps
        if (request.SupportingMaps != null)
        {
            RegisterSupportingMaps(request.SupportingMaps);
        }

        // Step 4: Determine target type from map's uses declarations
        var targetType = DetermineTargetType(map, request.Content.ResourceType);

        logger.LogDebug("Target resource type: {TargetType}", targetType);

        // Step 5: Create empty target resource
        var target = CreateResource(targetType);

        // Step 6: Get schema provider from FHIR request context
        var fhirContext = contextAccessor.RequestContext
            ?? throw new InvalidOperationException("FHIR request context not available");

        _currentSchema = versionContext.GetSchemaProvider(fhirContext.FhirVersion, fhirContext.TenantId);

        logger.LogDebug(
            "Using FHIR version {FhirVersion} for tenant {TenantId}",
            fhirContext.FhirVersion,
            fhirContext.TenantId);

        // Step 7: Convert resources to IElement
        var sourceElement = request.Content.ToElement(_currentSchema);
        var targetElement = target.ToElement(_currentSchema);

        // Step 8: Create evaluation context with callbacks
        var context = new MappingContext
        {
            ErrorMode = ErrorMode.Strict, // Fail fast on errors
            ResourceCreator = CreateResourceElement,
            // The map's log statements can quote source values, so their text is bounded as well as sanitized.
            Logger = msg => logger.LogDebug("Mapping execution: {Message}", msg.SanitizeForLog(LogSanitizationExtensions.MaxExpressionLogLength)),
        };

        // FML signature: (conceptMapUrl, sourceSystem, sourceCode); the service's: (sourceCode, sourceSystem, mapUrl,
        // targetSystem). The context's token is the request's linked with the transform timeout (see below).
        context.ConceptMapResolver = (conceptMapUrl, sourceSystem, sourceCode) =>
            conceptMapService.Translate(sourceCode, sourceSystem, conceptMapUrl, targetSystem: null, context.CancellationToken);

        // The context's token is the request's linked with the transform timeout, published by MappingEvaluator while
        // it runs, so either one stops an expression mid-evaluation.
        context.FhirPathEvaluator = (expression, element) =>
            fhirPathEvaluatorWithTimeout.Evaluate(expression, element, context.CancellationToken);

        // Set source and target elements
        context.SetSource("src", sourceElement);
        context.SetTarget("tgt", targetElement);

        // Store target ResourceJsonNode for mutation
        context.SetTargetResource("tgt", target);

        logger.LogDebug("Set source element: {SourceType}", sourceElement.InstanceType);

        // Step 8: Execute transformation
        logger.LogInformation(
            "Executing transformation from {SourceType} to {TargetType} using map {MapUrl}",
            request.Content.ResourceType,
            targetType,
            map.Url);

        // Create mutator for resource mutations (schema provider factory)
        var schemaProvider = _currentSchema ?? throw new InvalidOperationException("Schema not initialized");
        var mutator = new JsonNodeMutator(
            fhirPathEvaluator,
            fhirPathParser,
            () => schemaProvider);

        // Experimental:Transform:TimeoutSeconds bounds the whole transformation, not only each expression.
        var evaluator = new MappingEvaluator(
            new MappingEvaluatorOptions { TransformTimeout = fhirPathEvaluatorWithTimeout.Timeout },
            mutator);

        try
        {
            evaluator.Execute(map, context, cancellationToken);

            logger.LogInformation(
                "Successfully transformed {SourceType}/{SourceId} to {TargetType}",
                request.Content.ResourceType,
                request.Content.Id,
                targetType);

            return target;
        }
        catch (FhirPathResourceLimitExceededException ex)
        {
            // An expression in the map asked for more than an evaluation allows: too costly, like a timeout.
            // A regex timeout message can quote a pattern read from the source resource, so the response uses a fixed message.
            logger.LogWarning("A FHIRPath expression in the map exceeded an evaluation limit");

            throw new Domain.Exceptions.RequestTooCostlyException(
                "StructureMap transformation failed: a FHIRPath expression in the map exceeded an evaluation limit.",
                ex);
        }
        catch (FhirPathEvaluationException ex)
        {
            // An expression in the map failed at runtime, e.g. matches() given a pattern read from the source. The
            // message can quote source values, so neither the log nor the response carries it.
            logger.LogWarning(
                "StructureMap transformation failed evaluating a FHIRPath expression ({ExceptionType})",
                ex.GetType().Name);

            throw new Domain.Exceptions.BadRequestException(
                "StructureMap transformation failed: a FHIRPath expression in the map could not be evaluated.",
                ex);
        }
        catch (FormatException ex)
        {
            // A transform (cast(), dateOp(), qty()) received a value it cannot convert, or a map target path failed
            // to parse. The exception message can quote source values or map text, so neither the log nor the response
            // carries it.
            logger.LogWarning(
                "StructureMap transformation failed due to an invalid value or path format ({ExceptionType})",
                ex.GetType().Name);

            throw new Domain.Exceptions.BadRequestException(
                "StructureMap transformation failed: a value or path in the map is not in the format it requires.",
                ex);
        }
        catch (MappingExecutionException ex) when (ex.Code == "TRANSFORM_TIMEOUT")
        {
            // A timeout is the request being too costly (too-costly outcome), not an unexpected failure.
            logger.LogWarning(
                "Transformation exceeded the transform timeout (Location: {Location}): {Exception}",
                LogSafeText.Sanitize(ex.Location),
                LogSafeText.DescribeWithoutMessages(ex));

            throw new Domain.Exceptions.RequestTooCostlyException(ex.Message, ex);
        }
        catch (MappingExecutionException ex)
        {
            // Logged without the message, which can quote source values and map text.
            logger.LogWarning(
                "Mapping execution failed (Location: {Location}, Code: {Code})",
                LogSafeText.Sanitize(ex.Location),
                ex.Code);

            throw new InvalidOperationException(
                $"StructureMap transformation failed: {LogSafeText.Sanitize(ex.Message)}",
                ex);
        }
    }

    /// <summary>
    /// Resolves the StructureMap to use for transformation.
    /// Priority: SrcMaps (FML text) → SourceMap (inline resource) → Source (canonical URL).
    /// </summary>
    private async Task<MapExpression> ResolveMapAsync(
        TransformResourceCommand request,
        CancellationToken cancellationToken)
    {
        // Priority 1: FML text (R6+ srcMap parameter)
        if (request.SrcMaps?.Count > 0)
        {
            logger.LogDebug("Parsing StructureMap from FML text");

            try
            {
                return mappingParser.Parse(request.SrcMaps[0]);
            }
            catch (ParseException ex)
            {
                // A client error, logged without the message, which quotes the request's map text.
                logger.LogWarning("Failed to parse FML text at line {Line}, column {Column}", ex.Position.Line, ex.Position.Column);
                throw new Domain.Exceptions.BadRequestException($"Invalid FML text: {LogSafeText.Sanitize(ex.Message)}", ex);
            }
        }

        // Priority 2: Inline StructureMap resource (sourceMap parameter)
        if (request.SourceMap != null)
        {
            logger.LogDebug(
                "Parsing inline StructureMap resource: {Url}",
                request.SourceMap.Url);

            try
            {
                return structureMapParser.Parse(request.SourceMap);
            }
            catch (InvalidOperationException ex)
            {
                // A client error, logged without the message, which quotes the request's StructureMap.
                logger.LogWarning("Failed to parse inline StructureMap ({ExceptionType})", ex.GetType().Name);
                throw new InvalidOperationException($"Invalid StructureMap resource: {LogSafeText.Sanitize(ex.Message)}", ex);
            }
        }

        // Priority 3: Canonical URL (source parameter)
        if (!string.IsNullOrEmpty(request.Source))
        {
            // Validate canonical URL format before calling repository
            if (!Uri.TryCreate(request.Source, UriKind.Absolute, out var uri))
            {
                throw new InvalidOperationException(
                    $"Invalid canonical URL format: {request.Source}. Must be an absolute URL (e.g., http://example.org/StructureMap/my-map)");
            }

            // Canonical URLs should use http or https scheme
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            {
                throw new InvalidOperationException(
                    $"Invalid canonical URL scheme: {request.Source}. Canonical URLs must use http or https scheme.");
            }

            logger.LogDebug("Resolving StructureMap by canonical URL: {Url}", request.Source);

            // Use cache-aware GetOrLoadAsync (handles cache check, load, parse, and caching)
            return await mapCache.GetOrLoadAsync(request.Source, cancellationToken);
        }

        throw new InvalidOperationException(
            "No mapping source provided. Specify one of: source (canonical URL), sourceMap (inline resource), or srcMap (FML text)");
    }

    /// <summary>
    /// Registers supporting maps in the MapRegistryCache for import resolution.
    /// </summary>
    private void RegisterSupportingMaps(IReadOnlyList<StructureMap> supportingMaps)
    {
        logger.LogDebug("Registering {Count} supporting maps", supportingMaps.Count);

        foreach (var supportingMap in supportingMaps)
        {
            try
            {
                var map = structureMapParser.Parse(supportingMap);

                // Only register if not already cached
                if (!mapCache.Contains(map.Url))
                {
                    mapCache.Register(map);
                    logger.LogDebug("Registered supporting map: {Url}", map.Url);
                }
                else
                {
                    logger.LogDebug("Supporting map already registered: {Url}", map.Url);
                }
            }
            catch (Exception ex) when (!ExceptionFilters.IsCritical(ex))
            {
                // Logged by type: the message can quote the request's map.
                logger.LogWarning(
                    "Failed to parse supporting map {Url} ({ExceptionType})",
                    supportingMap.Url.SanitizeForLog(),
                    ex.GetType().Name);

                // Continue with other supporting maps
            }
        }
    }

    /// <summary>
    /// Resource creator callback for create() transform function.
    /// Creates new FHIR resource instances of the specified type as IElement.
    /// </summary>
    private IElement CreateResourceElement(string resourceType)
    {
        try
        {
            logger.LogDebug("Creating new resource element: {ResourceType}", resourceType);

            var resource = CreateResource(resourceType);
            return resource.ToElement(_currentSchema ?? throw new InvalidOperationException("Schema not initialized"));
        }
        catch (Exception ex)
        {
            logger.LogError(
                "Failed to create resource element of type '{ResourceType}': {Exception}",
                resourceType.SanitizeForLog(),
                LogSafeText.DescribeWithoutMessages(ex));

            throw new InvalidOperationException(
                $"Cannot create resource of type '{LogSafeText.Sanitize(resourceType)}': {LogSafeText.Sanitize(ex.Message)}",
                ex);
        }
    }

    /// <summary>
    /// Creates a new FHIR resource of the specified type.
    /// </summary>
    private ResourceJsonNode CreateResource(string resourceType)
    {
        // Create a minimal JSON structure for the resource
        var jsonObject = new JsonObject
        {
            ["resourceType"] = resourceType
        };

        // Use the factory to create the appropriate typed node
        return JsonSourceNodeFactory.Parse<ResourceJsonNode>(jsonObject.ToJsonString());
    }

    /// <summary>
    /// Determines the target resource type from the map's uses declarations.
    /// Falls back to source type if no target is explicitly declared.
    /// </summary>
    private string DetermineTargetType(MapExpression map, string sourceType)
    {
        // Look for a uses declaration with mode "target"
        var targetUses = map.Uses.FirstOrDefault(u => u.Mode == ModelMode.Target);

        if (targetUses != null)
        {
            // Extract resource type from StructureDefinition URL
            // e.g., "http://hl7.org/fhir/StructureDefinition/Bundle" → "Bundle"
            var url = targetUses.Url;
            var lastSlash = url.LastIndexOf('/');

            if (lastSlash >= 0 && lastSlash < url.Length - 1)
            {
                var resourceType = url.Substring(lastSlash + 1);

                logger.LogDebug(
                    "Determined target type from uses declaration: {TargetType} (URL: {Url})",
                    resourceType,
                    url);

                return resourceType;
            }
        }

        // Fallback: Use source type (in-place transformation)
        logger.LogDebug(
            "No explicit target uses declaration found, using source type: {SourceType}",
            sourceType);

        return sourceType;
    }
}
