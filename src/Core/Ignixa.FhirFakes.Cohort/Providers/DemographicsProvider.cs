// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.FhirFakes.Cohort.Emit;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Primitives;
using Ignixa.FhirFakes.Terminology;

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
/// number (<see cref="PatientContext.MedicalRecordNumber"/>) and the official name's family is the synthetic token
/// <c>Synthetic-{medical record number}</c>, unique per patient, so no generated patient bears a personal name. <c>managingOrganization</c>
/// references the facility Organization (facility = patient index / <c>topology.patientsPerFacility</c>), which the
/// <see cref="ReferenceProvider"/> emits.
/// </para>
/// <para>
/// Race and ethnicity (one OMB category each, CDC Race and Ethnicity code system), marital status (HL7 v3 MaritalStatus)
/// and language (BCP 47) are each recorded at an authored share and drawn from the cited weights of Ignixa.FhirFakes'
/// <see cref="UsCoreDemographics"/> (marital status tilted for an inpatient population; <c>default-model.sources.md</c>,
/// "Patient and encounter shapes"); they are engine constants, not model values. Birth sex follows
/// administrative gender (<c>F</c>, <c>M</c>, else <c>UNK</c>) and is always recorded. Draws: one per element at slot 0,
/// which both decides its presence and picks its code, so none shifts another.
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

    // The shared US Core weights: 2020 US Census race-alone and Hispanic or Latino shares.
    private static readonly WeightedCodes Races = WeightedCodes.Of("race", CodeSystems.CdcRaceAndEthnicity, UsCoreDemographics.RaceWeights);
    private static readonly WeightedCodes Ethnicities = WeightedCodes.Of("ethnicity", CodeSystems.CdcRaceAndEthnicity, UsCoreDemographics.EthnicityWeights);

    // Authored (illustrative): the American Community Survey's adult marital status (UsCoreDemographics.AdultMaritalStatusWeights)
    // tilted towards widowed for an older inpatient population.
    private static readonly WeightedCodes MaritalStatuses = WeightedCodes.Of(
        "marital status",
        CodeSystems.V3MaritalStatus,
        [
            new(UsCoreDemographics.Married, 0.48),
            new(UsCoreDemographics.NeverMarried, 0.29),
            new(UsCoreDemographics.Divorced, 0.11),
            new(UsCoreDemographics.Widowed, 0.10),
            new(UsCoreDemographics.LegallySeparated, 0.02),
        ]);

    private static readonly WeightedCodes Languages = WeightedCodes.Of("language", CodeSystems.Bcp47, UsCoreDemographics.PreferredLanguageWeights);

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
            FamilyName: "Synthetic-" + patient.MedicalRecordNumber,
            Gender: skeleton.Gender,
            BirthDate: skeleton.BirthEpoch,
            DeceasedEpoch: skeleton.DeceasedEpoch,
            ManagingOrganizationId: organizationId,
            RaceCode: race?.Code,
            RaceDisplay: race?.Display,
            EthnicityCode: ethnicity?.Code,
            EthnicityDisplay: ethnicity?.Display,
            BirthSex: UsCoreDemographics.BirthSexOf(skeleton.Gender),
            MaritalStatus: MaritalStatuses.PickPresent(patient.Uniform(ProviderId, MaritalStatusScope, 0), MaritalStatusShare),
            Language: Languages.PickPresent(patient.Uniform(ProviderId, LanguageScope, 0), LanguageShare));
        emitter.Write(in values, patient.Output);
        patient.Commit(ResourceKind.Patient, writer);
    }
}
