// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Determinism;

/// <summary>
/// Addresses one keyed draw. Draws are stateless: the same key always yields the same value, so an
/// entity's output never depends on which other entities, streams or draws ran before it.
/// </summary>
/// <param name="Seed">The run seed.</param>
/// <param name="Entity">The generated entity, for example a patient index or a facility index.</param>
/// <param name="Stream">The drawing component; give each independent component its own fixed value.</param>
/// <param name="Scope">Component-chosen scope within the entity, for example an encounter ordinal or a hashed name.</param>
/// <param name="Slot">The draw ordinal within the scope.</param>
public readonly record struct DrawKey(ulong Seed, long Entity, int Stream, ulong Scope, ulong Slot);
