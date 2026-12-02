// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Learning;

/// <summary>
/// One hospital stay assembled by <see cref="StayCensus"/>: the hospital encounter, with the ED visits and ICU stays
/// that are <c>partOf</c> it. Times are UTC epoch seconds and meaningful only when <see cref="Timed"/>.
/// </summary>
/// <param name="Patient">The patient key (<see cref="PatientKeys"/>).</param>
/// <param name="Encounter">The hospital encounter's key, unique among stays.</param>
/// <param name="Admit">Hospital admission (<c>period.start</c>).</param>
/// <param name="Discharge">Hospital discharge (<c>period.end</c>), at or after <see cref="Admit"/>.</param>
/// <param name="HospitalTimed">Whether the admission and the discharge are instants, so the length of stay is known.</param>
/// <param name="Timed">Whether, beyond <paramref name="HospitalTimed"/>, every linked ED arrival is an instant too, so
/// the stay's arrival and its place in the patient's timeline are known.</param>
/// <param name="EdArrival">The earliest timed arrival of a linked ED visit.</param>
/// <param name="HasEd">Whether at least one ED visit is <c>partOf</c> the stay.</param>
/// <param name="HasIcu">Whether at least one ICU stay is <c>partOf</c> the stay.</param>
internal readonly record struct CensusStay(
    ulong Patient,
    ulong Encounter,
    long Admit,
    long Discharge,
    bool HospitalTimed,
    bool Timed,
    long? EdArrival,
    bool HasEd,
    bool HasIcu)
{
    /// <summary>When the stay starts: its ED arrival when it has one, else its admission (the engine's anchor).</summary>
    public long Arrival => EdArrival is { } edArrival ? Math.Min(edArrival, Admit) : Admit;

    /// <summary>Hospital length of stay in fractional days.</summary>
    public double LosDays => (Discharge - Admit) / (double)CivilCalendar.SecondsPerDay;
}
