// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

namespace Ignixa.Search.Indexing;

/// <summary>
/// Options for one <see cref="IPolicySearchIndexer.Extract(Ignixa.Abstractions.IElement, SearchExtractionOptions)"/> call.
/// </summary>
/// <remarks>
/// Passed per call rather than set on the indexer, because one indexer instance is shared by every caller for a
/// FHIR version: a bulk import that must reject partially indexed resources and an HTTP write that must not fail
/// over one bad value use the same instance at the same time.
/// </remarks>
public sealed record SearchExtractionOptions
{
    /// <summary>
    /// The core indexer logs and contains extraction failures. This is what <see cref="ISearchIndexer.Extract(Ignixa.Abstractions.IElement)"/> does.
    /// </summary>
    public static SearchExtractionOptions Default { get; } = new();

    /// <summary>
    /// Throws <see cref="SearchIndexingException"/> on the first extraction failure.
    /// </summary>
    public static SearchExtractionOptions Strict { get; } = new() { FailureMode = SearchIndexingFailureMode.ThrowOnFailure };

    /// <summary>
    /// Gets what happens when a search parameter fails to evaluate or convert.
    /// </summary>
    public SearchIndexingFailureMode FailureMode
    {
        get;
        init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    } = SearchIndexingFailureMode.LogAndContinue;
}
