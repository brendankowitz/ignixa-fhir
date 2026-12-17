// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Cli.Running;

/// <summary>What <see cref="ShardRunner.PreflightAsync"/> decided, before anything was written.</summary>
internal enum ShardPreflight
{
    /// <summary>The shard must be generated (it is incomplete, or forced).</summary>
    Generate,

    /// <summary>The same shard is already complete and is skipped (<see cref="ExitCodes.Ok"/>).</summary>
    AlreadyComplete,

    /// <summary>
    /// The shard exceeds <c>--max-patients</c>, or it is complete without a ledger and <c>--ledger</c> asks for one
    /// (<see cref="ExitCodes.Refused"/>).
    /// </summary>
    Refused,

    /// <summary>A complete shard with a different identity exists and is not forced (<see cref="ExitCodes.Mismatch"/>).</summary>
    Mismatch,
}
