// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// One ED visit or ICU stay that <see cref="StayCensus"/> linked to a hospital stay of its patient.
/// </summary>
/// <param name="Encounter">The encounter's key (<see cref="StayCensus.EncounterKey"/>).</param>
/// <param name="Stay">The key of the hospital encounter it is <c>partOf</c>, a <see cref="CensusStay.Encounter"/>.</param>
/// <param name="Kind"><see cref="ResourceKind.EdEncounter"/> or <see cref="ResourceKind.IcuEncounter"/>.</param>
/// <param name="Patient">The patient key (<see cref="PatientKeys"/>).</param>
/// <param name="Timed">Whether its period is an instant pair, so <see cref="Days"/> is known.</param>
/// <param name="Start">Its start in UTC epoch seconds; 0 unless <paramref name="Timed"/>.</param>
/// <param name="End">Its end in UTC epoch seconds; 0 unless <paramref name="Timed"/>.</param>
internal readonly record struct CensusSegment(ulong Encounter, ulong Stay, ResourceKind Kind, ulong Patient, bool Timed, long Start, long End)
{
    /// <summary>The segment's duration in fractional days, 0 unless <see cref="Timed"/>.</summary>
    public double Days => (End - Start) / (double)CivilCalendar.SecondsPerDay;
}
