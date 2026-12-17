// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// How consecutive patients group into facilities of <c>topology.patientsPerFacility</c>: the one definition the
/// engine, its providers and the plan estimates share. Callers pass a non-negative index or count and a validated
/// patients-per-facility of at least 1.
/// </summary>
internal static class FacilityMath
{
    /// <summary>The facility of patient <paramref name="patientIndex"/>: <c>floor(patientIndex / patientsPerFacility)</c>.</summary>
    public static long Of(long patientIndex, int patientsPerFacility) => patientIndex / patientsPerFacility;

    /// <summary>
    /// The facilities patients <c>[0, <paramref name="patients"/>)</c> belong to: <c>ceil(patients / patientsPerFacility)</c>,
    /// 0 for no patients, without overflowing near <see cref="long.MaxValue"/>.
    /// </summary>
    public static long Count(long patients, int patientsPerFacility) => patients == 0 ? 0 : ((patients - 1) / patientsPerFacility) + 1;
}
