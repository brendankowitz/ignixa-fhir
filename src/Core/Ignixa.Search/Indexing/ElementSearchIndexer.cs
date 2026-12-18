// -------------------------------------------------------------------------------------------------
// Copyright (c) Microsoft Corporation.All rights reserved.
// Licensed under the MIT License (MIT).See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics;
using System.Runtime.InteropServices;
using EnsureThat;
using Ignixa.FhirPath;
using Microsoft.Extensions.Logging;
using Ignixa.Specification.ValueSets.Normative;
using Ignixa.FhirPath.Evaluation;
using Ignixa.Search.Definition;
using Ignixa.Search.Indexing.Converters;
using Ignixa.Search.Indexing.SearchValues;
using Ignixa.Search.Models;
using Ignixa.Abstractions;

namespace Ignixa.Search.Indexing;

/// <summary>
/// Provides a mechanism to create search indices.
/// </summary>
public partial class ElementSearchIndexer : IPolicySearchIndexer
{
    private readonly IElementToSearchValueConverterManager _fhirElementTypeConverterManager;
    private readonly ILogger<ElementSearchIndexer> _logger;
    private readonly Func<string, IElement> _resolveReference;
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
        _resolveReference = referenceToElementResolver.Resolve;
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
        // expression the indexer evaluates, and default extraction logs and continues,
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
        // RootResource is set with Resource so Select does not clone the context for every expression. It also
        // makes %rootResource, resolve() and getResourceKey() in a composite component expression see this
        // resource rather than the composite's root element.
        var context = new FhirEvaluationContext
        {
            ElementResolver = _resolveReference,
            Resource = resource,
            RootResource = resource
        };

        IEnumerable<SearchParameterInfo> searchParameters = _searchParameterDefinitionManager.GetSearchParameters(resource.InstanceType);

        foreach (SearchParameterInfo searchParameter in searchParameters)
        {
            // Intrinsic parameters are read from the resource record itself, so no index entry is emitted.
            if (IntrinsicSearchParameters.IsIntrinsicCode(searchParameter.Code))
                continue;

            var scope = new ExtractionScope(searchParameter, resource, options);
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
    internal static void MarkMinMaxValues(IReadOnlyList<SearchIndexEntry> searchIndices)
    {
        // SearchParameterInfo groups by canonical URL, or by code, type and expression for local definitions.
        Dictionary<SearchParameterInfo, (ISupportSortSearchValue Min, ISupportSortSearchValue Max)> bounds = null;

        for (int i = 0; i < searchIndices.Count; i++)
        {
            SearchIndexEntry currentEntry = searchIndices[i];
            if (currentEntry.Value is not ISupportSortSearchValue currentValue
                || currentEntry.SearchParameter.SortStatus == SortParameterStatus.Disabled)
            {
                continue;
            }

            bounds ??= new();
            ref (ISupportSortSearchValue Min, ISupportSortSearchValue Max) parameterBounds =
                ref CollectionsMarshal.GetValueRefOrAddDefault(bounds, currentEntry.SearchParameter, out bool exists);

            if (!exists)
            {
                parameterBounds = (currentValue, currentValue);
                continue;
            }

            if (currentValue.CompareTo(parameterBounds.Min, ComparisonRange.Min) < 0)
            {
                parameterBounds.Min = currentValue;
            }

            if (currentValue.CompareTo(parameterBounds.Max, ComparisonRange.Max) > 0)
            {
                parameterBounds.Max = currentValue;
            }
        }

        if (bounds is null)
        {
            return;
        }

        foreach ((ISupportSortSearchValue min, ISupportSortSearchValue max) in bounds.Values)
        {
            min.IsMin = true;
            max.IsMax = true;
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

        IReadOnlyList<IElement> rootObjects = SelectOrLog(
            resource, searchParameter.Expression, context, searchParameter.DiagnosticIdentifier, scope);

        for (int i = 0; i < rootObjects.Count; i++)
        {
            IReadOnlyList<ISearchValue>[] componentValues = ExtractCompositeComponents(searchParameter, rootObjects[i], context, scope);
            if (componentValues != null)
                entries.Add(new SearchIndexEntry(searchParameter, new CompositeIndexSearchValue(componentValues)));
        }
    }

    /// <summary>
    /// Evaluates every component against one object the composite's expression selected. Returns null when a
    /// component is unresolved or has no value valid as a composite component, because then the object is not indexed.
    /// </summary>
    private IReadOnlyList<ISearchValue>[] ExtractCompositeComponents(
        SearchParameterInfo searchParameter,
        IElement rootObject,
        EvaluationContext context,
        ExtractionScope scope)
    {
        int numberOfComponents = searchParameter.Component.Count;
        var componentValues = new IReadOnlyList<ISearchValue>[numberOfComponents];

        for (int i = 0; i < numberOfComponents; i++)
        {
            SearchParameterComponentInfo component = searchParameter.Component[i];
            SearchParameterInfo componentSearchParameterDefinition = component.ResolvedSearchParameter;

            if (componentSearchParameterDefinition == null)
            {
                Log.ComponentNullResolvedSearchParameter(_logger, i, searchParameter.Code);
                return null;
            }

            if (string.IsNullOrEmpty(component.Expression))
            {
                Log.ComponentNullOrEmptyExpression(_logger, i, searchParameter.Code);
                return null;
            }

            IReadOnlyList<ISearchValue> extractedComponentValues = ExtractCompositeComponentSearchValues(
                componentSearchParameterDefinition,
                rootObject,
                component.Expression,
                context,
                scope);

            if (extractedComponentValues.Count == 0)
                return null;

            componentValues[i] = extractedComponentValues;
        }

        return componentValues;
    }

    private void ProcessNonCompositeSearchParameter(
        SearchParameterInfo searchParameter,
        IElement resource,
        EvaluationContext context,
        ExtractionScope scope,
        List<SearchIndexEntry> entries)
    {
        Debug.Assert(searchParameter.Type != SearchParamType.Composite, "The search parameter must be non-composite.");

        // Skip indexing for search parameters with empty or whitespace expressions
        if (string.IsNullOrWhiteSpace(searchParameter.Expression))
            return;

        string searchParameterDefinitionUrl = searchParameter.DiagnosticIdentifier;
        IReadOnlyList<string> referenceTargetTypes = searchParameter.Type == SearchParamType.Reference && searchParameter.TargetResourceTypes?.Count > 0
            ? searchParameter.TargetResourceTypes
            : null;

        // TODO: The expression for reference search parameters in Stu3 has issues.
        // The reference search parameter could be pointing to an element that can be multiple types. For example,
        // the Appointment.participant.actor can be type of Patient, Practitioner, Related Person, Location, and so on.
        // Some search parameter could refer to this property but restrict to certain types. For example,
        // Appointment's location search parameter is returned only when Appointment.participant.actor is Location element.
        // The Stu3 expressions don't have this restriction so everything is being returned. This is addressed in R4 release (see
        // http://community.fhir.org/t/expression-seems-incorrect-for-reference-search-parameter-thats-only-applicable-to-certain-types/916/2).
        // Therefore, for now, we will need to compare the reference value itself (which can be internal or external references), and restrict
        // the values ourselves. Reading the reference is evaluation, so the filter runs inside SelectOrLog.
        IReadOnlyList<IElement> extractedValues = SelectOrLog(
            resource, searchParameter.Expression, context, searchParameterDefinitionUrl, scope, referenceTargetTypes);

        // For references, if the type is not specified in the reference string, we can set the type on the search value because
        // in this case it can only be of one type.
        string singleAllowedResourceType = referenceTargetTypes?.Count == 1 ? referenceTargetTypes[0] : null;

        for (int i = 0; i < extractedValues.Count; i++)
        {
            IElement extractedValue = extractedValues[i];
            if (string.IsNullOrEmpty(extractedValue.InstanceType))
            {
                Log.SkippingElementNullOrEmptyInstanceType(_logger, searchParameterDefinitionUrl, scope.ResourceIdentity);
                continue;
            }

            if (!_fhirElementTypeConverterManager.TryGetConverter(extractedValue.InstanceType, GetSearchValueTypeForSearchParamType(searchParameter.Type), out IElementToSearchValueConverter converter))
            {
                Log.FhirElementTypeNotSupported(_logger, extractedValue.InstanceType, searchParameterDefinitionUrl);
                continue;
            }

            IReadOnlyList<ISearchValue> searchValues = ConvertOrLog(converter, extractedValue, searchParameter.Expression, searchParameterDefinitionUrl, scope);
            for (int j = 0; j < searchValues.Count; j++)
            {
                ISearchValue searchValue = WithSingleAllowedResourceType(searchValues[j], singleAllowedResourceType);
                if (searchValue != null)
                    entries.Add(new SearchIndexEntry(searchParameter, searchValue));
            }
        }
    }

    /// <summary>
    /// Returns the component's values that are valid as composite components.
    /// </summary>
    private IReadOnlyList<ISearchValue> ExtractCompositeComponentSearchValues(
        SearchParameterInfo componentDefinition,
        IElement element,
        string fhirPathExpression,
        EvaluationContext context,
        ExtractionScope scope)
    {
        // Use the component definition type to determine the search value type.
        // This ensures consistency between indexing and querying.
        // Only fall back to type inference if the definition type doesn't work.

        string searchParameterDefinitionUrl = componentDefinition.DiagnosticIdentifier;
        IReadOnlyList<string> allowedReferenceResourceTypes = componentDefinition.TargetResourceTypes;
        List<ISearchValue> results = null;

        IReadOnlyList<IElement> extractedValues = SelectOrLog(element, fhirPathExpression, context, searchParameterDefinitionUrl, scope);

        for (int i = 0; i < extractedValues.Count; i++)
        {
            IElement extractedValue = extractedValues[i];
            if (string.IsNullOrEmpty(extractedValue.InstanceType))
            {
                Log.SkippingElementNullOrEmptyInstanceType(_logger, searchParameterDefinitionUrl, scope.ResourceIdentity);
                continue;
            }

            // First, try using the component definition type (preferred approach)
            SearchParamType? effectiveType = componentDefinition.Type;
            IElementToSearchValueConverter converter = null;

            if (effectiveType.HasValue)
            {
                _fhirElementTypeConverterManager.TryGetConverter(
                    extractedValue.InstanceType,
                    GetSearchValueTypeForSearchParamType(effectiveType),
                    out converter);
            }

            // If the definition type didn't work, fall back to type inference
            // This handles edge cases like DocumentReference "relationship" parameter
            if (converter == null)
            {
                effectiveType = InferSearchParamTypeFromFhirType(extractedValue.InstanceType);

                if (!effectiveType.HasValue)
                {
                    Log.CannotInferSearchParamType(_logger, extractedValue.InstanceType, searchParameterDefinitionUrl);
                    continue;
                }

                if (!_fhirElementTypeConverterManager.TryGetConverter(
                    extractedValue.InstanceType,
                    GetSearchValueTypeForSearchParamType(effectiveType),
                    out converter))
                {
                    Log.FhirElementTypeNotSupported(_logger, extractedValue.InstanceType, searchParameterDefinitionUrl);
                    continue;
                }
            }

            // For reference components with a single allowed resource type, set the type if not specified
            string singleAllowedResourceType = effectiveType == SearchParamType.Reference && allowedReferenceResourceTypes?.Count == 1
                ? allowedReferenceResourceTypes[0]
                : null;

            IReadOnlyList<ISearchValue> searchValues = ConvertOrLog(converter, extractedValue, fhirPathExpression, searchParameterDefinitionUrl, scope);
            for (int j = 0; j < searchValues.Count; j++)
            {
                ISearchValue searchValue = WithSingleAllowedResourceType(searchValues[j], singleAllowedResourceType);
                if (searchValue is { IsValidAsCompositeComponent: true })
                    (results ??= []).Add(searchValue);
            }
        }

        return (IReadOnlyList<ISearchValue>)results ?? [];
    }

    /// <summary>
    /// A reference that names no resource type can only point at <paramref name="singleAllowedResourceType"/>
    /// when the parameter allows exactly one, so the value is indexed with that type.
    /// </summary>
    private static ISearchValue WithSingleAllowedResourceType(ISearchValue searchValue, string singleAllowedResourceType) =>
        singleAllowedResourceType != null && searchValue is ReferenceSearchValue { ResourceType: null or "" } reference
            ? new ReferenceSearchValue(reference.Kind, reference.BaseUri, singleAllowedResourceType, reference.ResourceId)
            : searchValue;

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
    /// Evaluates <paramref name="fhirPathExpression"/>, keeps the references that can point at one of
    /// <paramref name="referenceTargetTypes"/> and, unless <paramref name="scope"/> is strict, contains anything either
    /// throws to the one search parameter being extracted.
    /// <para>
    /// Materialized inside the try: <c>Select</c> returns a lazy enumerable, so enumerating it outside would raise
    /// evaluation errors past this catch and fail the whole write.
    /// </para>
    /// </summary>
    private IReadOnlyList<IElement> SelectOrLog(
        IElement element,
        string fhirPathExpression,
        EvaluationContext context,
        string searchParameterDefinitionUrl,
        ExtractionScope scope,
        IReadOnlyList<string> referenceTargetTypes = null)
    {
        try
        {
            IEnumerable<IElement> selected = element.Select(fhirPathExpression, context);
            return referenceTargetTypes is null ? Materialize(selected) : KeepAllowedReferenceTargets(selected, referenceTargetTypes);
        }
        catch (Exception ex) when (!ExceptionFilters.IsHostFailure(ex))
        {
            if (IsExpectedEvaluationFailure(ex))
                Log.FailedToExtractValues(_logger, ex.GetType().Name, LogSafeText.Sanitize(fhirPathExpression)!, element.InstanceType, searchParameterDefinitionUrl, scope.ResourceIdentity);
            else
                Log.UnexpectedExtractionFailure(_logger, ex.GetType().Name, LogSafeText.DescribeWithoutMessages(ex), LogSafeText.Sanitize(fhirPathExpression)!, element.InstanceType, searchParameterDefinitionUrl, scope.ResourceIdentity);

            ThrowIfStrict(scope, SearchIndexingException.EvaluationStage, ex);
            return [];
        }
    }

    /// <summary>
    /// Runs a converter and, unless <paramref name="scope"/> is strict, contains anything it throws to the one value
    /// being converted.
    /// <para>
    /// Converters are free to return a lazy sequence - several are <c>yield</c> iterators, so no conversion
    /// work happens until the caller enumerates. That enumeration used to sit outside the try guarding
    /// <c>element.Select</c>, which meant a single malformed literal (a <c>Timing.event</c> that
    /// <c>PartialDateTime.Parse</c> rejects, say) escaped the indexer and failed the entire create or update.
    /// Materializing here puts every converter, lazy or eager, inside this catch.
    /// </para>
    /// </summary>
    private IReadOnlyList<ISearchValue> ConvertOrLog(
        IElementToSearchValueConverter converter,
        IElement extractedValue,
        string fhirPathExpression,
        string searchParameterDefinitionUrl,
        ExtractionScope scope)
    {
        try
        {
            return Materialize(converter.ConvertTo(extractedValue));
        }
        catch (Exception ex) when (!ExceptionFilters.IsHostFailure(ex))
        {
            if (IsExpectedEvaluationFailure(ex))
                Log.ConverterFailed(_logger, ex.GetType().Name, converter.GetType().Name, LogSafeText.Sanitize(fhirPathExpression)!, searchParameterDefinitionUrl, scope.ResourceIdentity);
            else
                Log.UnexpectedConverterFailure(_logger, ex.GetType().Name, LogSafeText.DescribeWithoutMessages(ex), converter.GetType().Name, LogSafeText.Sanitize(fhirPathExpression)!, searchParameterDefinitionUrl, scope.ResourceIdentity);

            ThrowIfStrict(scope, SearchIndexingException.ConversionStage, ex);
            return [];
        }
    }

    /// <summary>
    /// A custom <see cref="IReadOnlyList{T}"/> can still throw on enumeration, so only an exact list or an array is
    /// reused; anything else is copied while the caller's catch still guards it.
    /// </summary>
    private static IReadOnlyList<T> Materialize<T>(IEnumerable<T> values) => values switch
    {
        List<T> list when list.GetType() == typeof(List<T>) => list,
        T[] array => array,
        null => [],
        _ => values.ToList(),
    };

    private static List<IElement> KeepAllowedReferenceTargets(IEnumerable<IElement> selected, IReadOnlyList<string> referenceTargetTypes)
    {
        var allowed = new List<IElement>();
        foreach (IElement candidate in selected)
        {
            if (!string.Equals(candidate.InstanceType, "ResourceReference", StringComparison.OrdinalIgnoreCase)
                || (candidate.Scalar("reference") is string reference && ContainsAny(reference, referenceTargetTypes)))
            {
                allowed.Add(candidate);
            }
        }

        return allowed;
    }

    private static bool ContainsAny(string reference, IReadOnlyList<string> resourceTypes)
    {
        for (int i = 0; i < resourceTypes.Count; i++)
        {
            if (reference.Contains(resourceTypes[i], StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Thrown from inside a catch block, never inside a try, so no containment catch in this class can swallow it.
    /// </summary>
    private static void ThrowIfStrict(ExtractionScope scope, string stage, Exception failure)
    {
        if (scope.Options.FailureMode == SearchIndexingFailureMode.ThrowOnFailure)
            throw new SearchIndexingException(scope.SearchParameter.DiagnosticIdentifier, scope.Resource.InstanceType, stage, failure);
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

    /// <param name="SearchParameter">
    /// The parameter being extracted, which a strict failure names. A composite component's failure names the composite,
    /// which declares the component expression; the component's definition only types its values.
    /// </param>
    /// <param name="Resource">The resource being indexed.</param>
    /// <param name="Options">This call's failure handling.</param>
    private readonly record struct ExtractionScope(SearchParameterInfo SearchParameter, IElement Resource, SearchExtractionOptions Options)
    {
        /// <summary>
        /// The "ResourceType/id" label every failure is logged with. Without it the logs name an expression and a type
        /// but not which resource carried them, so a resource left unindexed cannot be found again to reindex it.
        /// Built on demand because only failure and skip logs read it.
        /// </summary>
        public string ResourceIdentity => DescribeResource(Resource);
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
        [LoggerMessage(Level = LogLevel.Warning, Message = "Converter '{ConverterType}' failed on a value extracted by '{FhirPathExpression}' for search parameter '{SearchParameterUrl}' on resource '{ResourceIdentity}' ({ExceptionType}).")]
        public static partial void ConverterFailed(ILogger logger, string exceptionType, string converterType, string fhirPathExpression, string searchParameterUrl, string resourceIdentity);

        // Logged by exception type and stack only: the message can quote the value being converted.
        [LoggerMessage(Level = LogLevel.Error, Message = "Converter '{ConverterType}' raised an unexpected error on a value extracted by '{FhirPathExpression}' for search parameter '{SearchParameterUrl}' on resource '{ResourceIdentity}' ({ExceptionType}). This is not an expected evaluation failure and likely indicates a defect in the converter. Detail: {ExceptionDetail}")]
        public static partial void UnexpectedConverterFailure(ILogger logger, string exceptionType, string exceptionDetail, string converterType, string fhirPathExpression, string searchParameterUrl, string resourceIdentity);

        [LoggerMessage(Level = LogLevel.Warning, Message = "The FHIR element '{ElementType}' is not supported for search parameter '{SearchParameterUrl}'.")]
        public static partial void FhirElementTypeNotSupported(ILogger logger, string elementType, string searchParameterUrl);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot infer SearchParamType from FHIR element type '{FhirElementType}' for composite component of search parameter '{SearchParameterUrl}'. Skipping this value.")]
        public static partial void CannotInferSearchParamType(ILogger logger, string fhirElementType, string searchParameterUrl);
    }
}
