// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;

namespace Ignixa.Api.E2ETests._TestData.Scenarios;

/// <summary>
/// Seeds for E2E scenarios. A <c>ScenarioBuilder</c> without a seed uses seed 0, so every such scenario would produce the
/// same resource ids; E2E fixtures write with PUT into a shared database from parallel tests, so each scenario takes
/// its own seed from here instead. Seeds are unique within a run and start from a random base per run.
/// </summary>
internal static class ScenarioSeeds
{
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Test data generation only")]
    private static int _next = Random.Shared.Next();

    public static int Next() => Interlocked.Increment(ref _next);
}
