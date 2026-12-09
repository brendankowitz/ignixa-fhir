// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Terminology;

/// <summary>
/// Canonical URIs of the code systems generated data is coded in, as the FHIR terminology registry names them.
/// </summary>
public static class CodeSystems
{
    /// <summary>LOINC.</summary>
    public const string Loinc = "http://loinc.org";

    /// <summary>SNOMED CT.</summary>
    public const string SnomedCt = "http://snomed.info/sct";

    /// <summary>RxNorm.</summary>
    public const string RxNorm = "http://www.nlm.nih.gov/research/umls/rxnorm";

    /// <summary>CDC vaccine administered (CVX).</summary>
    public const string Cvx = "http://hl7.org/fhir/sid/cvx";

    /// <summary>WHO ICD-10 (the international edition).</summary>
    public const string Icd10 = "http://hl7.org/fhir/sid/icd-10";

    /// <summary>ICD-10 Clinical Modification, the US diagnosis edition.</summary>
    public const string Icd10Cm = "http://hl7.org/fhir/sid/icd-10-cm";

    /// <summary>ICD-10 Procedure Coding System, the US inpatient procedure edition.</summary>
    public const string Icd10Pcs = "http://www.cms.gov/Medicare/Coding/ICD10";

    /// <summary>UCUM units of measure.</summary>
    public const string Ucum = "http://unitsofmeasure.org";

    /// <summary>HL7 v3 ActCode, which carries the encounter class codes.</summary>
    public const string V3ActCode = "http://terminology.hl7.org/CodeSystem/v3-ActCode";

    /// <summary>HL7 v3 MaritalStatus.</summary>
    public const string V3MaritalStatus = "http://terminology.hl7.org/CodeSystem/v3-MaritalStatus";

    /// <summary>The CDC Race and Ethnicity code system, which US Core race and ethnicity codings use.</summary>
    public const string CdcRaceAndEthnicity = "urn:oid:2.16.840.1.113883.6.238";

    /// <summary>BCP 47 language tags, which US Core's language value set uses.</summary>
    public const string Bcp47 = "urn:ietf:bcp:47";
}
