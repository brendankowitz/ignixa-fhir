// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Primitives;

/// <summary>
/// How much of an instant <see cref="IsoInstantWriter"/> writes, ordered coarsest to finest.
/// </summary>
internal enum TimePrecision
{
    Year = 0,
    Month = 1,
    Day = 2,
    Second = 3,
}
