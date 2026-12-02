// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using Ignixa.Abstractions;
using Ignixa.FhirFakes.Scenarios.States;

namespace Ignixa.FhirFakes.Scenarios;

/// <summary>
/// Executes states against a context, giving each state its own entropy scope and reseeding the shared faker
/// from that scope, so a state's ids and random values depend only on the run seed and the state's key.
/// </summary>
/// <remarks>
/// A state's key is its <see cref="ScenarioState.StateId"/> when set, otherwise its type,
/// <see cref="ScenarioState.Name"/> and, for coded states, its code, plus an occurrence index among siblings with the
/// same key. Inserting a state therefore changes no other state's key unless it shares that key. Nested runs (for
/// example <see cref="CallSubScenarioState"/>) key their states under the parent state's scope.
/// </remarks>
internal static class ScenarioStateRunner
{
    public static void Run(IEnumerable<ScenarioState> states, ScenarioContext context, SchemaBasedFhirResourceFaker faker)
    {
        ArgumentNullException.ThrowIfNull(states);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(faker);

        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var state in states)
        {
            var key = KeyOf(state);
            occurrences.TryGetValue(key, out var occurrence);
            occurrences[key] = occurrence + 1;

            using var scope = context.Entropy.Enter(key + "#" + occurrence.ToString(CultureInfo.InvariantCulture));
            faker.Reseed(context.Entropy.NextSeed("faker"));
            state.Execute(context, faker);
        }
    }

    /// <summary>
    /// Runs <paramref name="states"/> with a faker bound to <paramref name="context"/>'s clock, for callers that
    /// execute states outside a <see cref="ScenarioBuilder"/> (for example lifecycle events).
    /// </summary>
    public static void Run(IEnumerable<ScenarioState> states, ScenarioContext context, IFhirSchemaProvider schemaProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        Run(states, context, new SchemaBasedFhirResourceFaker(schemaProvider, context.Seed, context.Clock));
    }

    private static string KeyOf(ScenarioState state)
    {
        if (!string.IsNullOrEmpty(state.StateId))
        {
            return "id:" + state.StateId;
        }

        var key = state.GetType().Name + ":" + state.Name;
        return state is ICodedScenarioState coded
            ? key + ":" + coded.Code.System + "|" + coded.Code.Code
            : key;
    }
}
