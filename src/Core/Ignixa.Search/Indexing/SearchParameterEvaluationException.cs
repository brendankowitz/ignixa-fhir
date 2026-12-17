// -------------------------------------------------------------------------------------------------
// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

using Ignixa.Models;
using Ignixa.Serialization.Abstractions;

namespace Ignixa.Search.Indexing;

/// <summary>
/// Thrown by <see cref="ElementSearchIndexer"/> when <see cref="SearchIndexingFailureBehavior.Throw"/> is enabled
/// and evaluating a search parameter's FHIRPath expression or converting an extracted element fails.
/// </summary>
public class SearchParameterEvaluationException : FhirException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SearchParameterEvaluationException"/> class.
    /// </summary>
    /// <param name="searchParameterCode">The code of the search parameter being evaluated.</param>
    /// <param name="searchParameterUrl">The canonical URL of the search parameter being evaluated, if available.</param>
    /// <param name="resourceType">The FHIR resource type being indexed.</param>
    /// <param name="expression">The FHIRPath expression that failed, if available.</param>
    /// <param name="innerException">The underlying evaluation or conversion exception.</param>
    /// <param name="componentSearchParameterUrl">The canonical URL of the composite component search parameter, if the failure occurred while evaluating a composite component.</param>
    public SearchParameterEvaluationException(
        string searchParameterCode,
        Uri? searchParameterUrl,
        string resourceType,
        string? expression,
        Exception innerException,
        Uri? componentSearchParameterUrl = null)
        : base(
            FormatMessage(searchParameterCode, searchParameterUrl, resourceType, componentSearchParameterUrl),
            innerException ?? throw new ArgumentNullException(nameof(innerException)))
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(searchParameterCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceType);

        SearchParameterCode = searchParameterCode;
        SearchParameterUrl = searchParameterUrl;
        ResourceType = resourceType;
        Expression = expression;
        ComponentSearchParameterUrl = componentSearchParameterUrl;

        Issues.Add(new OperationOutcomeIssue
        {
            SeverityCode = OperationOutcomeIssue.IssueSeverityCode.Error,
            IssueTypeCode = OperationOutcomeIssue.IssueTypeCommon.Exception,
            Diagnostics = Message,
        });
    }

    /// <summary>
    /// Gets the HTTP status code for this exception (500 Internal Server Error).
    /// </summary>
    public override int StatusCode => 500;

    /// <summary>
    /// Gets the code of the search parameter that failed to evaluate.
    /// </summary>
    public string SearchParameterCode { get; }

    /// <summary>
    /// Gets the canonical URL of the search parameter that failed to evaluate, if available.
    /// </summary>
    public Uri? SearchParameterUrl { get; }

    /// <summary>
    /// Gets the FHIR resource type being indexed when the failure occurred.
    /// </summary>
    public string ResourceType { get; }

    /// <summary>
    /// Gets the FHIRPath expression that failed, if available.
    /// </summary>
    public string? Expression { get; }

    /// <summary>
    /// Gets the canonical URL of the composite component search parameter that failed,
    /// if the failure occurred while evaluating a composite component.
    /// </summary>
    public Uri? ComponentSearchParameterUrl { get; }

    private static string FormatMessage(
        string searchParameterCode,
        Uri? searchParameterUrl,
        string resourceType,
        Uri? componentSearchParameterUrl)
    {
        string urlPart = searchParameterUrl is not null ? $" ('{searchParameterUrl}')" : string.Empty;
        string componentPart = componentSearchParameterUrl is not null ? $" component '{componentSearchParameterUrl}'" : string.Empty;

        return $"Failed to evaluate search parameter '{searchParameterCode}'{urlPart}{componentPart} on resource type '{resourceType}'.";
    }
}
