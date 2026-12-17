// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// What one counted event of a volume group is, in terms of the resources of its <see cref="VolumeGroupDefinition.Kind"/>.
/// </summary>
internal enum VolumeUnit
{
    /// <summary>Each resource is one event.</summary>
    Resource,

    /// <summary>Each distinct specimen the resources reference is one event: a lab draw, or a culture.</summary>
    Specimen,

    /// <summary>
    /// Each event is a round charting every catalog item once, so an encounter's events are the resources of its
    /// most-charted code.
    /// </summary>
    Round,
}
