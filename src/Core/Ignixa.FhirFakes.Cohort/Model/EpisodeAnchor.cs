// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>The skeleton instant an <see cref="Episode"/> starts at, within each stay that has it.</summary>
internal enum EpisodeAnchor
{
    /// <summary><c>admit</c>: the hospital admission; every stay has one.</summary>
    Admit,

    /// <summary><c>ed.arrival</c>: the ED arrival, for stays that arrive through the ED.</summary>
    EdArrival,

    /// <summary><c>icu.start</c>: the ICU start, for stays with an ICU stay.</summary>
    IcuStart,
}
