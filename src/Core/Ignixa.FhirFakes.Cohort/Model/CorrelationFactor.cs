// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// The lower-triangular Cholesky factor L of a validated correlation matrix R = L·Lᵀ: mixing independent standard normal
/// scores by L gives scores with correlation R and unchanged standard normal marginals. Built with IEEE operations and
/// square root in a fixed order, so the factor and every mix are bit-identical on any machine.
/// </summary>
internal sealed class CorrelationFactor
{
    // Row-major packed lower triangle: L[i, k] is at i (i + 1) / 2 + k.
    private readonly double[] _lower;

    private CorrelationFactor(int size, double[] lower)
    {
        Size = size;
        _lower = lower;
    }

    /// <summary>The number of rows and columns.</summary>
    public int Size { get; }

    /// <summary>Replaces <see cref="Size"/> independent standard normal scores by L·scores, in place.</summary>
    public void Mix(Span<double> scores)
    {
        // Row i reads only scores[0..i], so running rows bottom-up overwrites nothing still to be read.
        for (int i = Size - 1; i >= 0; i--)
        {
            int row = i * (i + 1) / 2;
            double sum = 0;
            for (int k = 0; k <= i; k++)
            {
                sum += _lower[row + k] * scores[k];
            }

            scores[i] = sum;
        }
    }

    /// <summary>Builds the factor of a matrix that validation accepted; <paramref name="path"/> locates it in errors.</summary>
    /// <exception cref="ModelValidationException">The matrix is invalid.</exception>
    public static CorrelationFactor Create(IReadOnlyList<IReadOnlyList<double>> rows, int size, string path)
    {
        List<ModelError> errors = [];
        return TryCreate(rows, size, path, errors) ?? throw new ModelValidationException(errors);
    }

    /// <summary>
    /// Validates the <paramref name="size"/> × <paramref name="size"/> correlation matrix at <paramref name="path"/>: every
    /// row has <paramref name="size"/> entries in [-1, 1], the diagonal is 1, the matrix is exactly symmetric and positive
    /// definite. Adds every error found to <paramref name="errors"/>.
    /// </summary>
    /// <returns>The factor, or <see langword="null"/> when errors were added.</returns>
    public static CorrelationFactor? TryCreate(IReadOnlyList<IReadOnlyList<double>> rows, int size, string path, List<ModelError> errors)
    {
        if (rows.Count != size)
        {
            errors.Add(new ModelError(path, string.Create(CultureInfo.InvariantCulture, $"A correlation matrix needs one row per item ({size}) but has {rows.Count}.")));
            return null;
        }

        int errorCount = errors.Count;
        for (int i = 0; i < size; i++)
        {
            string rowPath = ModelPath.Index(path, i);
            if (rows[i] is not { } row || row.Count != size)
            {
                errors.Add(new ModelError(rowPath, string.Create(CultureInfo.InvariantCulture, $"A correlation row needs one entry per item ({size}) but has {rows[i]?.Count ?? 0}.")));
                continue;
            }

            for (int j = 0; j < size; j++)
            {
                string entryPath = ModelPath.Index(rowPath, j);
                double r = row[j];
                if (!InRange(r))
                {
                    errors.Add(new ModelError(entryPath, string.Create(CultureInfo.InvariantCulture, $"Correlations must be between -1 and 1 but is {r}.")));
                }
                else if (i == j && r != 1)
                {
                    errors.Add(new ModelError(entryPath, string.Create(CultureInfo.InvariantCulture, $"Diagonal entries must be 1 but is {r}.")));
                }
                else if (j < i && rows[j] is { } upper && upper.Count == size && InRange(upper[i]) && upper[i] != r)
                {
                    errors.Add(new ModelError(entryPath, string.Create(CultureInfo.InvariantCulture, $"The matrix must be symmetric but this entry is {r} and [{j}][{i}] is {upper[i]}.")));
                }
            }
        }

        return errors.Count > errorCount ? null : Factor(rows, size, path, errors);
    }

    private static bool InRange(double r) => r >= -1 && r <= 1;

    private static CorrelationFactor? Factor(IReadOnlyList<IReadOnlyList<double>> rows, int size, string path, List<ModelError> errors)
    {
        var lower = new double[size * (size + 1) / 2];
        for (int i = 0; i < size; i++)
        {
            int rowI = i * (i + 1) / 2;
            for (int j = 0; j <= i; j++)
            {
                int rowJ = j * (j + 1) / 2;
                double sum = rows[i][j];
                for (int k = 0; k < j; k++)
                {
                    sum -= lower[rowI + k] * lower[rowJ + k];
                }

                if (i != j)
                {
                    lower[rowI + j] = sum / lower[rowJ + j];
                }
                else if (sum > 0)
                {
                    lower[rowI + i] = Math.Sqrt(sum);
                }
                else
                {
                    errors.Add(new ModelError(
                        path,
                        string.Create(CultureInfo.InvariantCulture, $"The correlation matrix is not positive definite (pivot {i} is {sum}), so no set of scores can have it; weaken the correlations.")));
                    return null;
                }
            }
        }

        return new CorrelationFactor(size, lower);
    }
}
