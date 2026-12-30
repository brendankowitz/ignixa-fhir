// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

using Ignixa.Abstractions;

namespace Ignixa.Search.Indexing;

/// <summary>
/// An <see cref="ISearchIndexer"/> that takes its failure handling from each call.
/// </summary>
/// <remarks>
/// Call it through <see cref="SearchIndexerExtensions.Extract(ISearchIndexer, IElement, SearchExtractionOptions)"/>,
/// which refuses a strict request to an indexer that cannot honour it instead of quietly indexing leniently.
/// </remarks>
public interface IPolicySearchIndexer : ISearchIndexer
{
    /// <summary>
    /// Extracts the search index entries, handling extraction failures as <paramref name="options"/> says.
    /// </summary>
    /// <param name="resource">The resource to extract the search indices from.</param>
    /// <param name="options">How to handle a search parameter that fails to evaluate or convert.</param>
    /// <returns>The search index entries.</returns>
    /// <exception cref="SearchIndexingException">A search parameter failed under <see cref="SearchIndexingFailureMode.ThrowOnFailure"/>.</exception>
    IReadOnlyCollection<SearchIndexEntry> Extract(IElement resource, SearchExtractionOptions options);
}
