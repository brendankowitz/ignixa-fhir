// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Primitives;

/// <summary>
/// Frozen provider identifiers; they feed <see cref="DrawKey.Provider"/>, so a value never changes
/// or is reused.
/// </summary>
internal static class ProviderIds
{
    public const int Skeleton = 0;
    public const int Demographics = 1;
    public const int Encounters = 2;
    public const int Diagnoses = 3;
    public const int Medications = 4;
    public const int Labs = 5;
    public const int Microbiology = 6;
    public const int Charting = 7;
    public const int Reference = 8;
}
