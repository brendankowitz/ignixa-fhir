# Feature: FHIR Faker

Test data generation library for creating realistic FHIR resources across versions.

## Investigations

| Investigation | Status | Date | Description |
|---------------|--------|------|-------------|
| [layered-architecture](investigations/layered-architecture.md) | Proposed | 2025-12-02 | 4-layer architecture design (Resources → Scenarios → Lifecycles → Populations) |
| [scenario-generation](investigations/scenario-generation.md) | Proposed | 2025-12-02 | Advanced scenario generation with state machines and temporal logic |
| [validation-issues](investigations/validation-issues.md) | Viable | 2025-12-02 | Choice type violations and cross-version field compatibility issues |
| [cross-version-compatibility](investigations/cross-version-compatibility.md) | Viable | 2025-12-02 | Schema-driven approach for STU3/R4/R4B/R5/R6 support |
| [enhancement-proposals](investigations/enhancement-proposals.md) | Viable | 2025-12-11 | PatientBuilder and ObservationBuilder enhancements for E2E testing |
| [scenario-builder](investigations/scenario-builder.md) | Viable | 2025-12-05 | CareTeam support, custom identifiers, StateId pattern |
| [state-id-pattern](investigations/state-id-pattern.md) | Viable | 2025-12-05 | Cross-state resource references using StateId |
| [improvements-summary](investigations/improvements-summary.md) | Complete | 2025-12-02 | Implementation summary of cross-version compatibility work |
| [adversarial-data-generation](investigations/adversarial-data-generation.md) | In Progress | 2026-06-16 | Edge-case/fuzz data as a first-class type — extensible category catalog + seeded decorator pipeline, validity measured & bucketed |
| [theme-consistent-generation](investigations/theme-consistent-generation.md) | MVP Implemented | 2026-07-04 | Carry a clinical "theme" through generation so sibling coded fields on one resource stay semantically coherent, independent of density |
| [uk-core-patient-profile](investigations/uk-core-patient-profile.md) | Implemented | 2026-07-04 | UKCorePatientProfile (NHS number + ONS ethnic category) and London, following the US Core/AU Base pattern |
| [country-aware-postal-codes](investigations/country-aware-postal-codes.md) | Implemented | 2026-07-04 | Fixed `SampleZipCode`'s US-shaped numeric-suffix logic — was already producing invalid postcodes for Melbourne/Sydney/Amsterdam |
| [workflow-context-data-generation](investigations/workflow-context-data-generation.md) | MVP Implemented | 2026-07-04 | Workflow-shaped fixture data, transaction/batch bundle composition, and extension seams for downstream context consumers |

## Overview

The FHIR Faker library generates synthetic FHIR resources for testing and development purposes. It follows a layered architecture:

1. **Layer 1: Random Valid Resources** - Schema-driven resource generation
2. **Layer 2: Scenarios** - Temporal sequences of clinical events
3. **Layer 3: Patient Lifecycles** - Full patient journeys from birth to death
4. **Layer 4: Population Generation** - Realistic demographic distributions

## Current Status

- Layer 1: 100% complete (SchemaBasedFhirResourceFaker; density control; seeded generation; theme-consistent code selection via `Theme`/`ClinicalDomain`, independent of density)
- Layer 2: 75% complete (ScenarioBuilder with 15+ state types; PatientBuilder seeding and edge-case decoration)
- Layer 3: implemented (`PatientLifecycleGenerator` — birth-to-current-age simulation with wellness/immunization schedules and age/race/BMI-stratified probabilistic condition onset; CLI-wired)
- Layer 4: implemented (`PopulationGenerator` — census-weighted city sampling driving per-patient Layer 3 lifecycle simulation; CLI-wired via the `population` command)
- Predefined scenario/observation-state discovery: complete and public (`ScenarioCatalog`, `ObservationStateCatalog` in the core library — previously CLI-only reflection helpers, now a stable, attribute-driven API any consumer can use)
- Edge-case subsystem: complete (`unicode`, `temporal`, `string` families; extensible catalog; seeded pipeline; manifest output; CLI integration via `--edge-cases`, `--seed`, `--include-invalid`)

## Key Components

- `SchemaBasedFhirResourceFaker` - Core resource generator; exposes `Density` property (`Minimal` / `Realistic` / `Maximum`), a `Theme` property (`ClinicalDomain?`) for clinically-coherent code selection, and a seeded constructor for reproducible output
- `ClinicalDomain` - Coarse clinical-specialty taxonomy (mirrors `Specialties.cs`) used to filter curated code pools so sibling coded fields agree with each other
- `ScenarioCatalog` / `ObservationStateCatalog` - Public, attribute-driven discovery of predefined `Predefined/*.cs` scenarios and `ObservationState` factories by reflection, so a UI or other consumer can enumerate/invoke them without hard-coding extension method names (`GetAll`/`Find`/`Invoke`, `GetNames`/`TryCreate`)
- `PatientBuilder` / `PatientBuilderFactory` - Fluent builder with `WithSeed(int)` for reproducible generation and `WithEdgeCases(int? seed, IEnumerable<string>? selectors)` for opt-in edge-case perturbation
- 13 non-Patient resource builders beyond `PatientBuilder`/`ObservationBuilder` - `PractitionerBuilder`, `PractitionerRoleBuilder`, `OrganizationBuilder`, `OrganizationAffiliationBuilder`, `LocationBuilder`, `HealthcareServiceBuilder`, `CareTeamBuilder`, `GroupBuilder`, `DiagnosticReportBuilder`, `MedicationRequestBuilder`, `MedicationDispenseBuilder`, `RiskAssessmentBuilder`, `ValueSetBuilder` - all following the same `Create(schemaProvider)` fluent-builder shape
- `IPatientProfile` / `PatientProfileFactory` - Country-specific FHIR patient profile contract (extensions, identifiers, name-generation locale) plus a country-code-keyed lookup (`GetProfile`, `USCore`/`AUBase`/`UKCore`/`Default`, `RegisterProfile`); implementations are `USCorePatientProfile`, `AUBasePatientProfile`, and `UKCorePatientProfile` (NHS Number + ONS ethnic category), with `DefaultPatientProfile` as the no-country-extensions fallback
- `EdgeCaseCatalog` - Extensible registry of edge-case strategies; create the default set via `EdgeCaseCatalog.CreateDefault()`; select by family (`unicode`, `temporal`, `string`) or category (`unicode.rtl`, `temporal.leap-year`, etc.)
- `EdgeCasePipeline` - Seeded decorator that walks the schema-typed element tree and applies one eligible strategy per leaf; emits a `MutationManifest` for replay
- `MutationManifest` / `MutationRecord` - Structured record of every applied mutation (category, path, before, after, description); serialises to JSON via `ToJson()`
- `GenerationDensity` enum - `Minimal` (required only, default), `Realistic` (currently identical to Minimal), `Maximum` (all optional elements populated)
- `ScenarioBuilder` - Fluent API for clinical scenarios
- `PatientLifecycleGenerator` / `PopulationGenerator` - Layer 3/4 longitudinal and cohort-scale generation
- `DiseaseRiskCalculator` - Evidence-based (CDC/NHANES/Framingham/SEER) age- and risk-factor-adjusted probabilities for diabetes, hypertension, asthma, cancer, and stroke, used to parameterize `PatientLifecycleGenerator.AddProbabilisticCondition` calls
- `ImmunizationState` - Gold standard for version-aware resource generation
- `FhirVersionHelper` - Cross-version compatibility utilities
- `WorkflowScenarioCatalog` - Reflection-based discovery of workflow scenario packs (`GetAll`/`Find`/`Invoke`), scanning this library's assembly plus any assembly registered via `RegisterAssembly` — lets downstream consumers ship private workflow packs discoverable through the same catalog
- `WorkflowGraphBuilder` - Fluent wrapper over `ResourceGraph` that registers `IResourceGraphEnricher` factories via `WithEnrichers` and applies them, in registration order, at `Build()` time — deferred so a factory can read graph state that only exists once every scenario has been added
- `ResourceGraph` / `IResourceGraphEnricher` - Cross-scenario resource aggregation and the post-processing seam for adding workflow-only resources (appointments, lists, document references) that link across multiple patient-centric `ScenarioContext`s
- `ResourceBundleComposer` - Composes an ordered set of resources into a FHIR transaction or batch `Bundle`; shared by `ScenarioContext.ToBundle()`/`ToBatchBundle()` and the `workflow` CLI command so both emit identically-shaped bundles

## Related ADRs

- [ADR 2611: Deterministic acute-care cohort generation](adr-2611-deterministic-cohort-generation.md) (Proposed)
- [ADR 2612: A deterministic foundation in Ignixa Fakes](adr-2612-fakes-deterministic-foundation.md) (Proposed)
- ADR-faker-layered-architecture.md (original)
- ADR-faker-scenario-generation.md (original)

## See Also

- [E2E Testing Feature](../e2e-testing/readme.md) - Uses FhirFakes for test data
- [Validation Feature](../validation/readme.md) - Validates generated resources
