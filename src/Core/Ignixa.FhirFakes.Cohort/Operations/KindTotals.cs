// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// What one shard wrote for one resource kind.
/// </summary>
/// <param name="Resources">Resources written.</param>
/// <param name="Bytes">Uncompressed NDJSON bytes written, newlines included.</param>
public sealed record KindTotals(long Resources, long Bytes);
