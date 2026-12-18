// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.Search.Indexing;

/// <summary>
/// What an indexer does when evaluating a search parameter's expression, or converting a value it selected,
/// fails at run time.
/// </summary>
public enum SearchIndexingFailureMode
{
    /// <summary>
    /// Logs the failure and keeps indexing, so the resource is written without that parameter's entries.
    /// </summary>
    LogAndContinue = 0,

    /// <summary>
    /// Logs the failure and throws <see cref="SearchIndexingException"/>, so the caller can reject the resource
    /// instead of storing it partially indexed.
    /// </summary>
    ThrowOnFailure = 1,
}
