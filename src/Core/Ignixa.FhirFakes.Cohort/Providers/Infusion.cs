// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Model;
using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// How a formulary entry with a rate is infused in the ICU: for as long as its dose takes at that rate. An ICU stay too
/// short for the whole dose is infused throughout, and what was given by its end is recorded. Immutable, so thread-safe.
/// </summary>
internal sealed class Infusion
{
    private const double MinGivenUnits = 1000;
    private const byte MaxGivenScale = 9;

    private readonly double _dose;
    private readonly double _seconds;

    // Decimals that write a part of the dose to at least four significant digits of the whole.
    private readonly byte _givenScale;

    private Infusion(double dose, double seconds)
    {
        _dose = dose;
        _seconds = seconds;
        for (double units = dose; units < MinGivenUnits && _givenScale < MaxGivenScale; units *= 10)
        {
            _givenScale++;
        }
    }

    /// <summary>The infusion of a validated model's <paramref name="dosing"/>, or null when it has no rate.</summary>
    public static Infusion? Of(DosingSpec? dosing) => dosing?.Rate is { } rate
        ? new Infusion(dosing.Dose, Ucum.InfusionSeconds(dosing.Dose, dosing.Unit, rate, dosing.RateUnit!)!.Value)
        : null;

    /// <summary>
    /// The period of the infusion within [<paramref name="from"/>, <paramref name="to"/>] for draw <paramref name="u"/>, uniform
    /// among those that give the whole dose; when none does, all of it and the part of the dose given.
    /// </summary>
    public (long Start, long End, ScaledDecimal? Given) Within(long from, long to, double u)
    {
        long stay = to - from;
        if (_seconds > stay)
        {
            return (from, to, ScaledDecimal.Round(_dose * (stay / _seconds), _givenScale));
        }

        long duration = (long)Math.Ceiling(_seconds);
        long start = StayVolume.Within(from, to - duration, u);
        return (start, start + duration, null);
    }
}
