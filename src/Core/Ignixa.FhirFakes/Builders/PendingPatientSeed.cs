// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Builders;

/// <summary>
/// Seeds every <see cref="PatientBuilder"/> constructed while a scope is active, so a builder factory run inside a
/// seeded generation (for example by <see cref="Scenarios.States.PatientBuilderState"/>) is reproducible from creation,
/// including demographics the factory samples before the caller could seed it. Outside a scope, builders stay unseeded.
/// </summary>
internal static class PendingPatientSeed
{
    private static readonly AsyncLocal<Func<int>?> NextSeed = new();

    /// <summary>
    /// Seeds builders constructed until the returned scope is disposed, each with the next value of
    /// <paramref name="nextSeed"/>.
    /// </summary>
    public static Scope Use(Func<int> nextSeed)
    {
        ArgumentNullException.ThrowIfNull(nextSeed);
        var previous = NextSeed.Value;
        NextSeed.Value = nextSeed;
        return new Scope(previous);
    }

    /// <summary>
    /// Takes the next seed when a scope is active.
    /// </summary>
    public static bool TryTake(out int seed)
    {
        if (NextSeed.Value is { } nextSeed)
        {
            seed = nextSeed();
            return true;
        }

        seed = 0;
        return false;
    }

    /// <summary>
    /// Restores the seed source that was in effect before <see cref="Use"/>.
    /// </summary>
    internal readonly struct Scope(Func<int>? previous) : IDisposable
    {
        public void Dispose() => NextSeed.Value = previous;
    }
}
