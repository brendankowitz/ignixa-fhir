---
sidebar_position: 7
title: FHIR Fakes
description: Synthetic FHIR data generation
---

# Ignixa.FhirFakes

Generate realistic synthetic FHIR data for testing and development.

## Installation

```bash
dotnet add package Ignixa.FhirFakes
```

## Quick Start

```csharp
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.Predefined;
using Ignixa.Specification;

var schemaProvider = FhirVersion.R4.GetSchemaProvider();

// Generate a patient with a clinical scenario
var scenario = schemaProvider.GetDiabeticPatient();

// Access generated resources
var patient = scenario.Patient;
var bundle = scenario.ToBundle();
```

## Generation Layers

FhirFakes uses a 4-layer architecture for generating realistic test data:

```
┌─────────────────────────────────────────┐
│    Layer 4: Population Generators       │
│   (PopulationGenerator - large scale)   │
├─────────────────────────────────────────┤
│    Layer 3: Scenarios & Predefined      │
│  (ScenarioBuilder, clinical journeys)   │
├─────────────────────────────────────────┤
│       Layer 2: States & Builders        │
│ (PatientBuilder, ObservationBuilder)    │
├─────────────────────────────────────────┤
│    Layer 1: Schema-Based Generation     │
│  (SchemaBasedFhirResourceFaker)         │
└─────────────────────────────────────────┘
```

### Layer 1: Schema-Based Resource Generation

Generate random resources based on FHIR schema metadata:

```csharp
using Ignixa.FhirFakes;

var faker = new SchemaBasedFhirResourceFaker(schemaProvider);

// Generate a random Patient resource
var patient = faker.Generate("Patient");

// Generate with a tag for test isolation
faker.WithTag("test-run-123");
var taggedPatient = faker.Generate("Patient");
```

### Layer 2: States & Builders

Fluent builders for specific resource types with realistic demographics:

```csharp
using Ignixa.FhirFakes.Builders;

// Simple patient with manual demographics
var patient = PatientBuilderFactory.Create(schemaProvider)
    .WithAge(45)
    .WithGender(g => g.Male)  // Or: .WithGender("male")
    .WithGivenName("John")
    .WithFamilyName("Smith")
    .Build();

// Realistic patient from specific city (auto: race, age, gender, zip, area code, name)
var realisticPatient = PatientBuilderFactory.Create(schemaProvider)
    .FromCity(KnownCities.Boston)
    .WithAge(45)
    .WithRealisticBMI()
    .Build();
```

#### With Identifiers

```csharp
var patient = PatientBuilderFactory.Create(schemaProvider)
    .WithAge(40)
    .WithGender(g => g.Male)
    .WithTypedIdentifier(
        "12345",
        "http://terminology.hl7.org/CodeSystem/v2-0203",
        "MR",
        "Medical Record")
    .Build();
```

#### Additional Resource Builders

Beyond `PatientBuilder` and `ObservationBuilder`, the library ships fluent builders for 13 more
resource types. Every builder follows the same shape: a static `Create(schemaProvider)` factory,
chainable `With*`/`Add*` methods, and a `Build()` that returns a `ResourceJsonNode`.

| Builder | Purpose | Notes |
|---------|---------|-------|
| `PractitionerBuilder` | Practitioners with name, NPI, and specialty qualifications | `Create(schemaProvider)` |
| `PractitionerRoleBuilder` | Links a practitioner to an organization with roles, specialties, locations | `Create(schemaProvider)` |
| `OrganizationBuilder` | Organizations with NPI/Tax ID, address, type, telecom; has `Hospital()`/`Clinic()`/`InsuranceCompany()` presets | `Create(schemaProvider)` |
| `OrganizationAffiliationBuilder` | Affiliations between organizations (networks, roles, specialties, locations, services) | `Create(schemaProvider)` |
| `LocationBuilder` | Locations, including building/floor/room hierarchies via `WithPartOf` | `Create(schemaProvider)` |
| `HealthcareServiceBuilder` | Services offered by an organization, with categories, types, and locations | `Create(schemaProvider)` |
| `CareTeamBuilder` | Care teams with participants and roles | `Create(schemaProvider)` |
| `GroupBuilder` | Actual (member-list) or descriptive groups of patients/practitioners/devices | `Create(schemaProvider)` |
| `DiagnosticReportBuilder` | Diagnostic report findings referencing one or more Observations | `Create(schemaProvider)` |
| `MedicationRequestBuilder` | Medication orders, coded or by reference, with requester and timing | `Create(schemaProvider)` |
| `MedicationDispenseBuilder` | Dispense records linked to an authorizing prescription and performer | `Create(schemaProvider)` |
| `RiskAssessmentBuilder` | Risk predictions with a `probability` value, for testing FHIR number search parameters | `Create(schemaProvider)` |
| `ValueSetBuilder` | Minimal ValueSet resources (url, name, status, version) | `Create(schemaProvider)` |

```csharp
using Ignixa.FhirFakes.Builders;

var practitioner = PractitionerBuilder.Create(schemaProvider)
    .WithName("Alice", "Anderson")
    .WithNpi("1234567890")
    .WithSpecialty("207Q00000X", system: "http://nucc.org/provider-taxonomy", display: "Family Medicine")
    .Build();

var organization = OrganizationBuilder.Create(schemaProvider)
    .WithName("Boston Medical Center")
    .WithAddress("725 Albany St", "Boston", "MA", "02118")
    .WithType("prov", display: "Healthcare Provider")
    .Build();

var request = MedicationRequestBuilder.Create(schemaProvider)
    .WithStatus("active")
    .WithIntent("order")
    .WithSubject(patient.Id!)
    .WithMedicationCodeableConcept("860975", "http://www.nlm.nih.gov/research/umls/rxnorm", "Metformin 500mg")
    .WithRequester(practitioner.Id!)
    .Build();
```

### Layer 3: Scenario Building

Build complete clinical scenarios with patient journeys:

```csharp
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.Codes;

var scenario = new ScenarioBuilder(schemaProvider)
    .WithName("Hypertension Screening")
    .WithPatient(p => p
        .WithAge(55)
        .WithGender(g => g.Male))
    .AddEncounter("Annual checkup")
    .AddObservation(VitalSigns.BloodPressureSystolic, 140m, "mmHg")
    .AddConditionOnset(FhirCode.Conditions.HypertensionEssential)
    .Build();

// Access resources
var patient = scenario.Patient;
var encounters = scenario.Encounters;
var observations = scenario.Observations;
var conditions = scenario.Conditions;
```

#### With Diagnostic Reports

```csharp
var scenario = new ScenarioBuilder(schemaProvider)
    .WithPatient(p => p.WithAge(45).WithGender(g => g.Female))
    .AddEncounter("Wellness visit")
    .AddComprehensiveMetabolicPanel()
    .AddLipidPanel()
    .AddCompleteBloodCount()
    .Build();
```

#### Medication Orders

```csharp
using Ignixa.FhirFakes.Scenarios.States;

var scenario = new ScenarioBuilder(schemaProvider)
    .WithPatient(p => p.WithAge(52))
    .AddEncounter("Diabetes follow-up")
    .AddMedicationOrder(MedicationOrderState.Metformin500mg())
    .Build();
```

### Layer 4: Population Generation

Generate large-scale populations with realistic demographics:

```csharp
using Ignixa.FhirFakes.Population;

var generator = new PopulationGenerator(schemaProvider);

// Generate 1000 patients from Massachusetts
foreach (var scenario in generator.Generate("Massachusetts", 1000))
{
    var bundle = scenario.ToBundle();
    // Post to FHIR server or save to file
}
```

#### Available States

```csharp
var generator = new PopulationGenerator(schemaProvider);

// See all available states with demographic data
foreach (var state in generator.AvailableStates)
{
    Console.WriteLine(state);
}
// Output: Arizona, California, Illinois, Massachusetts,
//         New York, Pennsylvania, Texas, Washington
```

## Patient Lifecycle Generation

`PatientLifecycleGenerator` (Layer 3) simulates a single patient's life year-by-year from birth to a
target age, executing wellness visits, immunizations, and probabilistic condition onset as it goes.
It's the per-patient engine that `PopulationGenerator` (Layer 4) drives once for every generated patient.

```csharp
using Ignixa.FhirFakes.Lifecycle;
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.Codes;

var lifecycle = new PatientLifecycleGenerator(schemaProvider)
    .WithBirthYear(1980)
    .WithGender("female")
    .AddWellnessSchedule(pediatric: true, adult: true)
    .AddImmunizationSchedule()
    .AddProbabilisticCondition(
        "Type 2 Diabetes",
        onsetAges: 40..65,
        probability: 0.15,
        scenarioFactory: sp => new ScenarioBuilder(sp)
            .AddConditionOnset(FhirCode.Conditions.DiabetesType2, severity: 2)
            .AddMedicationOrder(FhirCode.Medications.Metformin500mg, isChronic: true, frequency: "BID", reasonCode: FhirCode.Conditions.DiabetesType2));

ScenarioContext context = lifecycle.SimulateUntilAge(45);

var patient = context.Patient;
var conditions = context.Conditions; // 0 or 1 entries — probabilistic, checked once per applicable age
```

**Entry points**: `WithBirthYear`/`WithGender`/`WithGivenName`/`WithFamilyName`/`WithZipCode`/`WithAreaCode`
configure the patient generated at age 0 (delegating to `PatientBuilder` internally).
`AddWellnessSchedule(pediatric, adult)` and `AddImmunizationSchedule()` add deterministic, age-gated
events (`PediatricWellnessSchedule`, `AdultWellnessSchedule`, `ImmunizationScheduleEvent`).
`AddProbabilisticCondition(conditionName, onsetAges, probability, scenarioFactory)` registers a
condition that's rolled once per applicable age within the given `Range` and, if it hits, invokes the
`scenarioFactory` to add the clinical resources (condition, medications, etc.) at that point in the
timeline. `AddEvent(ILifecycleEvent)` accepts a custom event for anything not covered by the above.
`SimulateUntilAge(targetAge)` runs the simulation and returns the accumulated `ScenarioContext`.

`DiseaseRiskCalculator` supplies evidence-based probabilities (CDC, NHANES, Framingham, SEER) so a
condition's `probability` argument doesn't have to be a hand-picked constant:

```csharp
var riskCalc = new DiseaseRiskCalculator();
var diabetesRisk = riskCalc.CalculateDiabetesRisk(age: 50, smoker: false, bmi: 35m, familyHistory: true);
// CalculateHypertensionRisk, CalculateAsthmaRisk, CalculateCancerRisk, and CalculateStrokeRisk
// follow the same pattern — age plus risk factors in, a capped 0.0-1.0 probability out.
```

`LifecycleExampleScenarios` bundles five ready-made lifecycles built from these two types —
`GetHealthyChildLifecycle`, `GetTypicalAdultLifecycle`, `GetMetabolicSyndromeLifecycle`,
`GetPediatricAsthmaLifecycle`, and `GetElderlyMultiMorbidityLifecycle` — usable directly or as templates
for a custom lifecycle:

```csharp
using Ignixa.FhirFakes.Lifecycle;

var context = LifecycleExampleScenarios.GetTypicalAdultLifecycle(schemaProvider);
Console.WriteLine($"Conditions: {context.Conditions.Count}, Medications: {context.Medications.Count}");
```

**Relationship to Population Generation**: `PopulationGenerator.Generate(state, populationSize)` samples
a city and patient demographics via `PatientBuilderFactory.Create(schemaProvider).FromCity(city)` for
each patient, then feeds that same birth year, gender, name, zip, and area code into a fresh
`PatientLifecycleGenerator`, adds age-appropriate wellness/immunization schedules plus age/BMI/smoking/
family-history-stratified probabilistic conditions (via `DiseaseRiskCalculator`), and simulates each
patient up to their sampled current age. See [Layer 4: Population Generation](#layer-4-population-generation) above.

## Patient Profiles

`Builders/Profiles/` implements country-specific FHIR patient profiles — the extensions, identifiers,
and name-generation locale a `Patient` resource needs to conform to a given national base profile (US
Core, AU Base, UK Core). `PatientBuilder.FromCity(city)` auto-selects the right profile for a city's
country; `PatientBuilder.WithProfile(profile)` selects one explicitly.

```csharp
using Ignixa.FhirFakes.Builders;
using Ignixa.FhirFakes.Builders.Profiles;
using Ignixa.FhirFakes.Population;

// Auto-selected: FromCity resolves the country's profile via CityDemographics.GetProfile()
var ukPatient = PatientBuilderFactory.Create(schemaProvider)
    .FromCity(KnownCities.London)
    .WithAge(45)
    .Build();
// ukPatient carries a UK Core Ethnic Category extension and an NHS Number identifier
// (with a verification-status extension), generated from the London ethnic-category distribution.

// Explicit profile selection, with a required profile attribute supplied manually
var usPatient = PatientBuilderFactory.Create(schemaProvider)
    .WithProfile(PatientProfileFactory.USCore)
    .WithAge(40)
    .WithAttribute(USCorePatientProfile.UsCoreRaceAttribute, USCorePatientProfile.Race.Black)
    .Build();
```

**`IPatientProfile`** is the contract every profile implements: `NameGenerationStrategy` (locale-aware
name generation), `ProfileUrl` and `CountryCode`, `RequiredAttributes` (attribute keys
`DemographicsDataProvider` must sample), `BuildExtensions`/`BuildIdentifiers` (the profile-specific
FHIR extensions and identifiers to add), `ValidateAttributes`, `SampleProfileAttributes` (draws
profile attributes from a city's demographic distribution using a seeded `Bogus.Randomizer`), and `ApplyElements` (adds
other profile-specific elements last, so its draws never shift the patient's other values; the default adds nothing).

The US Core profile codes race and ethnicity with an `ombCategory` coding (CDC Race and Ethnicity) before the required
`text` when the value maps to an OMB category (as a race, `Hispanic`, `Arab` and `Other` keep text only). A patient whose
race label is `Hispanic` and who has no ethnicity attribute gets the ethnicity `Hispanic or Latino` (OMB `2135-2`). The
profile also records birth sex from administrative gender, and draws a marital status for adults and a preferred language
from the [`UsCoreDemographics`](#terminology) weights.

`PatientProfileFactory` centralizes lookup: `GetProfile(countryCode)` (falls back to
`DefaultPatientProfile` for an unrecognized or missing code), the `USCore`/`AUBase`/`UKCore`/`Default`
static accessors used above, and `RegisterProfile(countryCode, profile)` for adding a custom profile.

| Profile | Country | Identifier | Key extension |
|---------|---------|------------|----------------|
| `USCorePatientProfile` | US | — | Race (`us-core-race`) and ethnicity (`us-core-ethnicity`) with OMB category codings, birth sex (`us-core-birthsex`); also marital status (adults) and preferred language |
| `AUBasePatientProfile` | AU | — | Indigenous Status (ABS-coded) |
| `UKCorePatientProfile` | GB (alias `UK`) | NHS Number (Modulus-11 check digit, with verification-status extension) | Ethnic Category (ONS 2011 census codes) |
| `DefaultPatientProfile` | fallback | — | none — used when no country-specific profile is registered |

## Predefined Scenarios

Extension methods on `IFhirSchemaProvider` for common clinical scenarios:

| Scenario | Extension Method |
|----------|------------------|
| Type 2 Diabetes | `GetDiabeticPatient()` |
| Hypertension | `GetHypertensivePatient()` |
| Pregnancy Journey | `GetPregnantPatient()` |
| Asthma (Pediatric) | `GetAsthmaticChild()` |
| Wellness Visit | `GetWellnessVisit()` |
| Emergency - Chest Pain | `GetChestPainVisit()` |
| Emergency - Abdominal Pain | `GetAbdominalPainVisit()` |
| Pediatric Ear Infection | `GetPediatricEarInfection()` |
| UTI | `GetUrinaryTractInfection()` |
| Breast Cancer | `GetBreastCancerPathway()` |
| Acute MI | `GetAcuteMyocardialInfarction()` |
| COPD | `GetCOPDManagementWithExacerbations()` |
| CKD Progression | `GetChronicKidneyDiseaseProgression()` |
| Metabolic Syndrome | `GetMetabolicSyndromeProgression()` |

### Example Usage

```csharp
using Ignixa.FhirFakes.Scenarios.Predefined;

var scenario = schemaProvider.GetDiabeticPatient(
    age: 52,
    gender: "male",
    severity: 2);

// Includes:
// - Patient with specified demographics
// - Condition: Type 2 Diabetes
// - Observations: A1C, blood glucose
// - MedicationRequests: Metformin
// - Multiple follow-up encounters
```

A direct call always generates with seed `0`, so calling one scenario twice yields the same ids, even with different
arguments. To combine several patients of one scenario, or to generate new ids, invoke it through `ScenarioCatalog` with a
seed per patient:

```csharp
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Scenarios;

var diabetes = ScenarioCatalog.Find("DiabeticPatient")!;

var first = ScenarioCatalog.Invoke(
    diabetes, schemaProvider, new FakeGenerationOptions { Seed = 1 },
    new Dictionary<string, object?> { ["age"] = 52 });
var second = ScenarioCatalog.Invoke(
    diabetes, schemaProvider, new FakeGenerationOptions { Seed = 2 },
    new Dictionary<string, object?> { ["age"] = 71, ["severity"] = 4 });
```

### Programmatic Discovery

`ScenarioCatalog` and `ObservationStateCatalog` discover predefined scenarios and observation states by
reflection, so a UI (or any other consumer) can enumerate them without hard-coding extension method names:

```csharp
using Ignixa.FhirFakes.Scenarios;
using Ignixa.FhirFakes.Scenarios.States;

// List all discovered scenarios with their metadata
foreach (var scenario in ScenarioCatalog.GetAll())
{
    Console.WriteLine($"{scenario.Id}: {scenario.Title} ({scenario.Category})");
    // scenario.Domain is the ClinicalDomain (e.g. Endocrinology), or null if undeclared
    foreach (var parameter in scenario.Parameters)
    {
        Console.WriteLine($"  {parameter.Name}: {parameter.Type.Name} (min {parameter.Min}, max {parameter.Max})");
    }
}

// Find one by id (case-insensitive) and invoke it with parameter overrides
var found = ScenarioCatalog.Find("DiabeticPatient");
if (found is not null)
{
    var overrides = new Dictionary<string, object?> { ["age"] = 60, ["severity"] = 3 };
    var context = ScenarioCatalog.Invoke(found, schemaProvider, overrides);
}

// Discover observation states the same way
foreach (var name in ObservationStateCatalog.GetNames())
{
    if (ObservationStateCatalog.TryCreate(name, out var state))
    {
        // use state
    }
}
```

`ScenarioCatalog.Invoke` throws `ScenarioInvocationException` (wrapping the original exception) if the
scenario's factory method itself throws, and `ArgumentException` if a parameter override's type doesn't
match the parameter's declared CLR type. A `[Scenario]`-annotated factory method can declare an explicit
`Id` (to survive a method rename without breaking a published id) and a `Domain` (`ClinicalDomain`, e.g.
`Cardiology`, `Endocrinology`) distinct from the free-text `Category` UI grouping label.

`ScenarioCatalog.RegisterAssembly` adds an assembly whose scenarios follow the same convention. Duplicate ids are
tolerated: the first discovered wins, searching this library's scenarios first and then registered assemblies in
registration order. `Invoke` derives generated ids under the scope `catalog:{Id}`, whether the scenario uses a
`ScenarioBuilder`, a `PatientLifecycleGenerator`, a `PopulationGenerator` or its own `ScenarioContext`, so distinct catalog
scenarios get distinct ids under one seed; ids a scenario assigns explicitly are not changed, and builders with an explicit
seed keep it. A positional `null` third argument to `Invoke` matches both overloads; pass null overrides
by name (`parameterOverrides: null`).

## Reusable Scenario Fragments

Compose scenarios from common patterns:

```csharp
using Ignixa.FhirFakes.Scenarios;

var scenario = new ScenarioBuilder(schemaProvider)
    .WithPatient(p => p.WithAge(40).WithGender(g => g.Female))
    .AddEncounter("Wellness visit")
    .AddSubScenario(CommonScenarios.RecordVitalSigns())
    .AddSubScenario(CommonScenarios.BasicMetabolicPanel())
    .AddSubScenario(CommonScenarios.LipidPanel())
    .Build();
```

### Available Fragments

- `RecordVitalSigns()` - Height, weight, BMI, blood pressure
- `BasicMetabolicPanel()` - Comprehensive metabolic panel
- `CardiovascularVitals()` - Heart rate, BP, O2 saturation
- `LipidPanel()` - Cholesterol, LDL, HDL, triglycerides
- `CompleteBloodCount()` - CBC with differential

## Workflow Scenario Packs

`ScenarioBuilder` is deliberately one-scenario-one-patient. A workflow scenario pack sits one layer
above it: it composes several `ScenarioContext`s (and non-patient resources like practitioners) into a
single `ResourceGraph`, optionally links them together with a post-processing enricher, and returns a
bundle-ready result. Use this layer when a fixture needs more than one patient in the same graph — e.g.
a practitioner's daily appointment schedule linking multiple patients, encounters, and a shared
practitioner roster.

### Building a graph: `WorkflowGraphBuilder`

`WorkflowGraphBuilder` is a fluent wrapper over `ResourceGraph`. It lets you register
`IResourceGraphEnricher` factories while the graph is still being assembled, then applies them, in
registration order, once at `Build()` time:

```csharp
using Ignixa.FhirFakes.Workflow;

var workflowGraph = new WorkflowGraphBuilder();

// Add resources/scenarios as they're generated
workflowGraph.AddScenario(practitionerContext);
workflowGraph.AddScenario(patientEncounterContext);

// Register an enricher factory — invoked at Build() time, not here, so it can read
// graph state (e.g. every practitioner/patient added so far) that doesn't exist yet
workflowGraph.WithEnrichers(graph => new AppointmentSchedulingEnricher(practitioners, appointmentSubjects, scheduleDate));

var graph = workflowGraph.Build(new ResourceGraphEnrichmentContext
{
    SchemaProvider = schemaProvider,
    Faker = faker,
    Clock = TimeProvider.System,
});
```

An `IResourceGraphEnricher` mutates a `ResourceGraph` in place — adding workflow-only resources
(appointments, lists, document references) and cross-referencing them into resources already in the
graph. Implementations should be stateless with respect to execution so one configured instance is safe
to reuse.

### Discovering and invoking packs: `WorkflowScenarioCatalog`

Predefined workflow packs are public static methods on public types in a `*.Workflow.Predefined`
namespace, discovered by reflection — the same convention `ScenarioCatalog` uses for single-patient
scenarios, but returning `WorkflowScenarioResult` instead of `ScenarioContext`:

```csharp
using Ignixa.FhirFakes.Workflow;

foreach (var pack in WorkflowScenarioCatalog.GetAll())
{
    Console.WriteLine($"{pack.Id}: {pack.Title} ({pack.Category})");
}

var found = WorkflowScenarioCatalog.Find("DailyAppointmentSchedule");
if (found is not null)
{
    var overrides = new Dictionary<string, object?> { ["practitionerCount"] = 2, ["appointmentCount"] = 20 };
    var result = WorkflowScenarioCatalog.Invoke(found, schemaProvider, new WorkflowScenarioOptions { Seed = 42 }, overrides);

    // result.Graph is the assembled ResourceGraph; result.Manifest describes what was generated
    Console.WriteLine(result.Manifest.ResourceCountsByType["Appointment"]);
}
```

**Determinism:** for the built-in packs, and for custom packs that draw only from the options they are given,
`WorkflowScenarioOptions.Seed` (default 0) and `.Clock` (default `FakeClock.Reference`), together with `Tag` and the
pack's parameters, determine the output: with the same library versions, the same options produce byte-identical
resources, ids and timestamps.

`WorkflowScenarioCatalog.Invoke` throws `ScenarioInvocationException` (wrapping the original exception)
if the pack's factory method itself throws.

#### Registering private workflow packs

A downstream consumer can ship its own workflow packs without forking scenario-discovery logic by
registering its assembly:

```csharp
WorkflowScenarioCatalog.RegisterAssembly(typeof(MyCompany.Fixtures.Workflow.Predefined.MyPackScenario).Assembly);

// Now discoverable through the same catalog as built-in packs
var pack = WorkflowScenarioCatalog.Find("MyPack");
```

Registration is idempotent and additive. The namespace convention is matched by suffix
(`*.Workflow.Predefined`), not by owning assembly, so a private pack's namespace does not need to live
under `Ignixa.FhirFakes` — only its last two segments need to be `Workflow.Predefined`.

### Composing bundles: `ResourceBundleComposer`

Once a `ResourceGraph` is assembled, `ResourceBundleComposer` — the same shared composer
`ScenarioContext.ToBundle()`/`ToBatchBundle()` use — turns it into a transaction or batch `Bundle`,
identically shaped to a scenario's output:

```csharp
using Ignixa.FhirFakes;

var transactionBundle = ResourceBundleComposer.ToTransactionBundle(result.Graph.AllResources);
// urn:uuid fullUrls + POST requests — the server assigns ids and resolves cross-references.

var batchBundle = ResourceBundleComposer.ToBatchBundle(result.Graph.AllResources);
// ResourceType/id fullUrls + PUT requests — for resources that already carry their final ids.
```

A bundle holds each `ResourceType/id` once. A resource added twice with identical content gets one entry; two different
resources with the same type and id throw `ArgumentException`, usually because separate graphs were generated under one
seed. Give each scenario its own seed (see [Predefined Scenarios](#example-usage)).

See [Workflow Command](#workflow-command) in the CLI Tool section below for command-line usage.

## Code Constants

The library provides SNOMED, LOINC, and RxNorm codes:

```csharp
using Ignixa.FhirFakes.Scenarios.Codes;

// Conditions (SNOMED CT)
FhirCode.Conditions.DiabetesType2
FhirCode.Conditions.Hypertension
FhirCode.Conditions.Asthma

// Vital Signs (LOINC)
VitalSigns.BloodPressureSystolic
VitalSigns.BloodPressureDiastolic
VitalSigns.BodyWeight
VitalSigns.BodyHeight
VitalSigns.BMI

// Lab Observations (LOINC)
LabObservations.Glucose
LabObservations.HemoglobinA1c
LabObservations.Cholesterol
```

## Export to NDJSON

```csharp
var generator = new PopulationGenerator(schemaProvider);

await using var writer = File.CreateText("population.ndjson");

foreach (var scenario in generator.Generate("California", 100))
{
    foreach (var resource in scenario.AllResources)
    {
        var json = resource.SerializeToString();
        await writer.WriteLineAsync(json);
    }
}
```

## Test Isolation with Tags

```csharp
var testTag = Guid.NewGuid().ToString();
var seed = Random.Shared.Next(); // log it to reproduce the data

var scenario = new ScenarioBuilder(schemaProvider, seed)
    .WithTag(testTag)
    .WithPatient(p => p.WithAge(40))
    .AddEncounter("Visit")
    .Build();

var bundle = scenario.ToBundle();

// All resources in the bundle are tagged
// Search with: GET /Patient?_tag={testTag}
```

The tag limits what a search returns; it does not change ids. Tests that write by id into a shared server also need a
seed of their own, or they overwrite each other's resources.

## CLI Tool

The `ignixa-fakes` tool generates FHIR test data from the command line.

:::tip Large, reproducible cohorts
For deterministic acute-care cohorts of hospital patients as NDJSON, from 100 patients to a petabyte, sharded and ready
for `$import`, use the alpha `ignixa-cohort` tool. See [FHIR Fakes Cohorts](./fhir-fakes-cohorts.md).
:::

### Installation

```bash
dotnet tool install --global Ignixa.FhirFakes.Cli
```

### Scenario Command

Generate predefined clinical scenarios as transaction bundles:

```bash
# Generate a diabetic patient scenario
ignixa-fakes r4 scenario DiabeticPatient --out ./output

# Generate with resolved references (batch bundle instead of transaction)
ignixa-fakes r4 scenario HypertensivePatient --out ./output --resolved-references

# Validate generated resources against schema
ignixa-fakes r4 scenario WellnessVisit --out ./output --validate

# Override a scenario parameter (repeatable), e.g. patient age and severity
ignixa-fakes r4 scenario DiabeticPatient --out ./output --param age=60 --param severity=3

# List available scenarios
ignixa-fakes help scenarios
```

`--param name=value` is repeatable and matches by parameter name (case-insensitive); the raw string is
parsed into the parameter's declared CLR type (int, decimal, bool, string, or enum) using invariant
culture. An unknown parameter name or an unparseable value exits with code `2`.

**Output**: `{version}-bundle-{scenario}-{bundleId}.json` (transaction or batch bundle; the bundle id derives from its contents)

### Population Command

Generate realistic patient populations:

```bash
# Generate 100 patients from Massachusetts as a single transaction bundle
ignixa-fakes r4 population --from Massachusetts --count 100 --out ./output

# Generate as separate batch bundles (one per patient)
ignixa-fakes r4 population --from Boston --count 50 --out ./output --resolved-references

# Generate as NDJSON files (one file per resource type)
ignixa-fakes r4 population --from California --count 1000 --out ./output --ndjson
```

**Output formats**:

| Option | Output Files |
|--------|--------------|
| (default) | Single `{version}-bundle-population-{state}-{count}-seed{seed}[-at{instant}].json` transaction bundle |
| `--resolved-references` | Multiple `{version}-bundle-population-{state}-{count}-{n}-seed{seed}[-at{instant}].json` batch bundles |
| `--ndjson` | One LF-delimited `{version}-population-{state}-{type}-{count}-seed{seed}[-at{instant}].ndjson` file per resource type |

The `-at{instant}` suffix (`-at{yyyyMMddTHHmmssZ}`, or `-at{yyyyMMddTHHmmssfffffffZ}` when the instant has fractional
seconds) is appended after `seed{seed}` only when `--reference-time` differs from the default.

The `--ndjson` format creates one file per resource type (Patient, Observation, Condition, and so on), with `\n` line endings on every platform, suitable for bulk import.

`--from` takes a state, or a known city that selects its state. Any other value is a usage error (exit code `2`) that lists the valid states, and nothing is written. The command honours cancellation (Ctrl+C).

### Resource Command

Generate individual resources based on schema. This command now supports edge-case perturbation, seeded reproducibility, and density control.

```bash
# Generate a random Patient resource
ignixa-fakes r4 resource Patient --out ./output

# Generate with explicit demographics
ignixa-fakes r4 resource Patient --out ./output --firstname Jane --surname Doe --from Boston

# Generate a seeded, reproducible Patient
ignixa-fakes r4 resource Patient --out ./output --seed 42

# Generate with all edge-case families applied and validate the result
ignixa-fakes r4 resource Patient --out ./output --edge-cases --seed 42 --validate

# Apply only the unicode and temporal families
ignixa-fakes r4 resource Patient --out ./output --edge-cases unicode,temporal --seed 42

# Apply a single category
ignixa-fakes r4 resource Patient --out ./output --edge-cases unicode.rtl --seed 42

# Include non-validity-preserving strategies (MayViolate / AlwaysInvalid) for negative testing
ignixa-fakes r4 resource Patient --out ./output --edge-cases --include-invalid --validate

# Generate an Observation in a specific clinical state
ignixa-fakes r4 resource Observation BloodGlucose --out ./output

# Generate any resource type at maximum density (all optional elements populated)
ignixa-fakes r4 resource AllergyIntolerance --out ./output --density maximum

# Generate at maximum density with a clinical theme so coded fields agree with each other
ignixa-fakes r4 resource Procedure --out ./output --density maximum --theme orthopedic-surgery

# Omit --theme for a random (but still coherent) theme per resource
ignixa-fakes r4 resource Procedure --out ./output --density maximum

# Disable theming entirely (pre-theming behavior: every coded field picked independently)
ignixa-fakes r4 resource Procedure --out ./output --density maximum --theme none
```

**Exit codes for scripting / CI:**

| Code | Meaning |
|------|---------|
| `0` | Success |
| `1` | Runtime error (generation or I/O failure, an unseeded run that finds an existing resource or manifest, `--validate` failing without `--include-invalid`, or a validation infrastructure failure, which exits `1` even with `--include-invalid`), or a command-line parse error (a missing required option or argument, an unknown option, or a value of the wrong type such as `--seed abc`) |
| `2` | Usage error (an invalid `--reference-time` or `--theme` value, a missing or unknown state for a minimal-density Observation, unknown `--edge-cases` selector, unknown `--density` value, unsupported resource type, including an unknown type with `--density maximum`) |

An unknown `--edge-cases` selector fails with exit code `2` before anything is written.

When `--edge-cases` is specified without `--seed`, the CLI prints the auto-generated seed so you can replay the run:

```
Seed: 1234567890  (pass --seed 1234567890 to replay)
```

**Supported types:** at `minimal` density (the default) the command generates `Patient` and `Observation <stateName>`
(a named observation state); every other type needs `--density realistic` or `--density maximum`. `--firstname`,
`--surname` and `--from` configure the minimal Patient, and the minimal Observation's subject is the Patient that
`resource Patient` generates with the same seed and the same patient options. For `--from`, a known city sets the address
city, state and postal code and samples that city's demographics; any other value (including a state name) is written
verbatim as the address city.

**Output files:**

For Patient and Observation (minimal density), the output filename is `{version}-patient-{id}.json` or `{version}-observation-{stateName}-{id}.json`. For non-minimal density, the filename is `{version}-{resourcetype}-{density}-{id}.json`. When `--reference-time` differs from the default, the `-at{instant}` suffix described for `population` is added before `.json`. With `--seed`, each observation state gets its own id, so seeded runs for different states write different files.

When edge cases are applied, a sidecar `.manifest.json` file is written alongside the resource file (see [Edge-Case Manifest](#edge-case-manifest)).

**Existing files.** A run with `--seed` replaces the resource at its path and replaces its `.manifest.json`, or removes it
when the run applies no edge cases. Both files are staged before either is published, but publishing the pair is not
atomic, and seeded runs against the same path must not run concurrently. A run without `--seed` never replaces an
existing resource or manifest: it exits with code `1` if either exists, and if another run's manifest appears while it
writes, it keeps that manifest and exits with code `1`.

### Workflow Command

Generate a predefined [workflow scenario pack](#workflow-scenario-packs) as a transaction or batch
bundle, plus a separate workflow manifest that the `scenario` command does not write:

```bash
# Generate the built-in daily-schedule workflow pack (transaction bundle, default)
ignixa-fakes r4 workflow DailyAppointmentSchedule --out ./output --seed 42

# Override pack parameters
ignixa-fakes r4 workflow DailyAppointmentSchedule --out ./output --param practitionerCount=3 --param appointmentCount=30

# Batch bundle (resolved ResourceType/id references) instead of transaction
ignixa-fakes r4 workflow DailyAppointmentSchedule --out ./output --resolved-references

# Tag every generated resource for test isolation, and validate the output
ignixa-fakes r4 workflow DailyAppointmentSchedule --out ./output --tag my-test-run --validate
```

**Output**: one `{version}-workflow-{scenario}-{bundleId}.json` bundle file, plus a
`{version}-workflow-{scenario}-{bundleId}-manifest.json` describing the scenario id, seed, primary resource
type, and per-type resource counts. The bundle id derives from the bundle's contents.

### Command Reference

| Command | Options |
|---------|---------|
| `scenario <name>` | `--out`, `--seed`, `--reference-time`, `--resolved-references`, `--validate`, `--param name=value` (repeatable) |
| `population` | `--out`, `--from`, `--count`, `--seed`, `--reference-time`, `--resolved-references`, `--ndjson` |
| `resource <type> [stateName]` | `--out`, `--firstname`, `--surname`, `--from`, `--validate`, `--edge-cases [selectors]`, `--seed`, `--reference-time`, `--include-invalid`, `--density`, `--theme`, `--verbose` |
| `workflow <name>` | `--out`, `--seed`, `--reference-time`, `--tag`, `--resolved-references`, `--validate`, `--param name=value` (repeatable) |
| `help scenarios` | Lists all available predefined scenarios |

## Deterministic / Reproducible Generation

Generation is reproducible by default. With a fixed clock, the same `Ignixa.FhirFakes` (and Bogus) versions, the same
configuration and seed, and the same sequence of generation calls produce byte-identical JSON, including resource ids
and `meta.lastUpdated`. A builder must be seeded before it samples: draws made earlier are not reproducible.

| Surface | Default | Reproducible from |
|---|---|---|
| `ScenarioBuilder`, predefined scenarios, `ScenarioCatalog.Invoke` | seed `0` | `FakeGenerationOptions` (seed and clock) |
| `PopulationGenerator` | seed `0`; patient *i* depends on `(state, seed, clock, i)`, its ids and seeds on `(state, seed, i)` | `Generate(state, count, seed)` (clock of an enclosing `ScenarioCatalog.Invoke`, else the reference clock) or `Generate(state, count, options)` |
| `PatientLifecycleGenerator` | seed `0` | `WithSeed(int)`, `WithClock(TimeProvider)` |
| Workflow packs (`WorkflowScenarioCatalog`) | seed `0`, reference clock | `WorkflowScenarioOptions.Seed`, `.Clock` (built-in packs, and custom packs that draw only from those options) |
| Standalone builders (`PatientBuilder`, `ObservationBuilder`, ...) and `SchemaBasedFhirResourceFaker` | new ids and values on every build | `PatientBuilder.WithSeed(int)`; `SchemaBasedFhirResourceFaker(schemaProvider, seed[, clock])` (`Clock` is init-only); other builders: `WithId(...)` (timestamps follow `WithClock`/`WithLastUpdated`) |

An `EdgeCasePipeline` seed controls only which mutations apply and their values; the resource being mutated is
reproducible only if it was itself generated reproducibly.

**No wall clock.** Every timestamp (`meta.lastUpdated`, ages, birth years, scenario start dates, care-plan periods) is
computed from a `TimeProvider` that defaults to `FakeClock.Reference`, fixed at `2025-01-01T00:00:00Z`. Pass another
clock to move generated data in time, or `TimeProvider.System` to opt back into wall-clock time. A `DateTime` you pass
without a kind, such as a scenario start date, is written as UTC.

```csharp
using Ignixa.FhirFakes.Generation;
using Ignixa.FhirFakes.Scenarios;

// Seed 0 and the reference clock: identical output on every run and machine, for the same library versions
var first = new ScenarioBuilder(schemaProvider).WithPatient(p => p.WithAge(52)).AddEncounter("Visit").Build();

// Another seed, anchored at another instant
var options = new FakeGenerationOptions { Seed = 7, Clock = FakeClock.At(new DateTimeOffset(2030, 6, 1, 0, 0, 0, TimeSpan.Zero)) };
var second = new ScenarioBuilder(schemaProvider, options).WithPatient(p => p.WithAge(52)).AddEncounter("Visit").Build();

// A predefined scenario with options
var scenario = ScenarioCatalog.Find("DiabeticPatient")!;
var context = ScenarioCatalog.Invoke(scenario, schemaProvider, options);

// Standalone builders: unique unless seeded (PatientBuilder.WithSeed) or given an id (WithId); timestamps follow the
// builder's clock. Seed a builder before it samples: draws made before WithSeed are not reproducible.
var patient = PatientBuilderFactory.Create(schemaProvider, seed: 42)
    .WithClock(TimeProvider.System)
    .WithAge(35)
    .Build();
```

**Isolation.** Inside a scenario each state draws Bogus randomizers and ids from streams keyed by the seed and a scope
path, in this order:

1. the enclosing scope, if any: a population patient's state and index, or `catalog:{Id}` under
   `ScenarioCatalog.Invoke`;
2. `scenario:{Name}`, the builder's name (unnamed builders share `scenario:Unnamed Scenario`);
3. the state's key: its `StateId`, or its type, name and code (goal states are keyed by their description code; predefined care plans by a stable name per factory, and a custom care plan by its `Name` or `StateId`),
   numbered by occurrence among siblings that share the key;
4. nested scopes for sub-scenarios, chosen branches and lifecycle events;
5. the purpose of the draw and a counter.

Under one seed, unnamed builders therefore generate the same ids, as do builders with the same name and direct calls of one
predefined scenario, whatever their arguments; distinct catalog scenarios and distinct population patients get distinct
ids. Inserting a state whose key differs from its siblings' leaves their streams
unchanged (apart from references to the new resource). Siblings that share a key are numbered by occurrence, so
inserting or reordering one changes the values and ids of those after it. Values derived from shared simulation state,
such as `CurrentTime` after a `DelayState`, can change downstream output. Lifecycles key their ids by the patient's
demographics (gender, birth year, names, postal code, area code) and populations by state and patient index, so different
demographics or states under one seed get different ids; lives that differ only in their events share ids and need a seed
each.

`ScenarioContext.NewId`, `CreateRandomizer` and `CreateFaker` use the scope of the state being run, which only a builder or
generator sets. A state executed directly (`state.Execute(new ScenarioContext(), faker)`) has no scope of its own: states
run in one context are told apart by a counter, but the first resource of a type has the same id in every context with the
same seed. Give each such context its own seed. A `Faker` from `CreateFaker` anchors `Date` and `Person` to the clock.

**Patient builders in scenarios.** A `PatientBuilderState` seeds the builders its factory or configure callback
construct when they are constructed, so everything they sample is reproducible. The first builder takes the state's seed
and later ones a seed each, so relatives built inside the callback get ids of their own. The configure callback may return a
replacement builder; it receives the scenario clock and, unless already set, a seed and the scenario's patient id. A builder
constructed elsewhere is seeded only when it is returned, so draws it made earlier are not reproducible.

**Values resolved at execution.** `GoalState.TargetDate`, `CarePlanState.PeriodEnd` and
`OrganizationState.OrganizationName` on states created by the factory methods are resolved from the scenario clock and
entropy when the state executes. Before then the date getters return `null` and the name getter returns a generic label.

:::warning Breaking change
Versions before this change generated new values, ids and wall-clock timestamps on every unseeded scenario, population,
lifecycle and workflow run. Now two unseeded runs produce the same patients and ids. To generate distinct data, for
example several scenarios written into one FHIR server, pass a distinct seed per run: `new ScenarioBuilder(schemaProvider,
seed)`, `ScenarioCatalog.Invoke` with `FakeGenerationOptions` for a predefined scenario, or a seeded `ScenarioContext` for
states executed directly. To keep "now"-relative timestamps,
pass `TimeProvider.System` as the clock. Seeded `PatientBuilder` output keeps its random draws, but ages, birth years and
`meta.lastUpdated` now follow the clock (`PatientBuilder.Age` is computed from it when the age was set through
`WithBirthDate` or `WithBirthYear`), and US Core patients gain OMB codings, birth sex, marital status (adults) and a
preferred language.
:::

### Determinism primitives

`Ignixa.FhirFakes.Determinism` exposes the platform-independent building blocks behind reproducible generation; their
values are frozen, so a change to them is a breaking change.

| Type | Purpose |
|---|---|
| `StableHash` | 64/128-bit hashing of bytes and strings, identical on every platform. Byte spans hash without allocating; string overloads encode to UTF-8 in stack storage or a pooled buffer. |
| `KeyedRandom`, `DrawKey` | Counter-based draws: each value is a hash of `(seed, entity, stream, scope, slot)`, so a draw never depends on earlier draws. |
| `DeterministicIds` | RFC 9562 UUID version 8 ids derived from a seed, a domain, a discriminator, a scope and a local key. |
| `DeterministicMath` | `Exp`, `Log`, `Erf`, normal CDF and quantile built from correctly rounded IEEE operations only. |
| `WeightedChoice<T>` | Picks from a weighted table with one uniform draw, by binary search over cumulative weights. `PickIndex(u, out lower, out upper)` returns the selected index and its normalized interval `[lower, upper)`, so the draw can be rescaled to sample within the chosen entry. |

```csharp
using Ignixa.FhirFakes.Determinism;

double u = KeyedRandom.Uniform(new DrawKey(Seed: 42, Entity: 7, Stream: 1, Scope: 0, Slot: 3));
string id = DeterministicIds.Derive(seed: 42, domain: 0x6D79617070UL, discriminator: 1, scope: 7, localKey: "visit-1");
```

### CLI

`scenario`, `population` and `workflow` default to seed `0`; `resource` output is new on every run unless `--seed` is
given. Every generating command accepts `--reference-time`, an ISO 8601 date or date-time (for example `2030-06-01` or
`2030-06-01T00:00:00Z`; no offset means UTC; default `2025-01-01T00:00:00Z`). A time without a date is rejected.

```bash
# Reproducible by default; pass another seed for different data
ignixa-fakes r4 population --from Massachusetts --count 100 --out ./output --seed 7

# Anchor generated timestamps at another instant
ignixa-fakes r4 scenario DiabeticPatient --out ./output --reference-time 2030-06-01T00:00:00Z

# Explicit seed for a single resource
ignixa-fakes r4 resource Patient --out ./output --seed 42

# With --edge-cases and no --seed, resource prints the seed it drew so the run can be replayed
ignixa-fakes r4 resource Patient --out ./output --edge-cases
# Seed: 1234567890  (pass --seed 1234567890 to replay)
```

## Terminology

`Ignixa.FhirFakes.Terminology` holds reference data shared by the builders and by
[FHIR Fakes Cohorts](./fhir-fakes-cohorts.md): `CodeSystems` (canonical code-system URIs, including ICD-10-CM and
ICD-10-PCS beside WHO ICD-10), `UsCoreUrls` (profile and extension URLs) and `UsCoreDemographics`: the OMB race and
ethnicity categories (CDC Race and Ethnicity code system), HL7 v3 marital status and BCP 47 language codes, the birth sex
mapping, and weight tables with their public sources (2020 US Census race-alone and Hispanic or Latino shares, American
Community Survey adult marital status, and an illustrative preferred-language table). `FhirCode.Systems` aliases
`CodeSystems`.

## Data-Quality Faults

`Ignixa.FhirFakes.DataQuality` describes realistic data-quality faults (`FaultKind`: unit variants, missing units,
sentinel values, float noise, reduced date precision, trailing whitespace, placeholder text, free-text-only codes, local
code systems, corrected statuses, dropped links, duplicates, implausible values and boilerplate narrative). Unlike the
[edge-case pipeline](#edge-case--fuzz-data-generation), which stresses parsers with hostile values, these reproduce the mess
of real clinical records, each at a rate.

`DataQualityPipeline` applies the single-resource faults to a generated resource. Each fault is selected independently
with probability `min(1, rate × scale)`, decided from `(seed, resource type and id, fault, probability)` alone, so
changing one fault's rate never changes which resources another fault is selected for. A selected fault applies only
when the resource has an eligible target that does not overlap an element an earlier fault changed; faults apply in
`FaultKind` order, and a fault with no such target is not recorded. `meta` (of the resource or any contained resource)
is never targeted. Faults keep a valid resource valid against the base specification: `FreeTextCode` and
`CodeSystemFallback` skip elements with a required binding (such as `Condition.clinicalStatus`); `MissingUnit` skips the
quantity types whose invariants need a unit (`Age`, `Count`, `Distance`, `Duration`, `MoneyQuantity`) and `FloatNoise` a `Count` and a
probability of 100; and, because the specification compares their bounds, unit and number faults skip a `Range` and
`ReducedDatePrecision` skips a `Period` with both bounds. Profile rules are not consulted. A local code-system URI is required whenever the effective `CodeSystemFallback` probability is
positive. Every applied fault is recorded in a `MutationManifest`.

```csharp
using Ignixa.FhirFakes.DataQuality;
using Ignixa.FhirFakes.EdgeCases;

var pipeline = new DataQualityPipeline(
    seed: 42,
    schemaProvider,
    new Dictionary<FaultKind, double> { [FaultKind.MissingUnit] = 0.05, [FaultKind.TrailingWhitespace] = 0.02 },
    scale: 1.0,
    localCodeSystem: new Uri("http://example.org/fhir/CodeSystem/local"));

MutationManifest manifest = pipeline.Apply(observation);
```

`DataQualityPipeline.SupportedFaults` lists the faults it applies. The graph-level faults (`DroppedOptionalLink`,
`ExactDuplicate`, `DuplicateIdentifier`) and those that need clinical context (`ImplausibleValue`,
`BoilerplateNarrative`) are rejected; [FHIR Fakes Cohorts](./fhir-fakes-cohorts.md#messiness) applies them.

`FaultValues` holds the values the faults write, shared with the cohort engine: the placeholder text (`Placeholder`),
the sentinel number (`SentinelValue`), the appended whitespace (`TrailingWhitespace`), the corrected status
(`CorrectedStatus`) and the float-noise transform (`WithFloatNoise`, the next representable double, written in
invariant round-trip form). Like the decisions, these values are frozen.

---

## Edge-Case / Fuzz Data Generation

Edge-case generation produces *valid-but-hostile* FHIR resources that stress parsers, validators, rendering layers, and data pipelines without requiring a separate fuzzing harness. It is layered over the existing realistic generators as a seeded decorator pass and is entirely opt-in.

### Concept

After a resource is fully constructed, the `EdgeCasePipeline` walks the schema-typed element tree and applies one eligible strategy per leaf. Targeting is schema-driven: the pipeline knows each leaf's FHIR type (`string`, `date`, `dateTime`, etc.) and whether it carries a required binding. This means:

- Free-text string and markdown fields receive unicode and string-boundary mutations.
- Date and dateTime fields receive temporal mutations.
- Bound codes, system URIs, reference values, and ids are never mutated.

### Edge-Case Catalog

The default catalog ships three families containing 15 strategies. Select by family name or individual category name (case-insensitive).

**`unicode` family** — mutates unbound `string` / `markdown` leaves:

| Category | Description | `ValidityIntent` |
|---|---|---|
| `unicode.cjk` | Replaces text with CJK (Chinese/Japanese/Korean) characters | `PreservesValidity` |
| `unicode.rtl` | Replaces text with right-to-left script (Arabic / Hebrew) | `PreservesValidity` |
| `unicode.combining` | Appends combining diacritical marks to each base character | `PreservesValidity` |
| `unicode.emoji` | Injects emoji (including ZWJ sequences and surrogate pairs) | `PreservesValidity` |
| `unicode.zero-width` | Injects zero-width characters (U+200B, U+200C, U+200D, U+FEFF) between code points | `PreservesValidity` |
| `unicode.multi-script-long` | Replaces text with a long (~40-fragment) string mixing Latin, CJK, RTL, Cyrillic, and emoji | `PreservesValidity` |

**`temporal` family** — mutates `date` / `dateTime` leaves:

| Category | Description | `ValidityIntent` |
|---|---|---|
| `temporal.leap-year` | Sets the date to Feb 29 of a leap year | `PreservesValidity` |
| `temporal.year-boundary` | Sets the date to Dec 31 or Jan 1 | `PreservesValidity` |
| `temporal.far-past` | Sets the date to a far-past but spec-valid date (e.g., `0001-01-01`) | `PreservesValidity` |
| `temporal.far-future` | Sets the date to a far-future but spec-valid date (e.g., `9999-12-31`) | `PreservesValidity` |
| `temporal.partial-precision` | Reduces date to year-only (`yyyy`) or year-month (`yyyy-MM`) precision | `PreservesValidity` |

**`string` family** (`StringBoundary`) — mutates unbound `string` / `markdown` leaves:

| Category | Description | `ValidityIntent` |
|---|---|---|
| `string.max-length` | Replaces text with a 4096-character ASCII string | `PreservesValidity` |
| `string.injection-like` | Replaces text with SQL/HTML/template-injection-resembling payloads (robustness testing, not a security feature) | `PreservesValidity` |
| `string.control-chars` | Injects C0 control characters — these are disallowed by the FHIR `string` grammar | `MayViolate` |
| `string.whitespace-only` | Sets text to whitespace-only — may fail profile validation | `MayViolate` |
| `string.empty-present` | Sets text to empty string — unconditionally invalid per FHIR spec | `AlwaysInvalid` |

**Validity by default.** The pipeline applies only `PreservesValidity` strategies unless `--include-invalid` (CLI) is set or `includeNonValidityPreserving: true` is passed directly to `EdgeCasePipeline.Apply`. Opting in enables `MayViolate` and `AlwaysInvalid` strategies for negative testing.

**`string.injection-like` note:** the payloads (SQL fragments, HTML, template expressions) are plain FHIR `string` values. They test that downstream renderers and storage layers handle hostile content correctly. This is a correctness-robustness feature, not a security testing tool.

**Families not yet implemented:** `Cardinality` and `Structural` are defined in `EdgeCaseFamily` and reserved for future strategies.

### Library Usage

```csharp
using Ignixa.FhirFakes.Builders;
using Ignixa.FhirFakes.EdgeCases;

// Apply all strategies with an auto-derived seed (derived from WithSeed if set)
var builder = PatientBuilderFactory.Create(schemaProvider, seed: 42)
    .WithAge(45)
    .WithEdgeCases();

var patient = builder.Build();
var manifest = builder.LastEdgeCaseManifest; // non-null after Build()

// Apply only the unicode family
var builder2 = PatientBuilderFactory.Create(schemaProvider, seed: 42)
    .WithEdgeCases(selectors: ["unicode"]);

// Apply a specific category with an explicit edge-case seed
var builder3 = PatientBuilderFactory.Create(schemaProvider)
    .WithEdgeCases(seed: 99, selectors: ["unicode.rtl", "temporal"]);

// Include non-validity-preserving strategies (for negative testing)
// Use EdgeCasePipeline directly or the CLI --include-invalid flag;
// PatientBuilder.WithEdgeCases does not expose this flag — the pipeline default
// is PreservesValidity-only. Pass includeNonValidityPreserving to EdgeCasePipeline
// directly when you need that behaviour in code.
```

`WithEdgeCases(int? seed = null, IEnumerable<string>? selectors = null)` parameters:

| Parameter | Behaviour when omitted |
|-----------|----------------------|
| `seed` | Derived from `WithSeed` if set; otherwise drawn from the builder's randomizer |
| `selectors` | All registered strategies are applied |

After calling `Build()`, read the manifest from `PatientBuilder.LastEdgeCaseManifest`.

### Edge-Case Manifest

Every resource generated with edge cases emits a `MutationManifest`. The CLI writes it as a sidecar file alongside the resource (e.g., `r4-patient-{id}.manifest.json`). In code, it is available as `PatientBuilder.LastEdgeCaseManifest`.

Manifest JSON structure:

```json
{
  "resourceId": "a1b2c3d4-...",
  "seed": 1234567890,
  "mutations": [
    {
      "category": "unicode.cjk",
      "path": "name[0].family",
      "before": "Smith",
      "after": "山田太郎",
      "description": "Replaced free-text with CJK characters"
    },
    {
      "category": "temporal.leap-year",
      "path": "birthDate",
      "before": "1979-03-15",
      "after": "2000-02-29",
      "description": "Set date to Feb 29 of a leap year"
    }
  ]
}
```

The manifest is a replay record. To reproduce the exact output, re-run `EdgeCasePipeline` with the same `seed` against the same input resource and strategy set.

### Extending the Catalog

Register custom strategies against the catalog before passing it to the pipeline:

```csharp
using Ignixa.FhirFakes.EdgeCases;

var catalog = EdgeCaseCatalog.CreateDefault();
catalog.Register(new MyCustomStrategy());

var strategies = catalog.Resolve(selectors: null); // all strategies including custom
var pipeline = new EdgeCasePipeline(seed: 42, schemaProvider);
var manifest = pipeline.Apply(resource, strategies);
```

---

## Generation Density

`GenerationDensity` controls which elements `SchemaBasedFhirResourceFaker.Generate` emits. It is a generation concern separate from the edge-case catalog.

| Value | Behaviour |
|-------|-----------|
| `Minimal` | Required elements only. This is the default. |
| `Realistic` | Currently behaves identically to `Minimal` (reserved for future realistic optional-field selection). |
| `Maximum` | Required elements plus every optional element populated. |

### Library Usage

```csharp
var faker = new SchemaBasedFhirResourceFaker(schemaProvider)
{
    Density = GenerationDensity.Maximum
};

var fullyPopulatedPatient = faker.Generate("Patient");
var fullyPopulatedAllergyIntolerance = faker.Generate("AllergyIntolerance");
```

Or with a seed:

```csharp
var faker = new SchemaBasedFhirResourceFaker(schemaProvider, seed: 42)
{
    Density = GenerationDensity.Maximum
};
```

### CLI

Pass `--density minimal|realistic|maximum` to the `resource` command:

```bash
ignixa-fakes r4 resource AllergyIntolerance --out ./output --density maximum
ignixa-fakes r4 resource Patient --out ./output --density maximum --seed 42
```

**Important:** when `--density` is `realistic` or `maximum`, the `resource` command uses the schema-based generator for any resource type and **ignores** `--firstname`, `--surname`, `--from`, and the Observation `stateName` specialisation. The filename includes the density label: `{version}-{resourcetype}-{density}-{id}.json`.

### Theme-Consistent Generation

Without a shared theme, sibling coded fields on one resource are picked independently and can be
clinically incoherent (e.g. a `Procedure` with an unrelated `category`, `code`, and `bodySite`). `Theme`
(a `ClinicalDomain`, e.g. `Cardiology`, `Endocrinology`, `OrthopedicSurgery`) keeps coded picks on one
resource drawn from the same clinical specialty wherever the curated code pools have a tagged match,
falling back to the full pool otherwise.

**Density and Theme are orthogonal.** Density controls *which* elements are generated (required-only at
`Minimal`, required plus every optional at `Maximum`); Theme controls the *clinical coherence* of
whichever coded elements do get generated. Theme therefore applies to any coded element that gets
populated at **any** density — including required coded elements at `Minimal`. It is not a
`Maximum`-density-only feature.

```csharp
var faker = new SchemaBasedFhirResourceFaker(schemaProvider)
{
    Density = GenerationDensity.Maximum,
    Theme = ClinicalDomain.OrthopedicSurgery   // optional — omit to auto-pick one random theme per Generate() call
};

var procedure = faker.Generate("Procedure");
```

| `Theme` value | Behaviour |
|---|---|
| unset (`null`, the default) | A random `ClinicalDomain` is picked once per `Generate()` call and used for every themed pick on that resource. |
| `ClinicalDomain.Unspecified` | Theming disabled — every coded field is picked independently from the full pool (pre-theming behaviour). |
| Any other `ClinicalDomain` | Every themed pick on the resource is drawn from that domain's tagged codes, falling back to the full pool if a value set has no tagged match. |

Only the curated `Conditions`, `Medications`, `Observations`, and `Procedures` code pools are tagged in
this initial pass — value sets resolved via `IValueSetProvider` (not the curated pools) are unaffected.

### CLI

```bash
ignixa-fakes r4 resource Procedure --out ./output --density maximum --theme orthopedic-surgery
ignixa-fakes r4 resource Procedure --out ./output --density maximum --theme none
```

`--theme` accepts a `ClinicalDomain` name in kebab-case or PascalCase (case-insensitive), or `none` to
disable theming. Omit it for a random (but still coherent) theme per resource.

---

## FHIR Version Support

```csharp
using Ignixa.Specification;

// R4
var r4Schema = FhirVersion.R4.GetSchemaProvider();
var scenario = new ScenarioBuilder(r4Schema)
    .WithPatient(p => p.WithAge(30))
    .Build();

// R5
var r5Schema = FhirVersion.R5.GetSchemaProvider();
var scenario = new ScenarioBuilder(r5Schema)
    .WithPatient(p => p.WithAge(30))
    .Build();
```

## Related Documentation

- [Core SDK Overview](/docs/core-sdk/overview)
- [Validation](/docs/core-sdk/validation)
- [FHIR Fakes Cohorts](/docs/core-sdk/fhir-fakes-cohorts)
