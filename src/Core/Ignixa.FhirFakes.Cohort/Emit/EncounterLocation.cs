// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Emit;

/// <summary>
/// One entry of an encounter's location history: the Location the patient was in from <see cref="PeriodStart"/> to
/// <see cref="PeriodEnd"/> (Unix seconds, written as US-Eastern local dateTimes, the end not before the start).
/// </summary>
internal readonly record struct EncounterLocation(string LocationId, long PeriodStart, long PeriodEnd);
