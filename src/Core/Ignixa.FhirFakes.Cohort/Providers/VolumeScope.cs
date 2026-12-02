// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// The encounter a volume group counts its events per, which also decides the length-of-stay bin its count is drawn from.
/// </summary>
internal enum VolumeScope
{
    /// <summary>Each hospital stay, binned by the stay's length.</summary>
    HospitalStay,

    /// <summary>Each ED visit, binned by the length of the hospital stay the visit leads to.</summary>
    EdVisit,

    /// <summary>Each ICU stay, binned by its own duration, so its volume scales with ICU time.</summary>
    IcuStay,
}
