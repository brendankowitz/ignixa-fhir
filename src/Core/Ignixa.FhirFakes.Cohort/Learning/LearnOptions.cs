// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Hygiene policy for <see cref="ModelLearner"/>.
/// </summary>
/// <param name="MinPatientsPerCell">The fewest distinct patients a learned cell (a category, a catalog entry, a
/// quantile table) must rest on to be written; thinner cells are suppressed and counted in the section's
/// <c>support.suppressedCells</c>. At least 1.</param>
public sealed record LearnOptions(int MinPatientsPerCell = 10)
{
    /// <summary>The default <see cref="MaxDuplicateIndexEntries"/>: about 3 to 5 GB of index.</summary>
    public const long DefaultMaxDuplicateIndexEntries = 200_000_000;

    private readonly int _minPatientsPerCell = Validate(MinPatientsPerCell);
    private readonly long _maxDuplicateIndexEntries = DefaultMaxDuplicateIndexEntries;

    /// <summary>The fewest distinct patients a learned cell must rest on to be written; at least 1, also when set with
    /// an initializer or <c>with</c>.</summary>
    public int MinPatientsPerCell { get => _minPatientsPerCell; init => _minPatientsPerCell = Validate(value); }

    /// <summary>
    /// The most entries the learner's duplicate index may hold, about one per record with a business identifier (16 to 24
    /// bytes each); a corpus that needs more fails with a message rather than exhausting memory. At least 1.
    /// </summary>
    public long MaxDuplicateIndexEntries
    {
        get => _maxDuplicateIndexEntries;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1, nameof(MaxDuplicateIndexEntries));
            _maxDuplicateIndexEntries = value;
        }
    }

    private static int Validate(int minPatientsPerCell)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minPatientsPerCell, 1, nameof(MinPatientsPerCell));
        return minPatientsPerCell;
    }
}
