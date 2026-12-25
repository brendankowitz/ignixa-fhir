// -------------------------------------------------------------------------------------------------
// Copyright (c) Ignixa Contributors. All rights reserved.
// Licensed under the MIT License (MIT). See LICENSE in the repo root for license information.
// -------------------------------------------------------------------------------------------------

using Ignixa.Abstractions;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Ignixa.FhirFakes.Builders;
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Lifecycle;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.Codes;
using Ignixa.FhirFakes.Scenarios.States;
using Ignixa.Specification;
using FhirCode = Ignixa.FhirFakes.Scenarios.Codes.FhirCode;

namespace Ignixa.FhirFakes.Population;

/// <summary>
/// Generates large-scale patient populations with realistic demographic distributions.
/// </summary>
/// <remarks>
/// Orchestrates:
/// - Demographic sampling from real US cities (DemographicsDataProvider)
/// - Culturally appropriate name generation (LocalBasedNameGenerator + Bogus locales)
/// - Full lifecycle simulation from birth to current age (PatientLifecycleGenerator)
/// - Age/race-stratified disease risk modeling (DiseaseRiskCalculator)
///
/// Patients generated during a <see cref="ScenarioCatalog"/> invocation are also keyed by the scenario's id, so two
/// scenarios never share patients.
///
/// Example:
/// Generate 1,000 patients from Massachusetts with demographics matching Boston census data.
/// </remarks>
/// <param name="schemaProvider">The schema provider for the FHIR version to generate.</param>
/// <exception cref="ArgumentNullException"><paramref name="schemaProvider"/> is <see langword="null"/>.</exception>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Random is used for test data generation only")]
public class PopulationGenerator(IFhirSchemaProvider schemaProvider)
{
    private readonly IFhirSchemaProvider _schemaProvider = schemaProvider ?? throw new ArgumentNullException(nameof(schemaProvider));
    private readonly DemographicsDataProvider _demographics = DemographicsDataProvider.CreateDefault();
    private readonly DiseaseRiskCalculator _riskCalculator = new();

    /// <summary>
    /// Gets all available cities with demographic data.
    /// </summary>
    public IReadOnlyList<CityDemographics> AvailableCities => _demographics.Cities;

    /// <summary>
    /// Gets all available state names for population generation.
    /// </summary>
    /// <example>
    /// Available states: Arizona, California, Illinois, Massachusetts, New York, Pennsylvania, Texas, Washington
    /// </example>
    public IReadOnlyList<string> AvailableStates => _demographics.States;

    /// <summary>
    /// Generates a population of patients for a specific US state, with the options of an enclosing
    /// <see cref="ScenarioCatalog.Invoke(DiscoveredScenario, IFhirSchemaProvider, FakeGenerationOptions, IReadOnlyDictionary{string, object?}?)"/>
    /// or else seed 0 and <see cref="FakeClock.Reference"/>, so the result is identical on every call.
    /// </summary>
    /// <param name="state">US state name (e.g., "Massachusetts", "California", "Texas")</param>
    /// <param name="populationSize">Number of patients to generate (e.g., 100, 1000, 10000)</param>
    /// <returns>A lazily evaluated sequence of one <see cref="ScenarioContext"/> per patient, each holding the patient's
    /// complete medical history; each enumeration generates the patients again. A <paramref name="populationSize"/> of
    /// zero or less yields an empty sequence.</returns>
    /// <example>
    /// var generator = new PopulationGenerator(schemaProvider);
    /// foreach (var patient in generator.Generate("Massachusetts", 1000))
    /// {
    ///     // Each context holds one patient with demographics matching Massachusetts census data
    ///     var bundle = patient.ToBundle();
    /// }
    /// </example>
    public IEnumerable<ScenarioContext> Generate(string state, int populationSize)
    {
        var invocation = AmbientGenerationOptions.Capture();
        return GeneratePatients(state, populationSize, invocation?.Options ?? FakeGenerationOptions.Default, invocation?.ScopeSegment);
    }

    /// <summary>
    /// Generates a reproducible population with <paramref name="seed"/> and the clock of an enclosing
    /// <see cref="ScenarioCatalog.Invoke(DiscoveredScenario, IFhirSchemaProvider, FakeGenerationOptions, IReadOnlyDictionary{string, object?}?)"/>
    /// (else <see cref="FakeClock.Reference"/>): patient <c>i</c> depends only on (<paramref name="state"/>,
    /// <paramref name="seed"/>, clock, <c>i</c>), so the same seed and clock always yield the same patients and a
    /// larger population extends a smaller one.
    /// </summary>
    /// <param name="state">US state name (e.g., "Massachusetts", "California", "Texas")</param>
    /// <param name="populationSize">Number of patients to generate</param>
    /// <param name="seed">The run seed.</param>
    /// <returns>A lazily evaluated sequence of one <see cref="ScenarioContext"/> per patient; each enumeration generates
    /// the same patients again. A <paramref name="populationSize"/> of zero yields an empty sequence.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="state"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="populationSize"/> is negative.</exception>
    public IEnumerable<ScenarioContext> Generate(string state, int populationSize, int seed)
    {
        var invocation = AmbientGenerationOptions.Capture();
        return Generate(state, populationSize, (invocation?.Options ?? FakeGenerationOptions.Default) with { Seed = seed }, invocation?.ScopeSegment);
    }

    /// <summary>
    /// Generates a reproducible population with the seed and clock in <paramref name="options"/>: patient <c>i</c>
    /// depends only on (state, seed, clock, <c>i</c>). Patients of different states or indexes get distinct ids.
    /// </summary>
    /// <param name="state">US state name (e.g., "Massachusetts", "California", "Texas")</param>
    /// <param name="populationSize">Number of patients to generate</param>
    /// <param name="options">The run seed and clock.</param>
    /// <returns>A lazily evaluated sequence of one <see cref="ScenarioContext"/> per patient; each enumeration generates
    /// the same patients again. A <paramref name="populationSize"/> of zero yields an empty sequence.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="state"/> or <paramref name="options"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="populationSize"/> is negative.</exception>
    /// <remarks>Arguments are validated when this method is called, not when the sequence is enumerated.</remarks>
    public IEnumerable<ScenarioContext> Generate(string state, int populationSize, FakeGenerationOptions options) =>
        Generate(state, populationSize, options, AmbientGenerationOptions.CurrentScope);

    private IEnumerable<ScenarioContext> Generate(string state, int populationSize, FakeGenerationOptions options, string? invocationScope)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(populationSize);

        return GeneratePatients(state, populationSize, options, invocationScope);
    }

    // Unvalidated, so the shipped two-argument overload keeps its original behaviour: a negative size yields nothing and
    // a missing state fails on enumeration. The invocation scope is captured by the caller, because the sequence may be
    // enumerated after the invocation ended.
    private IEnumerable<ScenarioContext> GeneratePatients(string state, int populationSize, FakeGenerationOptions options, string? invocationScope)
    {
        for (int i = 0; i < populationSize; i++)
        {
            yield return GeneratePatient(state, i, options, invocationScope);
        }
    }

    private ScenarioContext GeneratePatient(string state, int index, FakeGenerationOptions options, string? invocationScope)
    {
        // Keys every draw and id of the patient by the enclosing invocation, state and index, so populations of different
        // scenarios or states under one seed never share ids.
        var patientScope = string.Create(CultureInfo.InvariantCulture, $"population:{state}/patient/{index}");
        if (invocationScope is not null)
        {
            patientScope = invocationScope + '\u001F' + patientScope;
        }

        var patientSeed = GenerationEntropy.DeriveSeed(options.Seed, patientScope);
        var random = new Bogus.Randomizer(GenerationEntropy.DeriveSeed(patientSeed, "selection"));

        // 1. Select city (weighted by population)
        var city = _demographics.SelectCity(state, random);

        // 2. Sample demographics using PatientBuilder (race, age, gender, name, zip, area code)
        var patientBuilder = PatientBuilderFactory.Create(_schemaProvider, GenerationEntropy.DeriveSeed(patientSeed, "demographics"))
            .WithClock(options.Clock)
            .FromCity(city)
            .WithName()
            .WithRealisticBMI();

        // 3. Extract sampled demographics for lifecycle simulation
        var age = patientBuilder.Age!.Value;
        var birthYear = AgeHelper.BirthYearFromAge(age, options.Clock.GetUtcNow().UtcDateTime);

        // 4. Configure lifecycle generator with sampled demographics
        var lifecycle = new PatientLifecycleGenerator(_schemaProvider)
            .WithSeed(options.Seed)
            .WithEntityScope(patientScope)
            .WithClock(options.Clock)
            .WithBirthYear(birthYear)
            .WithGender(patientBuilder.Gender!)
            .WithGivenName(patientBuilder.GivenName)
            .WithFamilyName(patientBuilder.FamilyName)
            .WithZipCode(patientBuilder.ZipCode)
            .WithAreaCode(patientBuilder.AreaCode)
            .AddWellnessSchedule(pediatric: age < 18, adult: age >= 18)
            .AddImmunizationSchedule();

        // 5. Add age/race-stratified probabilistic conditions
        AddProbabilisticConditions(lifecycle, age, patientBuilder.BMI!.Value, random);

        // 6. Simulate lifecycle until current age
        return lifecycle.SimulateUntilAge(age);
    }

    private void AddProbabilisticConditions(PatientLifecycleGenerator lifecycle, int currentAge, decimal bmi, Bogus.Randomizer random)
    {
        // Smoking prevalence: 13.7% (CDC 2021)
        var isSmoker = random.Double() < 0.137;

        // Family history: 30% (general estimate)
        var hasFamilyHistory = random.Double() < 0.30;

        // Type 2 Diabetes (age 40+)
        if (currentAge >= 40)
        {
            var diabetesRisk = _riskCalculator.CalculateDiabetesRisk(
                age: currentAge,
                smoker: isSmoker,
                bmi: bmi,
                familyHistory: hasFamilyHistory
            );

            lifecycle.AddProbabilisticCondition(
                "Type2Diabetes",
                40..90,
                diabetesRisk,
                DiabetesOnsetScenario);
        }

        // Essential Hypertension (age 35+)
        if (currentAge >= 35)
        {
            var hypertensionRisk = _riskCalculator.CalculateHypertensionRisk(
                age: currentAge,
                bmi: bmi,
                hasDiabetes: false // Will be updated dynamically if diabetes develops
            );

            lifecycle.AddProbabilisticCondition(
                "Hypertension",
                35..90,
                hypertensionRisk,
                sp => new ScenarioBuilder(sp)
                    .AddConditionOnset(FhirCode.Conditions.HypertensionEssential)
                    .AddMedicationOrder(FhirCode.Medications.Lisinopril10mg)
            );
        }

        // Asthma (pediatric: ages 1-17)
        if (currentAge >= 1 && currentAge <= 17)
        {
            var asthmaRisk = _riskCalculator.CalculateAsthmaRisk(
                age: currentAge,
                hasAllergies: random.Double() < 0.25 // 25% have allergies
            );

            lifecycle.AddProbabilisticCondition(
                "Asthma",
                1..17,
                asthmaRisk,
                sp => new ScenarioBuilder(sp)
                    .AddConditionOnset(FhirCode.Conditions.Asthma)
                    .AddMedicationOrder(FhirCode.Medications.Albuterol)
            );
        }

        // Cancer (age 50+)
        if (currentAge >= 50)
        {
            var cancerRisk = _riskCalculator.CalculateCancerRisk(
                age: currentAge,
                smoker: isSmoker,
                familyHistory: hasFamilyHistory
            );

            // Don't add the scenario builder here to keep it simple
            // (Cancer management is complex - defer to future implementation)
        }
    }

    /// <summary>
    /// Builds the Type 2 Diabetes onset scenario applied when a population patient develops diabetes:
    /// diagnosis, monitoring labs (HbA1c and fasting glucose), and first-line medication.
    /// </summary>
    internal static ScenarioBuilder DiabetesOnsetScenario(IFhirSchemaProvider schemaProvider) =>
        new ScenarioBuilder(schemaProvider)
            .AddConditionOnset(FhirCode.Conditions.DiabetesType2)
            .AddObservation(ObservationState.HemoglobinA1c())
            .AddObservation(ObservationState.BloodGlucose())
            .AddMedicationOrder(FhirCode.Medications.Metformin500mg);
}
