// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Generation;

/// <summary>
/// Options applied to <see cref="Scenarios.ScenarioBuilder"/> instances created without explicit options while a
/// catalog invocation is in progress. Predefined scenarios construct their own builders, so this is how
/// <see cref="Scenarios.ScenarioCatalog.Invoke(Scenarios.DiscoveredScenario, Ignixa.Abstractions.IFhirSchemaProvider, FakeGenerationOptions, IReadOnlyDictionary{string, object?}?)"/>
/// seeds them. Explicit options passed to a builder always win.
/// </summary>
internal static class AmbientGenerationOptions
{
    private static readonly AsyncLocal<FakeGenerationOptions?> CurrentValue = new();

    /// <summary>
    /// The options in effect for the current invocation, or <see langword="null"/> outside one.
    /// </summary>
    public static FakeGenerationOptions? Current => CurrentValue.Value;

    /// <summary>
    /// Applies <paramref name="options"/> until the returned scope is disposed.
    /// </summary>
    public static Scope Use(FakeGenerationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var previous = CurrentValue.Value;
        CurrentValue.Value = options;
        return new Scope(previous);
    }

    /// <summary>
    /// Restores the options that were in effect before <see cref="Use"/>.
    /// </summary>
    internal readonly struct Scope(FakeGenerationOptions? previous) : IDisposable
    {
        public void Dispose() => CurrentValue.Value = previous;
    }
}
