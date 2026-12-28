// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------
using Ignixa.FhirFakes.Scenarios.Codes;

namespace Ignixa.FhirFakes.Terminology;

/// <summary>
/// The demographic vocabularies of the US Core Patient profile with cited population weights: OMB race and ethnicity
/// categories (CDC Race and Ethnicity code system), birth sex, HL7 v3 marital status and BCP 47 languages.
/// </summary>
/// <remarks>
/// Displays are the defining terminology's own text. Each weight table cites its public source; weights are relative and
/// are normalized when drawn.
/// </remarks>
public static class UsCoreDemographics
{
    /// <summary>OMB race category White.</summary>
    public static readonly FhirCode White = new(CodeSystems.CdcRaceAndEthnicity, "2106-3", "White");

    /// <summary>OMB race category Black or African American.</summary>
    public static readonly FhirCode BlackOrAfricanAmerican = new(CodeSystems.CdcRaceAndEthnicity, "2054-5", "Black or African American");

    /// <summary>OMB race category Asian.</summary>
    public static readonly FhirCode Asian = new(CodeSystems.CdcRaceAndEthnicity, "2028-9", "Asian");

    /// <summary>OMB race category American Indian or Alaska Native.</summary>
    public static readonly FhirCode AmericanIndianOrAlaskaNative = new(CodeSystems.CdcRaceAndEthnicity, "1002-5", "American Indian or Alaska Native");

    /// <summary>OMB race category Native Hawaiian or Other Pacific Islander.</summary>
    public static readonly FhirCode NativeHawaiianOrOtherPacificIslander = new(CodeSystems.CdcRaceAndEthnicity, "2076-8", "Native Hawaiian or Other Pacific Islander");

    /// <summary>OMB ethnicity category Hispanic or Latino.</summary>
    public static readonly FhirCode HispanicOrLatino = new(CodeSystems.CdcRaceAndEthnicity, "2135-2", "Hispanic or Latino");

    /// <summary>OMB ethnicity category Not Hispanic or Latino.</summary>
    public static readonly FhirCode NotHispanicOrLatino = new(CodeSystems.CdcRaceAndEthnicity, "2186-5", "Not Hispanic or Latino");

    /// <summary>Marital status Married.</summary>
    public static readonly FhirCode Married = new(CodeSystems.V3MaritalStatus, "M", "Married");

    /// <summary>Marital status Never Married.</summary>
    public static readonly FhirCode NeverMarried = new(CodeSystems.V3MaritalStatus, "S", "Never Married");

    /// <summary>Marital status Divorced.</summary>
    public static readonly FhirCode Divorced = new(CodeSystems.V3MaritalStatus, "D", "Divorced");

    /// <summary>Marital status Widowed.</summary>
    public static readonly FhirCode Widowed = new(CodeSystems.V3MaritalStatus, "W", "Widowed");

    /// <summary>Marital status Legally Separated.</summary>
    public static readonly FhirCode LegallySeparated = new(CodeSystems.V3MaritalStatus, "L", "Legally Separated");

    /// <summary>Language English.</summary>
    public static readonly FhirCode English = new(CodeSystems.Bcp47, "en", "English");

    /// <summary>Language Spanish.</summary>
    public static readonly FhirCode Spanish = new(CodeSystems.Bcp47, "es", "Spanish");

    /// <summary>Language Chinese.</summary>
    public static readonly FhirCode Chinese = new(CodeSystems.Bcp47, "zh", "Chinese");

    /// <summary>Language Vietnamese.</summary>
    public static readonly FhirCode Vietnamese = new(CodeSystems.Bcp47, "vi", "Vietnamese");

    /// <summary>Language Arabic.</summary>
    public static readonly FhirCode Arabic = new(CodeSystems.Bcp47, "ar", "Arabic");

    /// <summary>The five OMB minimum race categories.</summary>
    public static IReadOnlyList<FhirCode> OmbRaceCategories { get; } =
        [White, BlackOrAfricanAmerican, Asian, AmericanIndianOrAlaskaNative, NativeHawaiianOrOtherPacificIslander];

    /// <summary>The two OMB ethnicity categories.</summary>
    public static IReadOnlyList<FhirCode> OmbEthnicityCategories { get; } = [HispanicOrLatino, NotHispanicOrLatino];

    /// <summary>
    /// The 2020 US Census race-alone shares (61.6%, 12.4%, 6.0%, 1.1% and 0.2%) renormalised over the five OMB categories
    /// and rounded to two decimals (the two smallest to 0.005, kept non-zero) so the table sums to 1. People reporting
    /// another race or more than one race are not represented. The cohort engine draws from this table, so changing a
    /// weight changes its output.
    /// </summary>
    public static IReadOnlyList<WeightedCode> RaceWeights { get; } =
    [
        new(White, 0.76),
        new(BlackOrAfricanAmerican, 0.15),
        new(Asian, 0.07),
        new(AmericanIndianOrAlaskaNative, 0.015),
        new(NativeHawaiianOrOtherPacificIslander, 0.005),
    ];

    /// <summary>The 2020 US Census Hispanic or Latino share (18.7%), rounded.</summary>
    public static IReadOnlyList<WeightedCode> EthnicityWeights { get; } =
    [
        new(HispanicOrLatino, 0.19),
        new(NotHispanicOrLatino, 0.81),
    ];

    /// <summary>
    /// The US Census Bureau American Community Survey's marital status of adults, rounded: about 48% married, 34% never
    /// married, 11% divorced, 6% widowed and 2% separated.
    /// </summary>
    public static IReadOnlyList<WeightedCode> AdultMaritalStatusWeights { get; } =
    [
        new(Married, 0.48),
        new(NeverMarried, 0.34),
        new(Divorced, 0.11),
        new(Widowed, 0.06),
        new(LegallySeparated, 0.02),
    ];

    /// <summary>
    /// Preferred language for care. Authored (illustrative) around the American Community Survey's languages spoken at home
    /// (English only about 78%, Spanish about 13%, Chinese, Vietnamese and Arabic among the next most common), with most
    /// bilingual patients preferring English for care.
    /// </summary>
    public static IReadOnlyList<WeightedCode> PreferredLanguageWeights { get; } =
    [
        new(English, 0.85),
        new(Spanish, 0.11),
        new(Chinese, 0.02),
        new(Vietnamese, 0.01),
        new(Arabic, 0.01),
    ];

    /// <summary>
    /// The US Core birth sex code taken to match an administrative gender: <c>F</c> for female, <c>M</c> for male, else
    /// <c>UNK</c>.
    /// </summary>
    /// <param name="administrativeGender">An administrative-gender code (<c>female</c>, <c>male</c>, <c>other</c>, <c>unknown</c>).</param>
    public static string BirthSexOf(string? administrativeGender) => administrativeGender switch
    {
        "female" => "F",
        "male" => "M",
        _ => "UNK",
    };
}
