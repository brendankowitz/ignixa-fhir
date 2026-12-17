// -------------------------------------------------------------------------------------------------
// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

namespace Ignixa.Search.Indexing;

/// <summary>
/// Controls how <see cref="ElementSearchIndexer"/> handles runtime FHIRPath evaluation
/// and search-value conversion failures during search index extraction.
/// </summary>
public enum SearchIndexingFailureBehavior
{
    /// <summary>
    /// Logs the failure and skips the failing search parameter or value so indexing continues
    /// for remaining search parameters on the resource. This is the default behavior.
    /// </summary>
    LogAndContinue = 0,

    /// <summary>
    /// Logs the failure and throws <see cref="SearchParameterEvaluationException"/> immediately,
    /// preventing callers from silently persisting an incomplete set of search index entries.
    /// </summary>
    Throw = 1,
}
