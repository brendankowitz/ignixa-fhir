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
    private static readonly AsyncLocal<Ambient?> CurrentValue = new();

    /// <summary>
    /// The options in effect for the current invocation, or <see langword="null"/> outside one.
    /// </summary>
    public static FakeGenerationOptions? Current => CurrentValue.Value?.Options;

    /// <summary>
    /// The entropy scope segment of the current invocation (for example <c>catalog:DiabeticPatient</c>), which every
    /// <see cref="Scenarios.ScenarioBuilder"/> created during it enters around its own scope, or <see langword="null"/>.
    /// </summary>
    public static string? CurrentScope => CurrentValue.Value?.ScopeSegment;

    /// <summary>
    /// Applies <paramref name="options"/> and, when given, <paramref name="scopeSegment"/> until the returned scope is
    /// disposed.
    /// </summary>
    public static Scope Use(FakeGenerationOptions options, string? scopeSegment = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var previous = CurrentValue.Value;
        CurrentValue.Value = new Ambient(options, scopeSegment);
        return new Scope(previous);
    }

    /// <summary>
    /// The options and scope segment of one invocation.
    /// </summary>
    internal sealed record Ambient(FakeGenerationOptions Options, string? ScopeSegment);

    /// <summary>
    /// Restores the options that were in effect before <see cref="Use"/>.
    /// </summary>
    internal readonly struct Scope(Ambient? previous) : IDisposable
    {
        public void Dispose() => CurrentValue.Value = previous;
    }
}
