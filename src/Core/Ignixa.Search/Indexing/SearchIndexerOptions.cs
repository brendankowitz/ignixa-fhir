// -------------------------------------------------------------------------------------------------
// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

#nullable enable

namespace Ignixa.Search.Indexing;

/// <summary>
/// Options controlling the behavior of <see cref="ElementSearchIndexer"/>.
/// </summary>
public sealed class SearchIndexerOptions
{
    private readonly SearchIndexingFailureBehavior _failureBehavior = SearchIndexingFailureBehavior.LogAndContinue;

    /// <summary>
    /// Default indexing options (<see cref="SearchIndexingFailureBehavior.LogAndContinue"/>).
    /// </summary>
    public static SearchIndexerOptions Default { get; } = new();

    /// <summary>
    /// Strict indexing options (<see cref="SearchIndexingFailureBehavior.Throw"/>) that fail fast
    /// with <see cref="SearchParameterEvaluationException"/> on runtime FHIRPath evaluation or
    /// search-value conversion errors.
    /// </summary>
    public static SearchIndexerOptions Strict { get; } = new()
    {
        FailureBehavior = SearchIndexingFailureBehavior.Throw,
    };

    /// <summary>
    /// Controls how runtime FHIRPath evaluation and search-value conversion failures are handled.
    /// Defaults to <see cref="SearchIndexingFailureBehavior.LogAndContinue"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="SearchIndexingFailureBehavior"/>.</exception>
    public SearchIndexingFailureBehavior FailureBehavior
    {
        get => _failureBehavior;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Invalid search indexing failure behavior.");
            }

            _failureBehavior = value;
        }
    }
}
