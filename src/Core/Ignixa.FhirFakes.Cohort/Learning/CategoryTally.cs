// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Counts observations and distinct patients per category, for <see cref="SectionCells.Categorical"/>. Observations
/// must arrive grouped by patient: call <see cref="Observe"/> for each of a patient's observations, then
/// <see cref="EndPatient"/>. Not thread-safe.
/// </summary>
internal sealed class CategoryTally
{
    private readonly Dictionary<string, (long Observations, int Patients)> _counts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _patientCategories = new(StringComparer.Ordinal);

    /// <summary>Counts one observation of <paramref name="category"/> for the current patient.</summary>
    public void Observe(string category)
    {
        (long observations, int patients) = _counts.GetValueOrDefault(category);
        _counts[category] = (observations + 1, patients);
        _patientCategories.Add(category);
    }

    /// <summary>The distinct patients observed in any category.</summary>
    public int Patients { get; private set; }

    /// <summary>Ends the current patient: each category they were observed in gains one patient.</summary>
    public void EndPatient()
    {
        Patients += _patientCategories.Count > 0 ? 1 : 0;
        foreach (string category in _patientCategories)
        {
            (long observations, int patients) = _counts[category];
            _counts[category] = (observations, patients + 1);
        }

        _patientCategories.Clear();
    }

    /// <summary>Gets the observations and distinct patients of <paramref name="category"/>; both 0 when never observed.</summary>
    public (long Observations, int Patients) Get(string category) => _counts.GetValueOrDefault(category);
}
