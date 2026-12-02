// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Engine;

/// <summary>
/// The standard code system of every code-keyed catalog of <c>items</c>: the system the engine writes a code in when its
/// entry names none (<c>system</c>), fixed by the terminology the catalog is keyed by.
/// </summary>
internal static class CatalogSystems
{
    public const string Loinc = "http://loinc.org";

    public const string SnomedCt = "http://snomed.info/sct";

    public const string Icd10Cm = "http://hl7.org/fhir/sid/icd-10-cm";

    public const string Icd10Pcs = "http://www.cms.gov/Medicare/Coding/ICD10";

    public const string RxNorm = "http://www.nlm.nih.gov/research/umls/rxnorm";

    /// <summary>The standard system of the catalog named <paramref name="catalog"/> (its JSON name under <c>items</c>).</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="catalog"/> is not a code-keyed catalog.</exception>
    public static string StandardOf(string catalog) => catalog switch
    {
        "lab" or "chart" or "output" or "edTriage" or "edVitalSigns" or "microTest" or "antibiotic" => Loinc,
        "diagnosis" => Icd10Cm,
        "procedure" => Icd10Pcs,
        "edProcedure" or "icuProcedure" or "datetimeEvent" or "organism" => SnomedCt,
        "homeMedication" or "drug" => RxNorm,
        _ => throw new ArgumentOutOfRangeException(nameof(catalog), catalog, "Not a code-keyed catalog of items."),
    };
}
