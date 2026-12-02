// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Cli;

/// <summary>
/// Process exit codes shared by every <c>ignixa-cohort</c> command.
/// </summary>
internal static class ExitCodes
{
    /// <summary>The command did what was asked, including skipping an already complete shard.</summary>
    public const int Ok = 0;

    /// <summary>Invalid arguments or model, an I/O failure, or cancellation.</summary>
    public const int Error = 1;

    /// <summary>
    /// A safety cap refused or stopped the work (<c>--max-patients</c>, <c>--max-bytes</c>), a complete shard cannot honour
    /// <c>--ledger</c> without being regenerated, or <c>manifest merge</c> finds the run incomplete.
    /// </summary>
    public const int Refused = 2;

    /// <summary>Existing output or a plan disagrees with the requested run (range, seed, model hash, engine version).</summary>
    public const int Mismatch = 3;
}
