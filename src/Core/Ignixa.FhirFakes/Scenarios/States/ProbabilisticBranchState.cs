// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Scenarios.States;

/// <summary>
/// State that performs weighted random branching based on probability distributions.
/// Selects one state from multiple options using cumulative probability calculation.
/// Used to model realistic disease onset rates, condition prevalence, and epidemiological data.
/// </summary>
/// <remarks>
/// Example: Model appendicitis prevalence where 8.6% of patients develop the condition
/// and 91.4% remain healthy. Validation happens at execution, because <see cref="Branches"/> can be set directly: every
/// probability must lie in [0, 1] (NaN is rejected), <see cref="ProbabilityTolerance"/> must lie in [0, 1), and the
/// probabilities must sum to 1.0 within that tolerance. Within the tolerance, the draw treats the probabilities as
/// relative weights.
/// </remarks>
public sealed class ProbabilisticBranchState : ScenarioState
{
    /// <summary>
    /// Gets or sets the list of branches with their associated probabilities.
    /// Each tuple contains a probability in [0.0, 1.0] and the state to execute if selected; at least one branch is
    /// required. Checked at execution.
    /// </summary>
    public required IReadOnlyList<(double Probability, ScenarioState State)> Branches { get; init; }

    /// <summary>
    /// Gets or sets the tolerance for probability sum validation (default: 0.01): the branch probabilities must sum to
    /// within this distance of 1.0. Must lie in [0, 1); NaN is rejected. Checked at execution.
    /// </summary>
    public double ProbabilityTolerance { get; init; } = 0.01;

    /// <summary>
    /// Validates the branches, then selects and executes exactly one branch from a single draw of this state's keyed
    /// stream.
    /// </summary>
    /// <param name="context">The scenario context containing patient state and resources.</param>
    /// <param name="faker">The resource faker for generating realistic FHIR resources.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="faker"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// No branches are defined; a branch probability is outside [0, 1] or NaN; <see cref="ProbabilityTolerance"/> is
    /// outside [0, 1) or NaN; or the probabilities do not sum to 1.0 within <see cref="ProbabilityTolerance"/>.
    /// </exception>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Used for test data generation only")]
    public override void Execute(ScenarioContext context, SchemaBasedFhirResourceFaker faker)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(faker);

        if (Branches.Count == 0)
        {
            throw new InvalidOperationException("ProbabilisticBranchState requires at least one branch");
        }

        // Branches may be initialized directly, bypassing the factories; NaN would otherwise fail every comparison silently.
        foreach (var (probability, _) in Branches)
        {
            if (!IsProbability(probability))
            {
                throw new InvalidOperationException(
                    $"Each branch probability must be between 0.0 and 1.0. Found: {probability.ToString(CultureInfo.InvariantCulture)}");
            }
        }

        if (!(ProbabilityTolerance >= 0.0 && ProbabilityTolerance < 1.0))
        {
            throw new InvalidOperationException(
                $"ProbabilityTolerance must be in [0, 1). Found: {ProbabilityTolerance.ToString(CultureInfo.InvariantCulture)}");
        }

        // Validate that probabilities sum to approximately 1.0
        var totalProbability = Branches.Sum(b => b.Probability);
        if (Math.Abs(totalProbability - 1.0) > ProbabilityTolerance)
        {
            throw new InvalidOperationException(
                $"Branch probabilities must sum to approximately 1.0 (within {ProbabilityTolerance} tolerance). " +
                $"Current sum: {totalProbability:F4}. " +
                $"Branches: {string.Join(", ", Branches.Select((b, i) => $"[{i}]: {b.Probability:F3}"))}");
        }

        // Draw from this state's keyed stream so the choice is reproducible and independent of other states; the
        // chosen branch runs in a scope nested under this state
        var choice = new WeightedChoice<ScenarioState>([.. Branches.Select(branch => (branch.State, branch.Probability))]);
        var chosen = choice.Pick(context.CreateRandomizer("branch").Double());
        ScenarioStateRunner.Run([chosen], context, faker);
    }

    /// <summary>
    /// Creates a probabilistic branch state with the specified branches.
    /// Validates each probability here; the sum (and an empty branch list) is checked at execution, against
    /// <see cref="ProbabilityTolerance"/>.
    /// </summary>
    /// <param name="branches">
    /// Variable arguments of tuples containing probability and state.
    /// Each probability must be between 0.0 and 1.0, and they must sum to 1.0 within the tolerance.
    /// </param>
    /// <returns>A configured ProbabilisticBranchState.</returns>
    /// <exception cref="ArgumentException">A probability is negative, greater than 1.0, or NaN.</exception>
    public static ProbabilisticBranchState Create(params (double Probability, ScenarioState State)[] branches)
    {
        // Validate individual probabilities
        foreach (var (probability, _) in branches)
        {
            if (!IsProbability(probability))
            {
                throw new ArgumentException(
                    $"Each branch probability must be between 0.0 and 1.0. Found: {probability:F4}",
                    nameof(branches));
            }
        }

        return new ProbabilisticBranchState
        {
            Branches = [..branches],
            Name = $"ProbabilisticBranch({branches.Length} options)"
        };
    }

    /// <summary>
    /// Creates a binary probabilistic branch (e.g., disease occurs vs. stays healthy).
    /// </summary>
    /// <param name="probabilityA">Probability of executing the first state (0.0-1.0).</param>
    /// <param name="stateA">State to execute with probability A.</param>
    /// <param name="stateB">State to execute with probability (1.0 - A).</param>
    /// <returns>A configured ProbabilisticBranchState with two branches.</returns>
    /// <exception cref="ArgumentException"><paramref name="probabilityA"/> is negative, greater than 1.0, or
    /// NaN.</exception>
    public static ProbabilisticBranchState Binary(double probabilityA, ScenarioState stateA, ScenarioState stateB)
    {
        if (!IsProbability(probabilityA))
        {
            throw new ArgumentException(
                $"Probability must be between 0.0 and 1.0. Found: {probabilityA:F4}",
                nameof(probabilityA));
        }

        return new ProbabilisticBranchState
        {
            Branches =
            [
                (probabilityA, stateA),
                (1.0 - probabilityA, stateB)
            ],
            Name = string.Create(CultureInfo.InvariantCulture, $"BinaryBranch({probabilityA:P1})")
        };
    }

    // False for NaN, so a NaN probability is rejected rather than failing every later comparison silently.
    private static bool IsProbability(double value) => value >= 0.0 && value <= 1.0;
}
