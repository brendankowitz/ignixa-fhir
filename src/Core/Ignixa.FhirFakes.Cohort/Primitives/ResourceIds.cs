// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Determinism;

namespace Ignixa.FhirFakes.Cohort.Primitives;

/// <summary>
/// The cohort's resource ids: <see cref="DeterministicIds"/> in two frozen domains keyed by resource kind, so
/// patient-scoped and facility-scoped ids never collide and references can be computed without lookups.
/// </summary>
internal static class ResourceIds
{
    // Distinct tags keep patient-scoped and facility-scoped ids in disjoint hash domains.
    private const ulong PatientDomain = 0x636F686F72746964UL;
    private const ulong ReferenceDomain = 0x636F686F72747266UL;

    /// <summary>
    /// Derives the id of a patient-scoped resource.
    /// </summary>
    public static string Derive(ulong seed, ResourceKind kind, long patient, string localKey) =>
        DeterministicIds.Derive(seed, PatientDomain, (uint)kind, patient, localKey);

    /// <summary>
    /// Derives the id of a facility-scoped reference resource (organization, locations, medications).
    /// </summary>
    public static string DeriveReference(ulong seed, ResourceKind kind, long facility, string localKey) =>
        DeterministicIds.Derive(seed, ReferenceDomain, (uint)kind, facility, localKey);
}
