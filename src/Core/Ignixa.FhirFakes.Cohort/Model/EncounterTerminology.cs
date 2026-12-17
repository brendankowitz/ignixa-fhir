// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

namespace Ignixa.FhirFakes.Cohort.Model;

/// <summary>
/// The closed vocabularies of a hospital encounter's <c>hospitalization</c>: the codes of the HL7 code systems
/// <c>http://terminology.hl7.org/CodeSystem/admit-source</c> and
/// <c>http://terminology.hl7.org/CodeSystem/discharge-disposition</c> with their displays. Two codes are reserved for
/// the engine, so the model's weights may not name them: <see cref="EmergencyAdmitSource"/> is the admit source of
/// exactly the stays that arrive through the ED, and <see cref="ExpiredDisposition"/> the disposition of exactly the
/// last stay of a patient who dies.
/// </summary>
internal static class EncounterTerminology
{
    public const string AdmitSourceSystem = "http://terminology.hl7.org/CodeSystem/admit-source";

    public const string DischargeDispositionSystem = "http://terminology.hl7.org/CodeSystem/discharge-disposition";

    public const string EmergencyAdmitSource = "emd";

    public const string ExpiredDisposition = "exp";

    private static readonly (string Code, string Display)[] AdmitSources =
    [
        ("hosp-trans", "Transferred from other hospital"),
        ("emd", "From accident/emergency department"),
        ("outp", "From outpatient department"),
        ("born", "Born in hospital"),
        ("gp", "General Practitioner referral"),
        ("mp", "Medical Practitioner/physician referral"),
        ("nursing", "From nursing home"),
        ("psych", "From psychiatric hospital"),
        ("rehab", "From rehabilitation facility"),
        ("other", "Other"),
    ];

    private static readonly (string Code, string Display)[] DischargeDispositions =
    [
        ("home", "Home"),
        ("alt-home", "Alternative home"),
        ("other-hcf", "Other healthcare facility"),
        ("hosp", "Hospice"),
        ("long", "Long-term care"),
        ("aadvice", "Left against advice"),
        ("exp", "Expired"),
        ("psy", "Psychiatric hospital"),
        ("rehab", "Rehabilitation"),
        ("snf", "Skilled nursing facility"),
        ("oth", "Other"),
    ];

    /// <summary>The admit source codes the model's weights may name: every code but <see cref="EmergencyAdmitSource"/>.</summary>
    public static IEnumerable<string> WeightedAdmitSources => AdmitSources.Select(entry => entry.Code).Where(code => code != EmergencyAdmitSource);

    /// <summary>The disposition codes the model's weights may name: every code but <see cref="ExpiredDisposition"/>.</summary>
    public static IEnumerable<string> WeightedDischargeDispositions =>
        DischargeDispositions.Select(entry => entry.Code).Where(code => code != ExpiredDisposition);

    /// <summary>The display of admit source <paramref name="code"/>, or null when the code system has no such code.</summary>
    public static string? AdmitSourceDisplay(string code) => Display(AdmitSources, code);

    /// <summary>The display of discharge disposition <paramref name="code"/>, or null when the code system has no such code.</summary>
    public static string? DischargeDispositionDisplay(string code) => Display(DischargeDispositions, code);

    private static string? Display((string Code, string Display)[] table, string code)
    {
        foreach ((string candidate, string display) in table)
        {
            if (string.Equals(candidate, code, StringComparison.Ordinal))
            {
                return display;
            }
        }

        return null;
    }
}
