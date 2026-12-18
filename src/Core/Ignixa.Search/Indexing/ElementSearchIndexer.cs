// -------------------------------------------------------------------------------------------------
// Copyright (c) Microsoft Corporation.All rights reserved.
// Licensed under the MIT License (MIT).See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics;
using System.Runtime.InteropServices;
using EnsureThat;
using Ignixa.Abstractions;
using Ignixa.FhirPath;
using Ignixa.FhirPath.Evaluation;
using Ignixa.Search.Definition;
using Ignixa.Search.Indexing.Converters;
using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Search.Models;
using Ignixa.Specification.ValueSets.Normative;
using Microsoft.Extensions.Logging;

namespace Ignixa.Search.Indexing;

/// <summary>
/// Provides a mechanism to create search indices.
/// </summary>
public partial class ElementSearchIndexer : IPolicySearchIndexer
{
    private const string EvaluationStage = "Evaluation";
    private const string ConversionStage = "Conversion";

    private readonly IElementToSearchValueConverterManager _fhirElementTypeConverterManager;
    private readonly ILogger<ElementSearchIndexer> _logger;
    private readonly Func<string, IElement> _resolveReferenceDelegate;
    private readonly ISupportedSearchParameterDefinitionManager _searchParameterDefinitionManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="ElementSearchIndexer"/> class.
    /// </summary>
    /// <param name="searchParameterDefinitionManager">The search parameter definition manager.</param>
    /// <param name="fhirElementTypeConverterManager">The FHIR element type converter manager.</param>
    /// <param name="referenceToElementResolver">Used for parsing reference strings</param>
    /// <param name="logger">The logger.</param>
    public ElementSearchIndexer(
        ISupportedSearchParameterDefinitionManager searchParameterDefinitionManager,
        IElementToSearchValueConverterManager fhirElementTypeConverterManager,
        IReferenceToElementResolver referenceToElementResolver,
        ILogger<ElementSearchIndexer> logger)
    {
        EnsureArg.IsNotNull(searchParameterDefinitionManager, nameof(searchParameterDefinitionManager));
        EnsureArg.IsNotNull(fhirElementTypeConverterManager, nameof(fhirElementTypeConverterManager));
        EnsureArg.IsNotNull(referenceToElementResolver, nameof(referenceToElementResolver));
        EnsureArg.IsNotNull(logger, nameof(logger));

        _searchParameterDefinitionManager = searchParameterDefinitionManager;
        _fhirElementTypeConverterManager = fhirElementTypeConverterManager;
        _resolveReferenceDelegate = referenceToElementResolver.Resolve;
        _logger = logger;
    }

    /// <inheritdoc />
    public IReadOnlyCollection<SearchIndexEntry> Extract(IElement resource) => Extract(resource, SearchExtractionOptions.Default);

    /// <inheritdoc />
    public IReadOnlyCollection<SearchIndexEntry> Extract(IElement resource, SearchExtractionOptions options)
    {
        EnsureArg.IsNotNull(resource, nameof(resource));
        EnsureArg.IsNotNull(options, nameof(options));

        var entries = new List<SearchIndexEntry>();

        // Schema is deliberately left unset. That omission is load-bearing: it is the only thing keeping
        // TypeMatcher's two schema-gated errors off the write path. Both no-op on a null schema -
        // EnsureTypeIdentifierResolves returns early, and EnsureSingletonInput's EnforcesSingletonCast
        // requires a non-null schema at R5 or later - so setting Schema here arms both for every
        // expression the indexer evaluates, and ProcessNonCompositeSearchParameter logs and continues,
        // which means anything they throw becomes a search parameter that silently indexes nothing.
        //
        // Measured, not assumed: doing this today costs no index entries. The one R5 expression that
        // casts a repeating path with `as` is AdverseEvent-substance, and it already yields zero entries
        // because suspectEntity.instance resolves as CodeableConcept, so `as Reference` matches nothing
        // whether or not the rule is armed. The cost is latent rather than current, and it is of two
        // kinds. First, arming EnsureTypeIdentifierResolves makes every type identifier in every shipped
        // and custom search parameter a potential write-path failure, which is a far wider blast radius
        // than the one parameter above and is not covered by tests. Second, and more insidiously, it
        // puts a tripwire under the CodeableReference fix: once instance resolves as Reference the cast
        // matches 2 items, and an armed singleton rule turns that recovered data straight back into a
        // swallowed exception. See the remarks on TypeMatcher.EnsureSingletonInput for the full
        // interaction. Do not set Schema here without first exempting indexing from the singleton rule
        // by some other means.
        //
        // RootResource is set alongside Resource so TypedElementExtensions.Select does not allocate a
        // cloned context on every search parameter evaluation.
        var context = new FhirEvaluationContext
        {
            ElementResolver = _resolveReferenceDelegate,
            Resource = resource,
            RootResource = resource
        };

        IEnumerable<SearchParameterInfo> searchParameters = _searchParameterDefinitionManager.GetSearchParameters(resource.InstanceType);

        var scope = new ExtractionScope(resource, options);

        foreach (SearchParameterInfo searchParameter in searchParameters)
        {
            // Intrinsic parameters are read from the resource record itself, so no index entry is emitted.
            if (IntrinsicSearchParameters.IsIntrinsicCode(searchParameter.Code))
                continue;

            if (searchParameter.Type == SearchParamType.Composite)
                ProcessCompositeSearchParameter(searchParameter, resource, context, scope, entries);
            else
                ProcessNonCompositeSearchParameter(searchParameter, resource, context, scope, entries);
        }

        MarkMinMaxValues(entries);

        return entries;
    }

    /// <summary>
    /// A resource's search parameter can have multiple values (e.g. multiple HumanName entries for
    /// Patient.name). This marks which of those values is the min and which is the max for each
    /// distinct search parameter, so a compiled sort can seek directly against IsMin/IsMax-flagged
    /// rows instead of aggregating at query time. Ported from microsoft/fhir-server's
    /// ResourceWrapperFactory.ExtractMinAndMaxValues -- see
    /// docs/superpowers/plans/2026-07-18-search-indexer-min-max-flags.md's Global Constraints for the
    /// exact source method this mirrors.
    /// </summary>
    internal static void MarkMinMaxValues(IReadOnlyCollection<SearchIndexEntry> searchIndices)
    {
        if (searchIndices.Count == 0)
        {
            return;
        }

        Dictionary<Uri, (ISupportSortSearchValue Min, ISupportSortSearchValue Max)> minMaxValues = null;

        if (searchIndices is List<SearchIndexEntry> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                UpdateMinMax(list[i], ref minMaxValues);
            }
        }
        else
        {
            foreach (SearchIndexEntry currentEntry in searchIndices)
            {
                UpdateMinMax(currentEntry, ref minMaxValues);
            }
        }

        if (minMaxValues == null)
        {
            return;
        }

        foreach ((ISupportSortSearchValue min, ISupportSortSearchValue max) in minMaxValues.Values)
        {
            min.IsMin = true;
            max.IsMax = true;
        }
    }

    private static void UpdateMinMax(
        SearchIndexEntry currentEntry,
        ref Dictionary<Uri, (ISupportSortSearchValue Min, ISupportSortSearchValue Max)> minMaxValues)
    {
        if (currentEntry.Value is not ISupportSortSearchValue currentValue)
        {
            return;
        }

        if (currentEntry.SearchParameter.SortStatus == SortParameterStatus.Disabled)
        {
            return;
        }

        minMaxValues ??= new Dictionary<Uri, (ISupportSortSearchValue Min, ISupportSortSearchValue Max)>();

        ref (ISupportSortSearchValue Min, ISupportSortSearchValue Max) bounds =
            ref CollectionsMarshal.GetValueRefOrAddDefault(minMaxValues, currentEntry.SearchParameter.Url, out bool exists);

        if (!exists)
        {
            bounds = (currentValue, currentValue);
            return;
        }

        if (currentValue.CompareTo(bounds.Min, ComparisonRange.Min) < 0)
        {
            bounds.Min = currentValue;
        }

        if (currentValue.CompareTo(bounds.Max, ComparisonRange.Max) > 0)
        {
            bounds.Max = currentValue;
        }
    }

    private void ProcessCompositeSearchParameter(
        SearchParameterInfo searchParameter,
        IElement resource,
        EvaluationContext context,
        ExtractionScope scope,
        List<SearchIndexEntry> entries)
    {
        Debug.Assert(searchParameter?.Type == SearchParamType.Composite, "The search parameter must be composite.");

        int parameterCheckpoint = entries.Count;
        try
        {
            IEnumerable<IElement> rootObjects = resource.Select(searchParameter.Expression, context);
            if (rootObjects is IReadOnlyList<IElement> rootList)
            {
                for (int i = 0; i < rootList.Count; i++)
                {
                    AppendCompositeEntry(searchParameter, rootList[i], context, scope, entries);
                }
            }
            else
            {
                foreach (IElement rootObject in rootObjects)
                {
                    AppendCompositeEntry(searchParameter, rootObject, context, scope, entries);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SearchIndexingException)
        {
            throw;
        }
        catch (Exception ex)
        {
            RollbackEntries(entries, parameterCheckpoint);
            string url = searchParameter.Url.ToString();
            LogEvaluationFailure(ex, searchParameter.Expression, resource.InstanceType, url, scope);
            ThrowIfStrict(scope, url, EvaluationStage, ex);
        }
    }

    private void AppendCompositeEntry(
        SearchParameterInfo searchParameter,
        IElement rootObject,
        EvaluationContext context,
        ExtractionScope scope,
        List<SearchIndexEntry> entries)
    {
        int numberOfComponents = searchParameter.Component.Count;
        IReadOnlyList<ISearchValue>[] componentValues = null;

        // For each object extracted from the expression, we will need to evaluate each component.
        for (int i = 0; i < numberOfComponents; i++)
        {
            SearchParameterComponentInfo component = searchParameter.Component[i];
            SearchParameterInfo componentSearchParameterDefinition = component.ResolvedSearchParameter;

            if (componentSearchParameterDefinition == null)
            {
                Log.ComponentNullResolvedSearchParameter(_logger, i, searchParameter.Code);
                return;
            }

            if (string.IsNullOrEmpty(component.Expression))
            {
                Log.ComponentNullOrEmptyExpression(_logger, i, searchParameter.Code);
                return;
            }

            List<ISearchValue> extractedComponentValues = ExtractCompositeComponentSearchValues(
                componentSearchParameterDefinition,
                rootObject,
                component.Expression,
                context,
                scope);

            if (extractedComponentValues == null || extractedComponentValues.Count == 0)
            {
                return;
            }

            componentValues ??= new IReadOnlyList<ISearchValue>[numberOfComponents];
            componentValues[i] = extractedComponentValues;
        }

        if (componentValues != null)
        {
            entries.Add(new SearchIndexEntry(searchParameter, new CompositeIndexSearchValue(componentValues)));
        }
    }

    private void ProcessNonCompositeSearchParameter(
        SearchParameterInfo searchParameter,
        IElement resource,
        EvaluationContext context,
        ExtractionScope scope,
        List<SearchIndexEntry> entries)
    {
        EnsureArg.IsNotNull(searchParameter, nameof(searchParameter));
        Debug.Assert(searchParameter.Type != SearchParamType.Composite, "The search parameter must be non-composite.");

        if (string.IsNullOrWhiteSpace(searchParameter.Expression))
        {
            return;
        }

        string fhirPathExpression = searchParameter.Expression;
        IReadOnlyList<string> allowedReferenceResourceTypes = searchParameter.TargetResourceTypes;
        bool filterTargetTypes = searchParameter.Type == SearchParamType.Reference && allowedReferenceResourceTypes?.Count > 0;
        string singleAllowedReferenceType = searchParameter.Type == SearchParamType.Reference && allowedReferenceResourceTypes?.Count == 1
            ? allowedReferenceResourceTypes[0]
            : null;

        int parameterCheckpoint = entries.Count;
        try
        {
            IEnumerable<IElement> extractedValues = resource.Select(fhirPathExpression, context);
            if (extractedValues is IReadOnlyList<IElement> extractedList)
            {
                for (int i = 0; i < extractedList.Count; i++)
                {
                    ConvertNonCompositeElement(
                        searchParameter,
                        extractedList[i],
                        filterTargetTypes,
                        allowedReferenceResourceTypes,
                        singleAllowedReferenceType,
                        fhirPathExpression,
                        scope,
                        entries);
                }
            }
            else
            {
                foreach (IElement extractedValue in extractedValues)
                {
                    ConvertNonCompositeElement(
                        searchParameter,
                        extractedValue,
                        filterTargetTypes,
                        allowedReferenceResourceTypes,
                        singleAllowedReferenceType,
                        fhirPathExpression,
                        scope,
                        entries);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SearchIndexingException)
        {
            throw;
        }
        catch (Exception ex)
        {
            RollbackEntries(entries, parameterCheckpoint);
            string url = searchParameter.Url.ToString();
            LogEvaluationFailure(ex, fhirPathExpression, resource.InstanceType, url, scope);
            ThrowIfStrict(scope, url, EvaluationStage, ex);
        }
    }

    private void ConvertNonCompositeElement(
        SearchParameterInfo searchParameter,
        IElement extractedValue,
        bool filterTargetTypes,
        IReadOnlyList<string> allowedReferenceResourceTypes,
        string singleAllowedReferenceType,
        string fhirPathExpression,
        ExtractionScope scope,
        List<SearchIndexEntry> entries)
    {
        // STU3 reference expressions can point to multi-type elements without target-type filtering
        // in the expression itself; restrict ResourceReference targets here.
        if (filterTargetTypes &&
            extractedValue.InstanceType != null &&
            extractedValue.InstanceType.Equals("ResourceReference", StringComparison.OrdinalIgnoreCase) &&
            !MatchesAllowedTargetResourceType(extractedValue, allowedReferenceResourceTypes))
        {
            return;
        }

        if (string.IsNullOrEmpty(extractedValue.InstanceType))
        {
            Log.SkippingElementNullOrEmptyInstanceType(_logger, searchParameter.Url.ToString(), scope.GetResourceIdentity());
            return;
        }

        if (!_fhirElementTypeConverterManager.TryGetConverter(
                extractedValue.InstanceType,
                GetSearchValueTypeForSearchParamType(searchParameter.Type),
                out IElementToSearchValueConverter converter))
        {
            Log.FhirElementTypeNotSupported(_logger, extractedValue.InstanceType, searchParameter.Url.ToString());
            return;
        }

        int converterCheckpoint = entries.Count;
        try
        {
            IEnumerable<ISearchValue> converted = converter.ConvertTo(extractedValue);
            if (converted == null)
            {
                return;
            }

            if (converted is IReadOnlyList<ISearchValue> convertedList)
            {
                for (int i = 0; i < convertedList.Count; i++)
                {
                    AppendNonCompositeSearchValue(searchParameter, convertedList[i], singleAllowedReferenceType, entries);
                }
            }
            else
            {
                foreach (ISearchValue searchValue in converted)
                {
                    AppendNonCompositeSearchValue(searchParameter, searchValue, singleAllowedReferenceType, entries);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsExpectedEvaluationFailure(ex))
        {
            RollbackEntries(entries, converterCheckpoint);
            string url = searchParameter.Url.ToString();
            Log.ConverterFailed(_logger, ex.GetType().Name, converter.GetType().Name, LogSafeText.Sanitize(fhirPathExpression)!, url, scope.GetResourceIdentity());
            ThrowIfStrict(scope, url, ConversionStage, ex);
        }
        catch (Exception ex)
        {
            RollbackEntries(entries, converterCheckpoint);
            string url = searchParameter.Url.ToString();
            Log.UnexpectedConverterFailure(_logger, ex.GetType().Name, LogSafeText.DescribeWithoutMessages(ex), converter.GetType().Name, LogSafeText.Sanitize(fhirPathExpression)!, url, scope.GetResourceIdentity());
            ThrowIfStrict(scope, url, ConversionStage, ex);
        }
    }

    private List<ISearchValue> ExtractCompositeComponentSearchValues(
        SearchParameterInfo componentDefinition,
        IElement element,
        string fhirPathExpression,
        EvaluationContext context,
        ExtractionScope scope)
    {
        List<ISearchValue> results = null;
        IReadOnlyList<string> allowedReferenceResourceTypes = componentDefinition.TargetResourceTypes;

        try
        {
            IEnumerable<IElement> extractedValues = element.Select(fhirPathExpression, context);
            if (extractedValues is IReadOnlyList<IElement> extractedList)
            {
                for (int i = 0; i < extractedList.Count; i++)
                {
                    ConvertCompositeComponentElement(
                        componentDefinition,
                        extractedList[i],
                        allowedReferenceResourceTypes,
                        fhirPathExpression,
                        scope,
                        ref results);
                }
            }
            else
            {
                foreach (IElement extractedValue in extractedValues)
                {
                    ConvertCompositeComponentElement(
                        componentDefinition,
                        extractedValue,
                        allowedReferenceResourceTypes,
                        fhirPathExpression,
                        scope,
                        ref results);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SearchIndexingException)
        {
            throw;
        }
        catch (Exception ex)
        {
            string url = componentDefinition.Url.ToString();
            LogEvaluationFailure(ex, fhirPathExpression, element.InstanceType, url, scope);
            ThrowIfStrict(scope, url, EvaluationStage, ex);
            return null;
        }

        return results;
    }

    private void ConvertCompositeComponentElement(
        SearchParameterInfo componentDefinition,
        IElement extractedValue,
        IReadOnlyList<string> allowedReferenceResourceTypes,
        string fhirPathExpression,
        ExtractionScope scope,
        ref List<ISearchValue> results)
    {
        if (string.IsNullOrEmpty(extractedValue.InstanceType))
        {
            Log.SkippingElementNullOrEmptyInstanceType(_logger, componentDefinition.Url.ToString(), scope.GetResourceIdentity());
            return;
        }

        // Prefer the component definition type so indexing stays consistent with querying; fall back
        // to type inference only when no converter exists for that pair.
        SearchParamType? effectiveType = componentDefinition.Type;
        IElementToSearchValueConverter converter = null;

        if (effectiveType.HasValue)
        {
            _fhirElementTypeConverterManager.TryGetConverter(
                extractedValue.InstanceType,
                GetSearchValueTypeForSearchParamType(effectiveType),
                out converter);
        }

        if (converter == null)
        {
            effectiveType = InferSearchParamTypeFromFhirType(extractedValue.InstanceType);

            if (!effectiveType.HasValue)
            {
                Log.CannotInferSearchParamType(_logger, extractedValue.InstanceType, componentDefinition.Url.ToString());
                return;
            }

            if (!_fhirElementTypeConverterManager.TryGetConverter(
                extractedValue.InstanceType,
                GetSearchValueTypeForSearchParamType(effectiveType),
                out converter))
            {
                Log.FhirElementTypeNotSupported(_logger, extractedValue.InstanceType, componentDefinition.Url.ToString());
                return;
            }
        }

        string singleAllowedReferenceType = effectiveType == SearchParamType.Reference && allowedReferenceResourceTypes?.Count == 1
            ? allowedReferenceResourceTypes[0]
            : null;

        int converterCheckpoint = results?.Count ?? 0;
        try
        {
            IEnumerable<ISearchValue> converted = converter.ConvertTo(extractedValue);
            if (converted == null)
            {
                return;
            }

            if (converted is IReadOnlyList<ISearchValue> convertedList)
            {
                for (int i = 0; i < convertedList.Count; i++)
                {
                    AppendCompositeSearchValue(convertedList[i], singleAllowedReferenceType, ref results);
                }
            }
            else
            {
                foreach (ISearchValue searchValue in converted)
                {
                    AppendCompositeSearchValue(searchValue, singleAllowedReferenceType, ref results);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsExpectedEvaluationFailure(ex))
        {
            RollbackEntries(results, converterCheckpoint);
            string url = componentDefinition.Url.ToString();
            Log.ConverterFailed(_logger, ex.GetType().Name, converter.GetType().Name, LogSafeText.Sanitize(fhirPathExpression)!, url, scope.GetResourceIdentity());
            ThrowIfStrict(scope, url, ConversionStage, ex);
        }
        catch (Exception ex)
        {
            RollbackEntries(results, converterCheckpoint);
            string url = componentDefinition.Url.ToString();
            Log.UnexpectedConverterFailure(_logger, ex.GetType().Name, LogSafeText.DescribeWithoutMessages(ex), converter.GetType().Name, LogSafeText.Sanitize(fhirPathExpression)!, url, scope.GetResourceIdentity());
            ThrowIfStrict(scope, url, ConversionStage, ex);
        }
    }

    private static bool MatchesAllowedTargetResourceType(IElement element, IReadOnlyList<string> allowedReferenceResourceTypes)
    {
        if (element.Scalar("reference") is not string reference)
        {
            return false;
        }

        for (int i = 0; i < allowedReferenceResourceTypes.Count; i++)
        {
            if (reference.Contains(allowedReferenceResourceTypes[i], StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void AppendNonCompositeSearchValue(
        SearchParameterInfo searchParameter,
        ISearchValue searchValue,
        string singleAllowedReferenceType,
        List<SearchIndexEntry> entries)
    {
        if (searchValue == null)
        {
            return;
        }

        if (singleAllowedReferenceType != null &&
            searchValue is ReferenceSearchValue rsr &&
            string.IsNullOrEmpty(rsr.ResourceType))
        {
            entries.Add(new SearchIndexEntry(searchParameter, new ReferenceSearchValue(rsr.Kind, rsr.BaseUri, singleAllowedReferenceType, rsr.ResourceId)));
            return;
        }

        entries.Add(new SearchIndexEntry(searchParameter, searchValue));
    }

    private static void AppendCompositeSearchValue(
        ISearchValue searchValue,
        string singleAllowedReferenceType,
        ref List<ISearchValue> results)
    {
        if (searchValue == null)
        {
            return;
        }

        ISearchValue valueToAdd = singleAllowedReferenceType != null &&
            searchValue is ReferenceSearchValue rsr &&
            string.IsNullOrEmpty(rsr.ResourceType)
            ? new ReferenceSearchValue(rsr.Kind, rsr.BaseUri, singleAllowedReferenceType, rsr.ResourceId)
            : searchValue;

        if (!valueToAdd.IsValidAsCompositeComponent)
        {
            return;
        }

        results ??= [];
        results.Add(valueToAdd);
    }

    private static void RollbackEntries<T>(List<T> entries, int checkpoint)
    {
        if (entries != null && entries.Count > checkpoint)
        {
            entries.RemoveRange(checkpoint, entries.Count - checkpoint);
        }
    }

    private void LogEvaluationFailure(
        Exception ex,
        string fhirPathExpression,
        string elementType,
        string searchParameterDefinitionUrl,
        ExtractionScope scope)
    {
        if (IsExpectedEvaluationFailure(ex))
            Log.FailedToExtractValues(_logger, ex.GetType().Name, LogSafeText.Sanitize(fhirPathExpression)!, elementType, searchParameterDefinitionUrl, scope.GetResourceIdentity());
        else
            Log.UnexpectedExtractionFailure(_logger, ex.GetType().Name, LogSafeText.DescribeWithoutMessages(ex), LogSafeText.Sanitize(fhirPathExpression)!, elementType, searchParameterDefinitionUrl, scope.GetResourceIdentity());
    }

    /// <summary>
    /// Infers the appropriate SearchParamType from a FHIR element type.
    /// This is used for composite components where the component definition's type may not match
    /// the actual extracted value's type due to FHIR spec inconsistencies.
    /// </summary>
    internal static SearchParamType? InferSearchParamTypeFromFhirType(string fhirType)
    {
        return fhirType switch
        {
            // Reference types
            "Reference" or "ResourceReference" => SearchParamType.Reference,

            // Token types
            "code" or "codeOfT" or "System.Code" or "Coding" or "CodeableConcept" or "Identifier"
                or "ContactPoint" or "boolean" or "id" => SearchParamType.Token,

            // String types
            "string" or "HumanName" or "Address" or "markdown" => SearchParamType.String,

            // Number types
            "integer" or "decimal" => SearchParamType.Number,

            // Date types
            "date" or "dateTime" or "instant" or "Period" or "Timing" => SearchParamType.Date,

            // Quantity types
            "Quantity" or "Money" or "Range" => SearchParamType.Quantity,

            // Uri types
            "uri" or "url" or "canonical" or "oid" => SearchParamType.Uri,

            // CodeableReference can be either token or reference depending on context
            // Default to token for composite components as it's more common
            "CodeableReference" => SearchParamType.Token,

            // Unknown type - return null to indicate we can't infer
            _ => null
        };
    }

    /// <summary>
    /// Thrown from inside a catch block; outer extraction catches rethrow <see cref="SearchIndexingException"/>
    /// without rolling back or re-logging so strict failures propagate unchanged.
    /// </summary>
    private static void ThrowIfStrict(ExtractionScope scope, string searchParameterDefinitionUrl, string stage, Exception failure)
    {
        if (scope.Options.FailureMode == SearchIndexingFailureMode.ThrowOnFailure)
            throw new SearchIndexingException(searchParameterDefinitionUrl, scope.ResourceType, stage, failure);
    }

    /// <summary>
    /// True for FHIRPath evaluation failures the write path is expected to see against real-world data
    /// or custom search parameters: a bad literal, an unsupported/not-yet-implemented function, or any
    /// other expression-level rejection defined by <see cref="FhirPathEvaluationException"/>. Also true
    /// for the exception types a bad literal or a malformed custom expression actually surfaces as
    /// today: <see cref="FormatException"/> (e.g. <c>PartialDateTime.Parse</c> on a <c>Timing.event</c>
    /// that fails, or <c>FhirPathParser</c> failing to tokenize/parse an expression), <see cref="ArgumentException"/>
    /// (e.g. an empty custom search parameter expression). A numeric literal outside the target type's range
    /// is a <see cref="FormatException"/> from the parser, and math overflow evaluates to empty, so no
    /// <see cref="OverflowException"/> is expected. False for anything else - a <see cref="NullReferenceException"/>
    /// or <see cref="InvalidCastException"/> reaching an indexing catch block means the indexer or a converter
    /// has a bug, not that the data or the expression was bad, and must not be logged the same way.
    /// </summary>
    /// <remarks>
    /// <see cref="ArgumentNullException"/> and <see cref="ArgumentOutOfRangeException"/> are excluded even
    /// though both derive from <see cref="ArgumentException"/>, because in this codebase they carry the
    /// opposite meaning. <c>FhirElementToSearchValueConverter&lt;T&gt;.ConvertTo</c> throws
    /// <see cref="ArgumentOutOfRangeException"/> when the converter manager hands it an element whose
    /// <c>InstanceType</c> it does not declare, and <c>NumberSearchValue</c>/<c>QuantitySearchValue</c>
    /// throw <see cref="ArgumentNullException"/> when constructed with no bounds at all. Both are dispatch
    /// or construction defects, which is exactly what the Error tier exists to surface. Matching the base
    /// type swept them into the Warning tier alongside a malformed patient date, inverting the distinction
    /// this predicate was added to draw.
    /// </remarks>
    private static bool IsExpectedEvaluationFailure(Exception ex) =>
        ex is FhirPathEvaluationException or NotSupportedException or FormatException
        || (ex is ArgumentException and not (ArgumentNullException or ArgumentOutOfRangeException));

    /// <summary>
    /// Builds the "ResourceType/id" label the indexing warnings are tagged with.
    /// <para>
    /// Read through <see cref="IElement.Children"/> rather than a FHIRPath expression on purpose: this label
    /// exists to describe evaluation failures, so resolving it must not re-enter the evaluator that just
    /// failed, and must not become a new way for indexing to throw.
    /// </para>
    /// </summary>
    private static string DescribeResource(IElement resource)
    {
        IReadOnlyList<IElement> idElements = resource.Children("id");
        string id = idElements.Count > 0 ? idElements[0]?.Value?.ToString() : null;

        return string.IsNullOrEmpty(id) ? $"{resource.InstanceType}/(no id)" : $"{resource.InstanceType}/{id}";
    }

    internal static Type GetSearchValueTypeForSearchParamType(SearchParamType? searchParamType)
    {
        switch (searchParamType)
        {
            case SearchParamType.Number:
                return typeof(NumberSearchValue);
            case SearchParamType.Date:
                return typeof(DateTimeSearchValue);
            case SearchParamType.String:
                return typeof(StringSearchValue);
            case SearchParamType.Token:
                return typeof(TokenSearchValue);
            case SearchParamType.Reference:
                return typeof(ReferenceSearchValue);
            case SearchParamType.Composite:
                return typeof(CompositeIndexSearchValue);
            case SearchParamType.Quantity:
                return typeof(QuantitySearchValue);
            case SearchParamType.Uri:
                return typeof(UriSearchValue);
            case SearchParamType.Special:
                return typeof(StringSearchValue);
            default:
                throw new ArgumentOutOfRangeException(nameof(searchParamType), searchParamType, null);
        }
    }

    /// <param name="Resource">The resource being indexed; identity is formatted lazily on failure paths.</param>
    /// <param name="Options">This call's failure handling.</param>
    private readonly record struct ExtractionScope(IElement Resource, SearchExtractionOptions Options)
    {
        public string ResourceType => Resource.InstanceType;

        public string GetResourceIdentity() => DescribeResource(Resource);
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = "Component {ComponentIndex} of composite search parameter '{SearchParameterCode}' has null ResolvedSearchParameter. Skipping this composite value.")]
        public static partial void ComponentNullResolvedSearchParameter(ILogger logger, int componentIndex, string searchParameterCode);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Component {ComponentIndex} of composite search parameter '{SearchParameterCode}' has null or empty Expression. Skipping this composite value.")]
        public static partial void ComponentNullOrEmptyExpression(ILogger logger, int componentIndex, string searchParameterCode);

        // Logged by exception type: an evaluation error's message can quote values from the resource.
        [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to extract the values using '{FhirPathExpression}' against '{ElementType}' for search parameter '{SearchParameterUrl}' on resource '{ResourceIdentity}' ({ExceptionType}).")]
        public static partial void FailedToExtractValues(ILogger logger, string exceptionType, string fhirPathExpression, string elementType, string searchParameterUrl, string resourceIdentity);

        // Logged by exception type and stack only: the message can quote values from the resource.
        [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error extracting values using '{FhirPathExpression}' against '{ElementType}' for search parameter '{SearchParameterUrl}' on resource '{ResourceIdentity}' ({ExceptionType}). This is not an expected FHIRPath evaluation failure and likely indicates a bug in the indexer or evaluator. Detail: {ExceptionDetail}")]
        public static partial void UnexpectedExtractionFailure(ILogger logger, string exceptionType, string exceptionDetail, string fhirPathExpression, string elementType, string searchParameterUrl, string resourceIdentity);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Skipping element with null or empty InstanceType for search parameter '{SearchParameterUrl}' on resource '{ResourceIdentity}' during search indexing.")]
        public static partial void SkippingElementNullOrEmptyInstanceType(ILogger logger, string searchParameterUrl, string resourceIdentity);

        // Logged by exception type: a converter's message can quote the value it could not read (a malformed date).
        [LoggerMessage(Level = LogLevel.Warning, Message = "Converter '{ConverterType}' failed on a value extracted by '{FhirPathExpression}' for search parameter '{SearchParameterUrl}' on resource '{ResourceIdentity}' ({ExceptionType}). Skipping this value.")]
        public static partial void ConverterFailed(ILogger logger, string exceptionType, string converterType, string fhirPathExpression, string searchParameterUrl, string resourceIdentity);

        // Logged by exception type and stack only: the message can quote the value being converted.
        [LoggerMessage(Level = LogLevel.Error, Message = "Converter '{ConverterType}' raised an unexpected error on a value extracted by '{FhirPathExpression}' for search parameter '{SearchParameterUrl}' on resource '{ResourceIdentity}' ({ExceptionType}). This is not an expected evaluation failure and likely indicates a defect in the converter. Skipping this value. Detail: {ExceptionDetail}")]
        public static partial void UnexpectedConverterFailure(ILogger logger, string exceptionType, string exceptionDetail, string converterType, string fhirPathExpression, string searchParameterUrl, string resourceIdentity);

        [LoggerMessage(Level = LogLevel.Warning, Message = "The FHIR element '{ElementType}' is not supported for search parameter '{SearchParameterUrl}'.")]
        public static partial void FhirElementTypeNotSupported(ILogger logger, string elementType, string searchParameterUrl);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot infer SearchParamType from FHIR element type '{FhirElementType}' for composite component of search parameter '{SearchParameterUrl}'. Skipping this value.")]
        public static partial void CannotInferSearchParamType(ILogger logger, string fhirElementType, string searchParameterUrl);
    }
}
