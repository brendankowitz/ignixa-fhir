// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// One compound Medication: <see cref="Text"/> is written as its narrative, and each of <see cref="IngredientIds"/> (the
/// catalog Medications of its ingredients, in order) as an ingredient's reference.
/// </summary>
internal readonly record struct CompoundMedicationValues(
    string Id,
    string IdentifierValue,
    string Text,
    IReadOnlyList<string> IngredientIds);
