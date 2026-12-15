// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Generation;

namespace Ignixa.FhirFakes.Workflow;

/// <summary>
/// Cross-cutting options for a workflow scenario pack: seed, clock, and tag. Pack-specific knobs
/// (e.g. appointment count) stay as factory-method parameters so they surface through
/// <see cref="Scenarios.DiscoveredScenarioParameter"/> discovery metadata instead of being buried here.
/// </summary>
public sealed record WorkflowScenarioOptions
{
    /// <summary>
    /// Seed for reproducible generation. Null means seed 0. With a fixed <see cref="Clock"/> and the same library
    /// version, pack, parameters and seed, runs produce the same output.
    /// </summary>
    public int? Seed { get; init; }

    /// <summary>
    /// The clock backing generated timestamps. Defaults to <see cref="FakeClock.Reference"/>; pass
    /// <see cref="TimeProvider.System"/> for wall-clock time.
    /// </summary>
    public TimeProvider Clock { get; init; } = FakeClock.Reference;

    /// <summary>Tag code applied to generated resources, for test isolation via the <c>_tag</c> search parameter.</summary>
    public string? Tag { get; init; }
}
