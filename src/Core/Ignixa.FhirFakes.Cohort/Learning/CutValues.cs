// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// Values of which some were cut short: an order's doses by the discharge, an ICU stay by the end of its hospital stay. A cut
/// value says only that the value itself is at least that, so a table of the values as observed is too low, and the engine,
/// which cuts what it draws, would cut it again. <see cref="Uncut"/> estimates the values before the cut by the product-limit
/// (Kaplan-Meier) estimator, assuming the cut independent of the value, as the engine draws them. Not thread-safe.
/// </summary>
/// <remarks>
/// The estimate moves each cut value's weight evenly onto the values above it, so it stays a weighting of observed values, each
/// with its own patient, and the knots of a table over it rest on patients as any other table's do. Among the largest values
/// that together rest on fewer than the learner's minimum of patients the weight would gather on a few of them, so the
/// smallest group of largest values resting on that many shares its weight evenly, cut or not. The table is then too low there
/// where some are cut. Results depend only on the multiset of values.
/// </remarks>
internal sealed class CutValues
{
    // Weights are written as this many copies of a value for a weight of one; without a cut every weight is one.
    private const int CopiesPerValue = 1_000;

    private readonly List<(double Value, bool IsCut, ulong? Patient)> _values = [];

    /// <summary>The values added.</summary>
    public int Count => _values.Count;

    /// <summary>Adds a value of <paramref name="patient"/>, when known; <paramref name="isCut"/> says it may have been larger.</summary>
    public void Add(double value, bool isCut, ulong? patient) => _values.Add((value, isCut, patient));

    /// <summary>
    /// The estimated values as a sketch from <paramref name="cells"/>, each observed value weighing what the estimator gives it,
    /// and the distinct patients of those that weigh anything.
    /// </summary>
    public (QuantileSketch Values, int Patients) Uncut(SectionCells cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        QuantileSketch sketch = cells.NewSketch();

        // A cut value is at least itself, so it leaves before the values equal to it are counted against those left.
        (double Value, bool IsCut, ulong? Patient)[] ordered = [.. _values.OrderBy(value => value.Value).ThenBy(value => value.IsCut ? 0 : 1).ThenBy(value => value.Patient)];
        var largest = new PatientCounter(sketch.PatientsPerWindow);
        int tail = ordered.Length;
        while (tail > 0 && largest.Count < largest.Cap)
        {
            tail--;
            if (ordered[tail].Patient is { } patient)
            {
                largest.Add(patient);
            }
        }

        var patients = new HashSet<ulong>();
        double weight = _values.Any(value => value.IsCut) ? CopiesPerValue : 1;
        for (int i = 0; i < ordered.Length; i++)
        {
            (double value, bool isCut, ulong? patient) = ordered[i];
            if (i < tail && isCut)
            {
                // Its weight goes to the values after it, all still weighing the same.
                weight *= (double)(ordered.Length - i) / (ordered.Length - i - 1);
                continue;
            }

            sketch.Add(value, patient, (long)Math.Round(weight, MidpointRounding.AwayFromZero));
            if (patient is { } known)
            {
                patients.Add(known);
            }
        }

        return (sketch, patients.Count);
    }
}
