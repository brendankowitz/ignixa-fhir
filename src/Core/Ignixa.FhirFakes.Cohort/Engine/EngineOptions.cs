// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// Options that affect generated output; every member is part of the determinism key.
/// </summary>
/// <param name="Seed">The run seed. The same seed, model and patient index always give the same bytes.</param>
public sealed record EngineOptions(ulong Seed);
