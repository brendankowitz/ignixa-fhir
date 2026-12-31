// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

namespace Ignixa.Search.Indexing;

/// <summary>
/// Thrown under <see cref="SearchIndexingFailureMode.ThrowOnFailure"/> when a search parameter fails to evaluate or
/// convert, so the resource would otherwise be stored without that parameter's entries.
/// </summary>
/// <remarks>
/// <see cref="Exception.Message"/> and the properties name the parameter, the resource type and the stage, never a
/// value from the resource. <see cref="Exception.InnerException"/> is the original failure, and its message can quote
/// resource values, so do not log or return it to a client. Cancellation and memory or stack exhaustion, including
/// inside an <see cref="AggregateException"/>, are never wrapped; an exhausted FHIRPath evaluation limit is.
/// </remarks>
public sealed class SearchIndexingException : Exception
{
    internal const string EvaluationStage = "Evaluation";
    internal const string ConversionStage = "Conversion";

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchIndexingException"/> class.
    /// </summary>
    /// <param name="searchParameterUrl">The canonical URL, or the code when a local definition has no URL.</param>
    /// <param name="resourceType">The type of the resource being indexed.</param>
    /// <param name="stage"><c>Evaluation</c> when the expression failed, <c>Conversion</c> when a selected value failed to convert.</param>
    /// <param name="innerException">The original failure.</param>
    public SearchIndexingException(string searchParameterUrl, string resourceType, string stage, Exception innerException)
        : base($"Search parameter '{searchParameterUrl}' failed during {stage} on a {resourceType} resource ({innerException?.GetType().Name}).", innerException)
    {
        ArgumentNullException.ThrowIfNull(innerException);
        SearchParameterUrl = searchParameterUrl;
        ResourceType = resourceType;
        Stage = stage;
    }

    /// <summary>
    /// Gets the failing parameter's canonical URL, or its code for a local definition without a URL. A failing composite
    /// component is reported as its composite.
    /// </summary>
    public string SearchParameterUrl { get; }

    /// <summary>
    /// Gets the type of the resource being indexed.
    /// </summary>
    public string ResourceType { get; }

    /// <summary>
    /// Gets <c>Evaluation</c> when the FHIRPath expression failed, or <c>Conversion</c> when a selected value failed to convert.
    /// </summary>
    public string Stage { get; }
}
