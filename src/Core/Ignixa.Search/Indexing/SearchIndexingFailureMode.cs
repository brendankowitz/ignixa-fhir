// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

namespace Ignixa.Search.Indexing;

/// <summary>
/// What an indexer does when evaluating a search parameter's expression, or converting a value it selected,
/// fails at run time.
/// </summary>
public enum SearchIndexingFailureMode
{
    /// <summary>
    /// The core indexer logs the failure and continues with the remaining values and parameters.
    /// </summary>
    LogAndContinue = 0,

    /// <summary>
    /// Throws <see cref="SearchIndexingException"/>, so the caller can reject the resource
    /// instead of storing it partially indexed.
    /// </summary>
    ThrowOnFailure = 1,
}
