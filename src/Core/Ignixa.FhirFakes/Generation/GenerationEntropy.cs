// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Globalization;
using Bogus;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Generation;

/// <summary>
/// Keyed entropy for one generation run. Every seed and id is a pure function of
/// (run seed, scope path, purpose, per-purpose counter), so a scope's draws never depend on how many draws
/// other scopes made. Inserting or changing a scenario state whose key differs from its siblings' therefore leaves
/// their random draws and ids unchanged; siblings sharing a key are numbered by occurrence, so inserting or reordering
/// one of them changes the values and ids of those after it. Output derived from shared simulation state, such as
/// <c>CurrentTime</c>, can also change downstream.
/// </summary>
/// <remarks>
/// Not thread-safe; a run is generated on one thread. Scopes nest (for example a sub-scenario inside a state) and
/// must be disposed in reverse order of entry. Segments are escaped before they join the path, so a segment
/// containing <c>/</c> never aliases a nested scope and one containing the key separator never aliases a purpose.
/// </remarks>
internal sealed class GenerationEntropy
{
    // Separate seed derivation and id derivation from every other StableHash use of the same run seed.
    private const ulong SeedDomain = 0x66616B6573656564UL;
    private const ulong IdDomain = 0x66616B6569647321UL;
    private const char Separator = '\u001F';

    private readonly List<string> _path = [];
    private readonly Dictionary<string, int> _counters = new(StringComparer.Ordinal);

    /// <summary>
    /// Creates the entropy of one run, with every key under <paramref name="rootScope"/> when given.
    /// </summary>
    public GenerationEntropy(FakeGenerationOptions options, string? rootScope = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        Seed = options.Seed;
        Clock = options.Clock;
        if (rootScope is not null)
        {
            _path.Add(Escape(rootScope));
        }
    }

    public int Seed { get; }

    public TimeProvider Clock { get; }

    /// <summary>
    /// Enters a child scope named <paramref name="segment"/>; dispose the result to leave it.
    /// </summary>
    public Scope Enter(string segment)
    {
        ArgumentException.ThrowIfNullOrEmpty(segment);
        _path.Add(Escape(segment));
        return new Scope(this, _path.Count - 1);
    }

    /// <summary>
    /// Returns the next 32-bit seed for <paramref name="purpose"/> in the current scope.
    /// </summary>
    public int NextSeed(string purpose) => DeriveSeed(Seed, NextKey("seed", purpose));

    /// <summary>
    /// Returns the next id for <paramref name="resourceType"/> in the current scope, as UUID version 8 text.
    /// </summary>
    public string NextId(string resourceType) =>
        DeterministicIds.Derive(unchecked((ulong)Seed), IdDomain, 0, 0, NextKey("id", resourceType));

    /// <summary>
    /// Derives a 32-bit seed from a run seed and a key without any counter state.
    /// </summary>
    public static int DeriveSeed(int seed, string key)
    {
        ulong hash = StableHash.Hash64(key, StableHash.Mix(unchecked((ulong)seed) ^ SeedDomain));
        return unchecked((int)(hash ^ (hash >> 32)));
    }

    /// <summary>
    /// Creates a Bogus <see cref="Faker"/> seeded with <paramref name="seed"/> whose relative date helpers
    /// (<c>Date.Past</c>, <c>Date.Recent</c> and so on) and <see cref="Faker.Person"/> are anchored to
    /// <paramref name="clock"/>.
    /// </summary>
    public static Faker CreateFaker(int seed, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);

        // Person reads DateTimeReference, whose setter also replaces the clock of Date, so it is set first.
        var faker = new Faker { Random = new Randomizer(seed), DateTimeReference = clock.GetUtcNow().UtcDateTime };
        faker.Date.LocalSystemClock = () => clock.GetUtcNow().UtcDateTime;
        return faker;
    }

    /// <summary>
    /// Creates a Bogus <see cref="Faker"/> seeded with <paramref name="seed"/> whose relative date helpers read the
    /// clock returned by <paramref name="clock"/> at each call, for owners whose clock can be replaced later.
    /// <see cref="Faker.Person"/> is not anchored: Bogus gives it a fixed reference date.
    /// </summary>
    public static Faker CreateFaker(int seed, Func<TimeProvider> clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var faker = new Faker { Random = new Randomizer(seed) };
        faker.Date.LocalSystemClock = () => clock().GetUtcNow().UtcDateTime;
        return faker;
    }

    // A key is path, kind, purpose and counter joined by Separator. '\', '/' and Separator are escaped in segments, so
    // the joined path is unambiguous ("a/b" as one segment differs from "a" then "b") and holds no raw Separator. With
    // the path, the kind and the counter all free of Separator, the purpose is everything between the second and the
    // last one, so a purpose containing Separator cannot alias another key and needs no escaping.
    private static string Escape(string segment) =>
        segment.AsSpan().IndexOfAny('\\', '/', Separator) < 0
            ? segment
            : segment
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("/", "\\/", StringComparison.Ordinal)
                .Replace("\u001F", "\\u001F", StringComparison.Ordinal);

    private string NextKey(string kind, string purpose)
    {
        ArgumentException.ThrowIfNullOrEmpty(purpose);
        var baseKey = string.Join(Separator, string.Join('/', _path), kind, purpose);
        _counters.TryGetValue(baseKey, out var counter);
        _counters[baseKey] = counter + 1;
        return baseKey + Separator + counter.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Leaves the scope entered by <see cref="Enter"/>.
    /// </summary>
    internal readonly struct Scope(GenerationEntropy owner, int depth) : IDisposable
    {
        public void Dispose() => owner._path.RemoveRange(depth, owner._path.Count - depth);
    }
}
