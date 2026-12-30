// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

using Ignixa.Abstractions;

namespace Ignixa.Search.Indexing;

/// <summary>
/// Per-call failure handling for any <see cref="ISearchIndexer"/>.
/// </summary>
public static class SearchIndexerExtensions
{
    /// <summary>
    /// Extracts the search index entries, handling extraction failures as <paramref name="options"/> says.
    /// </summary>
    /// <param name="indexer">The indexer.</param>
    /// <param name="resource">The resource to extract the search indices from.</param>
    /// <param name="options">How to handle a search parameter that fails to evaluate or convert.</param>
    /// <returns>The search index entries.</returns>
    /// <exception cref="SearchIndexingException">A search parameter failed under <see cref="SearchIndexingFailureMode.ThrowOnFailure"/>.</exception>
    /// <exception cref="NotSupportedException">
    /// <paramref name="options"/> asks for anything but <see cref="SearchIndexingFailureMode.LogAndContinue"/> and
    /// <paramref name="indexer"/> is not an <see cref="IPolicySearchIndexer"/>.
    /// </exception>
    public static IReadOnlyCollection<SearchIndexEntry> Extract(this ISearchIndexer indexer, IElement resource, SearchExtractionOptions options)
    {
        ArgumentNullException.ThrowIfNull(indexer);
        ArgumentNullException.ThrowIfNull(options);

        if (indexer is IPolicySearchIndexer policyIndexer)
        {
            return policyIndexer.Extract(resource, options);
        }

        if (options.FailureMode == SearchIndexingFailureMode.LogAndContinue)
        {
            return indexer.Extract(resource);
        }

        throw new NotSupportedException(
            $"{indexer.GetType().Name} does not implement {nameof(IPolicySearchIndexer)}, so it cannot honour {nameof(SearchIndexingFailureMode)}.{options.FailureMode}.");
    }
}
