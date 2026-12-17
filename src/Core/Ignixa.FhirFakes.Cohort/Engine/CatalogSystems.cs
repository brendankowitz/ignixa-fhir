// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Terminology;

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// The standard code system of every code-keyed catalog of <c>items</c>: the system the engine writes a code in when its
/// entry names none (<c>system</c>), fixed by the terminology the catalog is keyed by.
/// </summary>
internal static class CatalogSystems
{
    /// <summary>The standard system of the catalog named <paramref name="catalog"/> (its JSON name under <c>items</c>).</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="catalog"/> is not a code-keyed catalog.</exception>
    public static string StandardOf(string catalog) => catalog switch
    {
        "lab" or "chart" or "output" or "edTriage" or "edVitalSigns" or "microTest" or "antibiotic" => CodeSystems.Loinc,
        "diagnosis" => CodeSystems.Icd10Cm,
        "procedure" => CodeSystems.Icd10Pcs,
        "edProcedure" or "icuProcedure" or "datetimeEvent" or "organism" => CodeSystems.SnomedCt,
        "homeMedication" or "drug" => CodeSystems.RxNorm,
        _ => throw new ArgumentOutOfRangeException(nameof(catalog), catalog, "Not a code-keyed catalog of items."),
    };
}
