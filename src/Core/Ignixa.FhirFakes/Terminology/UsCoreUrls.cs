// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
namespace Ignixa.FhirFakes.Terminology;

/// <summary>
/// US Core profile and extension URLs.
/// </summary>
public static class UsCoreUrls
{
    /// <summary>The US Core Patient profile.</summary>
    public const string PatientProfile = "http://hl7.org/fhir/us/core/StructureDefinition/us-core-patient";

    /// <summary>The US Core race extension: up to five <c>ombCategory</c> codings, detailed codings and a required <c>text</c>.</summary>
    public const string RaceExtension = "http://hl7.org/fhir/us/core/StructureDefinition/us-core-race";

    /// <summary>
    /// The US Core ethnicity extension: like the race extension, but with at most one <c>ombCategory</c> coding, detailed
    /// codings and a required <c>text</c>.
    /// </summary>
    public const string EthnicityExtension = "http://hl7.org/fhir/us/core/StructureDefinition/us-core-ethnicity";

    /// <summary>The US Core birth sex extension (<c>valueCode</c>).</summary>
    public const string BirthSexExtension = "http://hl7.org/fhir/us/core/StructureDefinition/us-core-birthsex";
}
