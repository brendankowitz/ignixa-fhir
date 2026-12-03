// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Generation;

/// <summary>
/// Inputs that fully determine a generation run: the same options and the same Ignixa.FhirFakes and Bogus versions
/// produce byte-identical output, including ids and timestamps.
/// </summary>
public sealed record FakeGenerationOptions
{
    private readonly TimeProvider _clock = FakeClock.Reference;

    /// <summary>
    /// The default options: seed 0 and <see cref="FakeClock.Reference"/>.
    /// </summary>
    public static FakeGenerationOptions Default { get; } = new();

    /// <summary>
    /// The run seed. Defaults to 0.
    /// </summary>
    public int Seed { get; init; }

    /// <summary>
    /// The clock behind generated timestamps. Defaults to <see cref="FakeClock.Reference"/>.
    /// </summary>
    public TimeProvider Clock
    {
        get => _clock;
        init => _clock = value ?? throw new ArgumentNullException(nameof(value));
    }
}
