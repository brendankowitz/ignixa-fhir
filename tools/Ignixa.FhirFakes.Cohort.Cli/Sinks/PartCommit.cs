// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Cli.Sinks;

/// <summary>Result of committing a part: lowercase hex SHA-256 and length of the bytes as stored.</summary>
internal sealed record PartCommit(string Sha256, long Length);
