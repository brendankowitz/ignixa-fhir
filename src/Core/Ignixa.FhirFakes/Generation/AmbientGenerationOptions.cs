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
/// <remarks>
/// The async-local value is a revocable holder rather than the options themselves: work queued inside a scope captures
/// the execution context, so disposing the scope revokes the holder for those captured copies too, and builders they
/// construct later no longer inherit the finished invocation's seed, clock or scope.
/// </remarks>
internal static class AmbientGenerationOptions
{
    private static readonly AsyncLocal<Holder?> CurrentValue = new();

    /// <summary>
    /// The options in effect for the current invocation, or <see langword="null"/> outside one.
    /// </summary>
    public static FakeGenerationOptions? Current => CurrentValue.Value?.Ambient?.Options;

    /// <summary>
    /// The entropy scope segment of the current invocation (for example <c>catalog:DiabeticPatient</c>), which every
    /// <see cref="Scenarios.ScenarioBuilder"/> created during it enters around its own scope, or <see langword="null"/>.
    /// </summary>
    public static string? CurrentScope => CurrentValue.Value?.Ambient?.ScopeSegment;

    /// <summary>
    /// The current invocation's options and scope read together, so a consumer never pairs one invocation's options with
    /// another's scope (or with none) while a captured holder is being revoked; <see langword="null"/> outside one.
    /// </summary>
    public static Ambient? Capture() => CurrentValue.Value?.Ambient;

    /// <summary>
    /// Applies <paramref name="options"/> and, when given, <paramref name="scopeSegment"/> until the returned scope is
    /// disposed.
    /// </summary>
    public static Scope Use(FakeGenerationOptions options, string? scopeSegment = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var holder = new Holder(new Ambient(options, scopeSegment));
        var previous = CurrentValue.Value;
        CurrentValue.Value = holder;
        return new Scope(holder, previous);
    }

    /// <summary>
    /// The options and scope segment of one invocation.
    /// </summary>
    internal sealed record Ambient(FakeGenerationOptions Options, string? ScopeSegment);

    /// <summary>
    /// Revokes the scope's holder and restores the one that was in effect before <see cref="Use"/>.
    /// </summary>
    internal readonly struct Scope(Holder holder, Holder? previous) : IDisposable
    {
        public void Dispose()
        {
            holder.Revoke();
            CurrentValue.Value = previous;
        }
    }

    /// <summary>
    /// Holds one invocation's <see cref="Ambient"/> until revoked; afterwards every execution context that captured it
    /// sees no ambient options.
    /// </summary>
    internal sealed class Holder(Ambient ambient)
    {
        private volatile Ambient? _ambient = ambient;

        public Ambient? Ambient => _ambient;

        public void Revoke() => _ambient = null;
    }
}