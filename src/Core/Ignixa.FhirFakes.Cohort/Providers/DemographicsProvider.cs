// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Primitives;

namespace Ignixa.FhirFakes.Cohort.Providers;

/// <summary>
/// Emits the Patient resource from the skeleton and the <c>population</c> section, with the US Core Patient elements a
/// de-identified acute-care record carries: an official name, the race, ethnicity and birth-sex extensions, the marital
/// status and the communication language.
/// </summary>
/// <remarks>
/// <para>
/// A deceased patient dies at the discharge of their last stay (an in-hospital death, decided by the skeleton), which is
/// never before birth and never before any recorded stay ends. The identifier value is the patient's medical record
/// number (<see cref="PatientContext.MedicalRecordNumber"/>) and the official name's family is the de-identified token
/// <c>Patient_{medical record number}</c>, so no generated patient bears a personal name. <c>managingOrganization</c>
/// references the facility Organization (facility = patient index / <c>topology.patientsPerFacility</c>), which the
/// <see cref="ReferenceProvider"/> emits.
/// </para>
/// <para>
/// Race and ethnicity (one OMB category each, CDC Race and Ethnicity code system), marital status (HL7 v3 MaritalStatus)
/// and language (BCP 47) are each recorded at an authored share and drawn from authored weights
/// (<c>default-model.sources.md</c>, "Patient and encounter shapes"); they are engine constants, not model values. Birth
/// sex follows administrative gender (<c>F</c>, <c>M</c>, else <c>UNK</c>) and is always recorded. Draws: one per
/// element at slot 0, which both decides its presence and picks its code, so none shifts another.
/// </para>
/// </remarks>
internal sealed class DemographicsProvider(PatientEmitter emitter, int patientsPerFacility) : ICohortProvider
{
    private const ulong RaceScope = 1;
    private const ulong EthnicityScope = 2;
    private const ulong MaritalStatusScope = 3;
    private const ulong LanguageScope = 4;

    // Authored (illustrative) recorded shares: race and ethnicity are self-reported and often unrecorded in hospital
    // records; marital status and preferred language are usually captured at registration.
    private const double RaceShare = 0.9;
    private const double EthnicityShare = 0.9;
    private const double MaritalStatusShare = 0.95;
    private const double LanguageShare = 0.95;

    // The 2020 US Census race-alone shares renormalised over the five OMB minimum categories.
    private static readonly WeightedCodes Races = new(
        "us-core-race.ombCategory",
        [
            ("2106-3", "White", 0.76),
            ("2054-5", "Black or African American", 0.15),
            ("2028-9", "Asian", 0.07),
            ("1002-5", "American Indian or Alaska Native", 0.015),
            ("2076-8", "Native Hawaiian or Other Pacific Islander", 0.005),
        ]);

    // The 2020 US Census Hispanic or Latino share (18.7%), rounded.
    private static readonly WeightedCodes Ethnicities = new(
        "us-core-ethnicity.ombCategory",
        [
            ("2135-2", "Hispanic or Latino", 0.19),
            ("2186-5", "Not Hispanic or Latino", 0.81),
        ]);

    // Authored (illustrative) around the American Community Survey's adult marital status, tilted towards widowed for an
    // older inpatient population.
    private static readonly WeightedCodes MaritalStatuses = new(
        "maritalStatus",
        [
            ("M", "Married", 0.48),
            ("S", "Never Married", 0.29),
            ("D", "Divorced", 0.11),
            ("W", "Widowed", 0.10),
            ("L", "Legally Separated", 0.02),
        ]);

    // Authored (illustrative) around the American Community Survey's languages spoken at home.
    private static readonly WeightedCodes Languages = new(
        "communication.language",
        [
            ("en", "English", 0.85),
            ("es", "Spanish", 0.11),
            ("zh", "Chinese", 0.02),
            ("vi", "Vietnamese", 0.01),
            ("ar", "Arabic", 0.01),
        ]);

    public int ProviderId => ProviderIds.Demographics;

    public string Name => "demographics";

    public void Generate(PatientContext patient, IResourceWriter writer)
    {
        PatientSkeleton skeleton = patient.Skeleton;
        string organizationId = ReferenceProvider.OrganizationId(patient.Seed, FacilityMath.Of(patient.PatientIndex, patientsPerFacility));
        CodedValue? race = Races.PickPresent(patient.Uniform(ProviderId, RaceScope, 0), RaceShare);
        CodedValue? ethnicity = Ethnicities.PickPresent(patient.Uniform(ProviderId, EthnicityScope, 0), EthnicityShare);

        var values = new PatientValues(
            Id: patient.PatientId,
            IdentifierValue: patient.MedicalRecordNumber,
            FamilyName: "Patient_" + patient.MedicalRecordNumber,
            Gender: skeleton.Gender,
            BirthDate: skeleton.BirthEpoch,
            DeceasedEpoch: skeleton.DeceasedEpoch,
            ManagingOrganizationId: organizationId,
            RaceCode: race?.Code,
            RaceDisplay: race?.Display,
            EthnicityCode: ethnicity?.Code,
            EthnicityDisplay: ethnicity?.Display,
            BirthSex: BirthSex(skeleton.Gender),
            MaritalStatus: MaritalStatuses.PickPresent(patient.Uniform(ProviderId, MaritalStatusScope, 0), MaritalStatusShare),
            Language: Languages.PickPresent(patient.Uniform(ProviderId, LanguageScope, 0), LanguageShare));
        emitter.Write(in values, patient.Output);
        patient.Commit(ResourceKind.Patient, writer);
    }

    // The US Core birth sex of an administrative gender: a synthetic patient's sex at birth is taken to match it.
    private static string BirthSex(string gender) => gender switch
    {
        "female" => "F",
        "male" => "M",
        _ => "UNK",
    };
}
