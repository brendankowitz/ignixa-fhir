// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// How a formulary entry is given: one dose by a route and method at a frequency, optionally infused over a duration
/// or at a rate. Orders, hospital dispenses and administrations write it as their dosage; an entry without one is written without.
/// </summary>
public sealed record DosingSpec
{
    /// <summary>The amount given per administration in <see cref="Unit"/>; finite and above 0.</summary>
    public double Dose { get; init; }

    /// <summary>The UCUM code of <see cref="Dose"/>'s unit, one the engine knows (such as <c>mg</c> or <c>[iU]</c>).</summary>
    public string Unit { get; init; } = null!;

    /// <summary>The route of administration as a SNOMED CT concept id (such as <c>26643006</c>, oral route).</summary>
    public string Route { get; init; } = null!;

    /// <summary>The administration method as a SNOMED CT concept id (such as <c>421521009</c>, swallow).</summary>
    public string Method { get; init; } = null!;

    /// <summary>
    /// How often a dose is given, as an HL7 v3 GTSAbbreviation code of the FHIR R4 timing abbreviations with a whole
    /// number of doses per day, which spaces the doses given on the ward (<c>QD</c>, <c>BID</c>, <c>TID</c>, <c>QID</c>, <c>AM</c>, <c>PM</c>, <c>BED</c> or
    /// <c>Q1H</c> to <c>Q8H</c>).
    /// </summary>
    public string Frequency { get; init; } = null!;

    /// <summary>
    /// The minutes each dose is infused over, written as the timing duration of the dosage instruction on orders and on
    /// hospital dispenses; null for none.
    /// </summary>
    public int? InfusionMinutes { get; init; }

    /// <summary>
    /// The rate the entry is infused at in <see cref="RateUnit"/>, or null for an entry given as single doses. An ICU
    /// administration of an entry with a rate is an infusion lasting <see cref="Dose"/> over the rate; without one it is a
    /// single dose at an instant.
    /// </summary>
    public double? Rate { get; init; }

    /// <summary>
    /// The UCUM code of <see cref="Rate"/>'s unit, one the engine knows: a mass, a volume or <see cref="Unit"/> itself, as the
    /// dose is, per hour or minute (such as <c>mL/h</c>); set exactly when the rate is.
    /// </summary>
    public string? RateUnit { get; init; }
}
