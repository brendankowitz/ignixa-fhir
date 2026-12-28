# ADR 2612: A deterministic foundation in Ignixa Fakes

## Status

Proposed

## Date

2026-12-02

## Context

`Ignixa.FhirFakes` (stable, ADR 2606) generates fake FHIR data with Bogus. The cohort generator
(`Ignixa.FhirFakes.Cohort`, alpha, [ADR 2611](./adr-2611-deterministic-cohort-generation.md)) was first built as a
separate engine with no dependency on it, because Fakes could not reproduce its own output. That produced duplication
and workarounds in our own codebase:

- **Fakes was not reproducible.** Seeding was opt-in and stream-based (one Bogus `Randomizer` per builder), and outside
  `PatientBuilder.WithSeed` and `EdgeCasePipeline` most paths ignored the seed: `Random.Shared` in the vital-sign
  correlation engine, probabilistic branches, population and lifecycle generation; unseeded `new Faker()` and
  `new Random()` in scenario states; `Guid.NewGuid()` ids in 14 builders, 15 scenario states, both bundle composers
  (`ResourceBundleComposer`, `SchemaBasedFhirResourceFakerExtensions`) and the appointment enricher; and wall-clock
  reads (`DateTime.UtcNow`) for `meta.lastUpdated`, scenario start times, ages and birth years. A seeded
  `ScenarioBuilder` or workflow did not give identical output twice.
- **Determinism primitives existed only in the cohort library**: a stable hash, a counter-based random generator, UUID
  v8 id derivation and platform-independent math kernels.
- **Reference data was authored twice.** US Core race and ethnicity URLs, OMB categories, marital status, BCP 47
  languages and code-system URIs lived in the cohort's demographics provider and emitters as well as in Fakes' profile
  and code catalogs. Fakes wrote US Core race and ethnicity as text only, without the `ombCategory` coding US Core
  defines.
- **Two fault systems.** Fakes' `EdgeCases` mutates resources for parser and validator robustness; the cohort's
  messiness injects realistic, rated data-quality faults. Their purposes differ, but the cohort's fault kinds and
  stateless decisions were not available to Fakes users.
- **Throughput.** The cohort keeps its byte emitters on the hot path; Fakes' object-graph builders were never measured
  against them (see Evidence).

## Options

### Where the shared foundation lives

1. **New public namespaces in stable `Ignixa.FhirFakes` (chosen).** The alpha cohort library may depend on a stable
   package (ADR 2606 §4); no new package to classify.
2. **A new stable core package** both reference. Cleaner layering, but a new package must ship as stable on day one for
   Fakes to reference it, with no usage history.

### Fakes determinism

1. **Opt-in options with today's defaults.** Non-breaking; callers who do not opt in keep random, wall-clock output.
2. **Deterministic by default, scoped (chosen).** No wall clock anywhere (a fixed reference instant, injectable);
   graph generators (scenarios, population, lifecycle, workflows, CLI) default to seed 0 and derive ids from it;
   standalone builders keep unique ids and values unless seeded (`PatientBuilder.WithSeed`) or given an id (`WithId`),
   so independent builds never collide. Breaking.
3. **Deterministic by default everywhere**, standalone builders included. Breaking, and two unseeded builds of the same
   builder would collide.

### Fault systems

1. **One vocabulary, two appliers (chosen).** The data-quality fault kinds and their stateless decision move into Fakes;
   Fakes gains an opt-in single-resource applier; the cohort keeps its byte-path applier, rates and ledger. `EdgeCases`
   stays the robustness family.
2. **Share only the decision primitive** and document the layering.
3. **Merge into one engine.** Would change `EdgeCases` semantics, a stable API.

## Decision

Build the foundation into `Ignixa.FhirFakes` and rebase the cohort library on it. Owner decisions: placement option 1,
determinism option 2 (breaking, scoped), fault option 1, plus the US Core and API-tracking improvements below.

### Shared, frozen primitives (`Ignixa.FhirFakes.Determinism`)

`StableHash`, `KeyedRandom` with `DrawKey(Seed, Entity, Stream, Scope, Slot)`, `DeterministicIds` (UUID v8 from seed,
domain, discriminator, scope and local key), `DeterministicMath` (`Exp`, `Log`, `Erf`, normal CDF and quantile) and
`WeightedChoice<T>` (binary search over cumulative weights; `PickIndex` returns the selected index and its normalized
interval so the draw can be rescaled for nested sampling), moved from the cohort library, renamed and generalised, with
bit-identical outputs. `StableHash` hashes byte spans without allocating; its string overloads encode into stack storage
or a pooled buffer. Values are
frozen: a change to any output is a breaking change, pinned by known-answer vectors and a bit-pattern golden of the math
kernels. The cohort keeps only its two id domains (`ResourceIds`).

### Shared terminology (`Ignixa.FhirFakes.Terminology`)

`CodeSystems`, `UsCoreUrls`, `UsCoreDemographics` (OMB race and ethnicity categories, birth sex mapping, HL7 v3 marital
status, BCP 47 languages and weight tables, each citing its public source) and `WeightedCode`. `FhirCode.Systems`
aliases `CodeSystems`. The cohort's demographics provider, catalog systems, patient emitter templates (encoded once from
the constants) and fault census read them. Model data (lab values and reference intervals) stays in the cohort model,
where `learn` can fit it.

### Reproducible generation by default (`Ignixa.FhirFakes.Generation`)

- `FakeClock.Reference` (fixed at 2025-01-01T00:00:00Z) is the default `TimeProvider` behind every timestamp, including
  `meta.lastUpdated`, ages, birth years and scenario start dates; `FakeClock.At(instant)` anchors elsewhere and
  `TimeProvider.System` restores wall-clock time. A caller's `DateTime` without a kind is written as UTC.
- `FakeGenerationOptions(Seed = 0, Clock)` drives `ScenarioBuilder`, `ScenarioCatalog.Invoke`, `PopulationGenerator`,
  `PatientLifecycleGenerator` and workflow packs; the CLI exposes `--seed` and `--reference-time`. Population patient
  *i* depends on `(state, seed, clock, i)`, and its ids and seeds on `(state, seed, i)`. `Generate(state, size, seed)`
  takes the clock of an enclosing `ScenarioCatalog.Invoke`, or else `FakeClock.Reference`.
- Inside a scenario each state draws Bogus `Randomizer`s and ids from streams keyed by the seed and a scope path, in
  order: the enclosing scope (a population patient's state and index, or `catalog:{Id}` under `ScenarioCatalog.Invoke`);
  `scenario:{Name}` (unnamed builders share `scenario:Unnamed Scenario`); the state key (its `StateId`, or its type,
  name and code, with goal states keyed by their description code and predefined care plans by a stable name per factory; a custom care plan needs its own `Name` or `StateId`), numbered by occurrence among siblings sharing the
  key; nested scopes for sub-scenarios, chosen branches and lifecycle events; then purpose and counter. Ids are hashed
  from the whole key, so under one seed distinct catalog scenarios and distinct population patients get distinct ids.
  Lifecycles, populations and contexts created during an invocation enter the `catalog:{Id}` scope as builders do.
  Ids a catalog scenario assigns explicitly are not changed, and builders with an explicit seed keep it.
- Inserting a state whose key differs from its siblings' leaves their streams unchanged. Siblings sharing a key are
  numbered by occurrence, so inserting or reordering one changes the values and ids of those after it; values derived
  from shared simulation state, such as `CurrentTime` after a `DelayState`, can change downstream output.
- `ResourceBundleComposer` rejects two different resources with one type and id, which graphs generated under one seed and
  scope produce, and writes one entry for a resource given twice.
- `PatientBuilderState` seeds builders its factory or configure callback construct at construction, the first with the
  state's seed and each later one with its own. A replacement returned by configure receives the scenario clock and,
  unless already set, a seed and the patient id; a builder
  constructed elsewhere is seeded when returned, so draws it made earlier are not reproducible.
- `ScenarioCatalog` tolerates duplicate ids: the first discovered wins, this library's scenarios first, then registered
  assemblies in registration order.
- Lifecycles key ids by the patient's demographics (gender, birth year, names, postal code and area code), so lives that
  differ only in their events share ids under one seed, and population patients by state and index.
- Standalone builders and the unseeded schema faker keep unique ids and values unless seeded
  (`PatientBuilder.WithSeed`) or given an id (`WithId`), with timestamps from their clock; one internal
  `UnseededEntropy` holds every unseeded source.
- `NondeterminismGuardTests` fails the build's tests on `Random.Shared`, `new Random(` and `Guid.NewGuid` outside
  `UnseededEntropy`, and on wall-clock reads (including `TimeProvider.System` and `DateTime.Today`) and unseeded
  `new Faker()`/`new Randomizer()` anywhere. `PortableDeterminismGuardTests`, in the Fakes tests, also bans
  platform-dependent APIs (transcendental math, hash codes, time zones, any `Random`, timers) in `Determinism`,
  `Terminology` and `DataQuality`; the cohort's banned-API guard scans only the cohort library.

### One fault vocabulary, two appliers (`Ignixa.FhirFakes.DataQuality`)

`FaultKind` (the 15 data-quality faults, frozen numbers), `FaultDecisions` (the stateless keyed decision, choice and draw
with the cohort's frozen hash domains), `FaultValues` (the shared placeholder, sentinel, whitespace and corrected-status
values and the float-noise transform), `UnitVariants`, and an opt-in `DataQualityPipeline` that applies the ten
single-resource faults to a `ResourceJsonNode` and records them in a `MutationManifest` (`MutationRecord.Fault`). It keeps
a valid resource valid: coding faults skip required bindings; `MissingUnit` skips the quantity types that need a unit
(`Age`, `Count`, `Distance`, `Duration`, `MoneyQuantity`); `FloatNoise` skips a `Count` and a probability of 100; unit and number faults
skip `Range` bounds; and `ReducedDatePrecision` skips a `Period` with both bounds. The
cohort keeps its byte-path applier, catalogue, rates and ledger. `EdgeCases` is unchanged and stays the robustness
family: hostile values for parsers, against realistic mess at a rate.

### Stronger US Core output and API tracking

- The US Core profile writes an `ombCategory` coding before the required `text` when race or ethnicity maps to an OMB
  category (a `Hispanic` race label without an ethnicity adds the ethnicity 2135-2), adds the birth sex extension,
  and draws a marital status (adults) and preferred language through `IPatientProfile.ApplyElements`, a default (no-op) interface method called last so earlier seeded draws do not shift.
- Lab code documentation cites common adult reference intervals, names LOINC 2339-0 as blood glucose and adds
  `GlucoseSerumOrPlasma` (2345-7).
- `Microsoft.CodeAnalysis.PublicApiAnalyzers` tracks the Fakes public API: `PublicAPI.Shipped.txt` is the API before
  this change and `PublicAPI.Unshipped.txt` the additions; no public symbol was removed.

## Compatibility (ADR 2606)

Fakes stays stable and references no pre-release package; the alpha cohort library references stable Fakes, which ADR
2606 §4 allows.

**Stable package (`Ignixa.FhirFakes`).** The stable surface gains members; changed defaults and new overloads can affect
existing callers. Callers passing null overrides should name the argument: `parameterOverrides: null`. The new overloads
also make `new ScenarioBuilder(provider, default)` and a `default` third argument to `PopulationGenerator.Generate`
ambiguous; pass a typed value (an `int` seed or a `FakeGenerationOptions`). `SchemaBasedFhirResourceFaker.Clock` is
init-only.

**Cohort package (`Ignixa.FhirFakes.Cohort`, alpha).** Its previously public `FaultKind` moved to
`Ignixa.FhirFakes.DataQuality`, so code that implements or calls `IFaultLedger.Record` must import the new namespace.

Defaults change, which is breaking for callers that relied on them:

| Change | Was | Now | To keep the old behaviour |
|---|---|---|---|
| Unseeded scenarios, populations, lifecycles, workflows, CLI `scenario`/`population`/`workflow` | New data and ids per run | Seed 0: identical data and ids | Pass a distinct seed per run; for a predefined scenario, `ScenarioCatalog.Invoke` with `FakeGenerationOptions` |
| Bundling two different resources with one type and id | Duplicate `fullUrl` entries | `ArgumentException` | Generate each graph with its own seed |
| Bundling one resource twice with identical content | Two entries with one `fullUrl` | One entry, at the first position | None; the bundle was invalid |
| Date-times from a `DateTime` without a kind, and every timed value of a lifecycle or population | No time zone, which is not a valid FHIR `dateTime` | Written as UTC (`Z`) | None |
| `ScenarioState.Execute` called directly on separate contexts | A random id per resource | Ids derive from the context's seed and call count, so the first resource of a type has one id in every same-seed context | Give each `ScenarioContext` its own seed |
| Timestamps (`meta.lastUpdated`, ages, start dates) | Wall clock | `FakeClock.Reference` | Pass `TimeProvider.System` |
| `WorkflowScenarioOptions.Clock` default | `TimeProvider.System` | `FakeClock.Reference` | Set `Clock = TimeProvider.System` |
| US Core patients | Race and ethnicity text only | Plus OMB codings, birth sex, marital status, language | Use a custom profile |
| Seeded scenarios | Patient seeded with the scenario seed | Patient seeded from the state's own stream | None; the same seed still reproduces |
| Factory-created `GoalState.TargetDate`, `CarePlanState.PeriodEnd`, `OrganizationState.OrganizationName` | Computed when the factory created the state (from the wall clock for dates) | Resolved at execution from the scenario clock and entropy; before execution the dates are `null` and the name a generic label | Initialize the property explicitly |
| CLI output names | Random GUID suffix | Seed or content-derived bundle id | For `scenario`, `workflow` and `population`, identical reruns into one folder write the same names and overwrite earlier output; pass a different `--seed` per run |
| CLI `resource` onto an existing file | Overwritten; a stale `.manifest.json` kept | With `--seed`: the resource replaced and its `.manifest.json` replaced or removed, both staged before publishing (not atomic; not safe to run concurrently on one path); without: exit code 1 if the resource or its manifest exists, and never replaced | Pass `--seed` |
| CLI `--reference-time` | (new) | ISO 8601 date or date-time; a time without a date is rejected | — |

Every package ships at one version; whether this break takes a major version is a release decision. In-repo callers that
relied on distinct unseeded output were migrated: the end-to-end fixtures (`E2ETestBase`, `ChainingScenario`,
`PatientCompartmentScenario`) now take a unique seed per scenario from `ScenarioSeeds`, because they write by id into a
shared server.

## Evidence

### Throughput: builders against byte emitters

`FakesBuilderBenchmarks` (new) beside the cohort's `CohortEmitBenchmarks` and `CohortEngineBenchmarks`: BenchmarkDotNet
0.15.8, .NET 10.0.15, Release, one thread, an 8-core, 16-thread AMD EPYC VM. Fakes output is
serialized to compact NDJSON into a reused buffer; MB is 10^6 bytes.

| Workload | Per operation | Mean | Throughput per core | Allocated per op |
|---|---|---:|---:|---:|
| Cohort chart emitter | 10,000 observations, 8,643,431 B | 4.065 ms | 2,126 MB/s; 2.46 M observations/s | 0 B |
| Cohort engine, full density | 957,922 resources, 890,122,572 B | 870.9 ms | 1,022 MB/s; 1.10 M resources/s | 220.9 MB |
| Cohort engine, chart density 0.1 | 336,494 resources, 338,971,169 B | 303.7 ms | 1,116 MB/s | 77.0 MB |
| Fakes `ObservationBuilder` (chart-shaped) | 1,000 observations, 567,159 B | 9.153 ms | 62 MB/s; 109 K observations/s | 9.7 MB |
| Fakes `PatientBuilder` (seeded, named) | 100 patients, 26,474 B | 199.6 ms | 0.13 MB/s; 500 patients/s | 217.6 MB |
| Fakes diabetic scenario | 10 scenarios, 90,860 B | 16.1 ms | 5.6 MB/s; 620 scenarios/s | 16.6 MB |

Per observation, the cohort's emitter is about 23 times faster than Fakes' builder (34 times in bytes) and allocates
nothing, against about 10 KB. At these rates a petabyte of NDJSON is about 270 core-hours for the cohort engine, about
4,500 core-hours at the observation builder's rate and about 50,000 at the scenario rate. The cohort therefore keeps its
byte emitters and shares Fakes' primitives, terminology and fault vocabulary rather than its object graphs; ADR 2611's
"infeasible for a trillion resources" is now a measured factor of 16 to 180 in compute.

Fakes before and after this change, same machine and benchmark: the observation builder (9.062 ms to 9.153 ms) and
`PatientBuilder` (198.6 ms to 199.6 ms) are unchanged within noise. The diabetic scenario went from 94.6 ms (95.7 MB) to
16.1 ms (16.6 MB): reseeding one reused Bogus `Faker` per state replaced the per-state and per-observation `Faker`
construction. The cohort engine's 1,022 MB/s matches
ADR 2611's 988 MB/s within run-to-run noise, so building on Fakes cost the hot path nothing.

### Cohort output unchanged

Every cohort engine golden is byte-identical after each step (no golden was regenerated; `CohortInfo.EngineVersion`
stays 5), the cohort suite passes on both target frameworks, and `PortableDeterminismGuardTests` in the Fakes tests
holds the Fakes folders the cohort consumes to the cohort's portability rules.

### Fakes reproducibility

Tests generate each entry point twice and compare serialized output, ids and `meta.lastUpdated` included; different
seeds differ; inserting a state with a distinct key leaves its siblings' resources unchanged; two catalog scenarios run
with one seed get
different patient ids; `NondeterminismGuardTests` keeps unseeded random and GUID sources confined to `UnseededEntropy`
and bans wall-clock reads.

## Consequences

- **Reproducible test data.** With a fixed clock and the same versions, configuration, seed and sequence of generation
  calls, fixtures, snapshots and failure reports regenerate exactly, and the cohort and Fakes share one definition of a
  draw, an id and a fault decision.
- **One source of reference data.** US Core vocabularies and code-system URIs are defined once, with their citations.
- **Breaking defaults.** Callers that generated several unseeded graphs into one store must pass distinct seeds;
  callers that compared timestamps with "now" must pass a clock.
- **Frozen surface.** The determinism primitives and fault decisions are public and frozen in a stable package: changing
  them is a breaking change for Fakes and an engine-version bump for the cohort.
- **Bogus is part of the contract.** Fakes' reproducibility holds for a given Bogus version; the cohort engine does not
  use Bogus and is unaffected.
- **API changes are visible.** The public API files make every change to the stable surface explicit in review.