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
/// <remarks>
/// The async-local value is a revocable holder rather than the seed source itself: work queued inside a scope captures
/// the execution context, so disposing the scope revokes the holder for those captured copies too, and they no longer
/// draw from the old generation's entropy.
/// </remarks>
internal static class PendingPatientSeed
{
    private static readonly AsyncLocal<Source?> Current = new();

    /// <summary>
    /// Seeds builders constructed until the returned scope is disposed, each with the next value of
    /// <paramref name="nextSeed"/>.
    /// </summary>
    public static Scope Use(Func<int> nextSeed)
    {
        ArgumentNullException.ThrowIfNull(nextSeed);
        var source = new Source(nextSeed);
        var previous = Current.Value;
        Current.Value = source;
        return new Scope(source, previous);
    }

    /// <summary>
    /// Takes the next seed when a scope is active.
    /// </summary>
    public static bool TryTake(out int seed)
    {
        if (Current.Value is { } source)
        {
            return source.TryTake(out seed);
        }

        seed = 0;
        return false;
    }

    /// <summary>
    /// Revokes the scope's seed source and restores the one that was in effect before <see cref="Use"/>.
    /// </summary>
    internal readonly struct Scope(Source source, Source? previous) : IDisposable
    {
        public void Dispose()
        {
            source.Revoke();
            Current.Value = previous;
        }
    }

    /// <summary>
    /// A seed source that stops supplying seeds once revoked. Taking and revoking are serialized, so no seed is taken
    /// after <see cref="Revoke"/> returns, even by work running on another thread.
    /// </summary>
    internal sealed class Source(Func<int> nextSeed)
    {
        private readonly Lock _gate = new();
        private Func<int>? _nextSeed = nextSeed;

        public bool TryTake(out int seed)
        {
            lock (_gate)
            {
                if (_nextSeed is { } next)
                {
                    seed = next();
                    return true;
                }
            }

            seed = 0;
            return false;
        }

        public void Revoke()
        {
            lock (_gate)
            {
                _nextSeed = null;
            }
        }
    }
}