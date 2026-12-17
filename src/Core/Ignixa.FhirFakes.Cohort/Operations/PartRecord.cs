// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Operations;

/// <summary>
/// One committed part file of a shard.
/// </summary>
/// <param name="Kind">The <see cref="Engine.ResourceKindInfo.Name"/> of the part's resources.</param>
/// <param name="Path">The run-relative path (see <see cref="RunLayout.PartPath"/>).</param>
/// <param name="Bytes">Uncompressed NDJSON bytes, newlines included, even when the part is stored gzip-compressed.</param>
/// <param name="Resources">Resources (lines) in the part.</param>
/// <param name="Sha256">Lower-case hex SHA-256 of the bytes as stored (after compression, when compressed).</param>
public sealed record PartRecord(string Kind, string Path, long Bytes, long Resources, string Sha256);
