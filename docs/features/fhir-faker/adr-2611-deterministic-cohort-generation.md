# ADR 2611: Deterministic acute-care cohort generation

## Status

Proposed (all slices implemented at engine version 5; final-gate evidence below; awaiting acceptance)

## Date

2026-11-24

## Context

Ignixa Fakes builds clean, schema-valid FHIR object graphs one patient at a time. That suits fixtures and
end-to-end tests, but not large-scale synthetic hospital data: a dataset shaped like a public hospital EHR research
dataset on FHIR R4 (called *the reference corpus* here), with its patterns kept tweakable,
scaled to a total dataset of up to a petabyte.

Hospital data differs from today's Fakes output in two ways that make this a project rather than a new provider:

- **Volume.** A petabyte of NDJSON is about a trillion resources. ICU charting alone is about 72% of the reference
  corpus's resources. An object-graph faker with reflection per resource cannot produce that bulk in any reasonable
  core budget.
- **Shape.** The structure is statistical: counts track length of stay, lab values drift per patient,
  request → dispense → administration chains are only partly completed, and the data carries a hospital system's
  everyday mess. That belongs in an editable model, not in code.

At petabyte scale a run is split into thousands of shard tasks on machines the project does not control, so any
shard, and any single patient, must regenerate byte for byte, and a small run must be a strict prefix of the big one.
The reference corpus stays outside the repository; only rounded headline aggregates may ship. Everything finer is
authored independently: from the public reference a value cites, or, where marked illustrative, as a plausible value
chosen by hand with no reference behind its exact number; catalog displays are the defining terminology's own text.

## Options

### What to build

1. **Learned model only.** Profile a corpus and sample from its statistics. Captures patterns and mess
   automatically, but cannot tell a story (a septic ICU stay), needs re-learning for every tweak, cannot go beyond the
   corpus, and would ship fine distributions learned from a restricted or share-alike corpus.
2. **Hand-authored scenarios.** Story-driven generation as `ScenarioBuilder` code. Fits today's Fakes and reads
   well, but volumes and mess are invented rather than observed, it is slow at scale, and its output is cleaner than
   real hospital data.
3. **Hybrid (chosen).** A declarative cohort model (learnable from a user's own corpus copy, editable as JSON) plus
   named scenario overlays plus a separate, closed messiness pass. Faithful by default, tweakable by design, with
   stories layered on top. It is the biggest build: it needs a learner and a model schema.

### How to emit at scale

1. **Reuse the schema faker and `ScenarioBuilder`.** No new infrastructure and schema-valid for free, but not
   seedable end to end, an object graph plus reflection per resource, and infeasible for a trillion resources.
2. **New engine: counter-based randomness plus byte-level shape emitters (chosen).** Deterministic, shardable,
   microseconds per resource and close to allocation-free. New code, and hand-authored shapes must stay R4-valid.
3. **Generate K unique patients, then replicate and re-key.** Cheapest per byte, but destroys value diversity:
   compression ratios, cardinalities and de-duplication behaviour, which a petabyte run exists to exercise, become wrong.

## Decision

Build the **hybrid** as a satellite library, `Ignixa.FhirFakes.Cohort` (alpha, `net9.0;net10.0`, pure: no file,
network or blob I/O and no DI), with the CLI `ignixa-cohort` (alpha, `net10.0`) owning all I/O, sinks, sharding and
manifests. The library builds on the stable `Ignixa.FhirFakes` package (an alpha package may depend on a stable one;
ADR 2606): it takes the deterministic primitives, the shared US Core terminology and the data-quality fault vocabulary
from Fakes rather than owning copies ([ADR 2612](./adr-2612-fakes-deterministic-foundation.md)).

### Determinism contract

The unit of determinism is the patient. Patient *i*'s bytes are a pure function of
`(engine version, effective model hash, flavor, seed, i, output-affecting options)`; they do not depend on shard
layout, parallelism, machine, wall clock or run order. The contract has six guarantees, the first five tested from
slice 1 and the sixth when messiness lands: same inputs give identical bytes on
any machine; concatenated shards equal the single run per type in patient order; patients `[0, n)` of an N run equal
an n run; patient *i* alone equals patient *i* in a run; changing one provider's model section changes no other
provider's bytes (skeleton dependants aside); messiness decisions are stateless per `(seed, resource key, fault kind)`.

- **Counter-based RNG.** Every decision draws from a stateless mixer keyed by `(seed, patient, provider, scope, slot)`,
  never from "the next number in a stream". Tweaking one provider re-rolls nothing else, thinning a kind removes events
  without shifting others, and changing a distribution moves values monotonically, so two runs diff to exactly the tweak.
- **Frozen ids and hash.** Ids are a 128-bit seed-derived hash of `(seed, kind, patient, local key)` formatted as a
  UUID v8, from the stable hash in `Ignixa.FhirFakes.Determinism`; no new hashing package.
- **Frozen math.** The value path uses basic IEEE operations and square root only, with the `Exp`, `Log`, `erf`,
  normal CDF and normal quantile kernels of `Ignixa.FhirFakes.Determinism`; distributions are closed families sampled
  by inverse transform from one uniform, with weighted categorical and mixture selection by binary search over
  cumulative weights. Ordinary decimals are emitted by integer-scaled formatting; float-noise faults, and dosing
  numbers taken from the model, use invariant round-trip double formatting.
- **Owned time.** No wall clock. Times derive from the encounter timeline, and the `acute-care` flavor uses an owned
  US Eastern DST rule instead of `TimeZoneInfo`, because tzdata and OS handling of far-future dates differ.
- **No ordering accidents.** A guard test bans from the library, and from the Fakes folders it builds on
  (`Determinism`, `Terminology`, `DataQuality`), `Random` (any use), `Guid.NewGuid`,
  `DateTime.Now`/`UtcNow`, `DateTimeOffset.Now`/`UtcNow`, `GetHashCode`, `HashCode`, `TimeZoneInfo`,
  `Math.Exp`/`Log`/`Log10`/`Pow`/`Sin`/`Cos`, `using static System.Math`, `MathF`, `FusedMultiplyAdd`, and `Stopwatch`
  outside `CalibrationRun` (whose timing affects no output); no output depends on `Dictionary` enumeration order.
- **Frozen output.** `CohortInfo.EngineVersion` is recorded in every manifest and plan. Golden-bytes tests pin output;
  any byte change to existing output is a deliberate engine-version bump with a row in `ENGINE-VERSIONS.md`.

### Emitter technique

About twelve uniform shapes carry most of the volume, so each gets a **shape emitter** that writes compact UTF-8 JSON
straight into an `IBufferWriter<byte>`. Slice 1 compared two techniques on 10,000 chart observations per operation
into a reused buffer: **precompiled byte templates with typed slots** (3,076 MB/s per core, 0 B allocated) beat
`Utf8JsonWriter` with pre-encoded property names (1,123 MB/s per core, 0 B allocated), so templates are the technique
for every emitter. JSON string escaping is owned (ASCII escapes only; non-ASCII passes through as raw UTF-8), so output
does not depend on runtime Unicode tables.

### Slice-1 throughput gate

The project's stop/continue gate measures the whole engine end to end: `CohortEngine` over the shipped slice-1
default model (Patient, Encounter, lab Specimen and Observation, ICU chart Observation), seed 42, patients 0–99 per
operation on one thread into a counting null writer (`CohortEngineBenchmarks`). MB means 10^6 bytes of uncompressed
NDJSON (JSON plus one newline per resource).

| Chart density | Resources per op | NDJSON bytes per op | Mean | MB/s per core | Resources/s per core | Allocated per op |
|---|---:|---:|---:|---:|---:|---:|
| 1.0 (default) | 19,646 | 16,676,715 | 9.873 ms | **1,689** | 1.99 M | 3.14 MiB (≈168 B per resource) |
| 0.1 (CI scale) | 11,534 | 10,435,566 | 6.841 ms | **1,525** | 1.69 M | 1.84 MiB (≈167 B per resource) |

BenchmarkDotNet 0.15.8, .NET 10.0.15, Release, AMD EPYC 9V74 in a Hyper-V VM; the VM adds noise (the 0.1 run's
standard deviation is 0.8 ms, a bimodal spread), but the margin makes the verdict robust. The gate stops the project
below 5 MB/s per core and targets 20: the engine is about 84 times the target. Allocation is about 20% of output bytes,
consistent with the per-resource local-key and id strings; it is left as is, since it is far from limiting throughput.

### Evidence: slice 2

With all 30 kinds and the calibrated default model, two checks: a merge gate on `plan`'s accuracy, and a large local
run recorded as evidence.

**`plan` accuracy (merge gate, CI scale).** `plan --patients 1000 --density chart=0.1` against the shard manifest of
the same 1,000-patient run (2.76 GB): calibrated on the run's first 700 patients, the estimate is −1.0% of the
manifest's resources and −1.1% of its bytes (tolerance ±5%); calibrated on all 1,000, every kind's resources and bytes
match exactly, so the estimator itself has no drift and its only error is the calibration sample's. At chart density
0.1 a patient's bytes have a coefficient of variation of about 1.07, so calibrating `n` of `N` patients has a standard
error of about `1.07 × sqrt(1/n − 1/N)`: 6.8% for 200 of 1,000 (which missed by 7.8%) and 2.2% for 700 of 1,000.

**A ~100 GB local run (evidence only).** `run --patients 12000 --max-patients 12000 --max-bytes 110GB` (seed 42,
default model at full density, default `--parallelism` of 16, uncompressed, one shard) into a local directory, run
once with `dotnet run -c Release`; the output was deleted afterwards.

| Measure | Value |
|---|---:|
| Wall clock (including `dotnet run` start-up) | 383.8 s (6.4 min) |
| Resources (shard manifest) | 118,125,557 |
| Raw NDJSON bytes (shard manifest) | 92,729,983,475 (92.7 GB; 92,730,199,300 on disk with manifests) |
| Parts | 377 (30 kinds), 0 truncations, no faults |
| Throughput | 241.6 MB/s; 307,816 resources/s |
| Per logical core (16) | **15.1 MB/s** (30.2 MB/s per physical core, 8) |
| `plan --patients 12000` (2,000 calibration patients) | 116,673,015 resources, 91,585,472,292 bytes: both −1.23% of actual |
| `plan --cores 16` compute estimate at the assumed 20 MB/s per core | 286 s (0.08 h), against 384 s actual |

Same machine as slice 1 (AMD EPYC 9V74, 8 cores and 16 logical processors in a Hyper-V VM, .NET 10.0.15) writing to
a virtual disk. A 200-patient probe ran at 227 MB/s, so throughput holds as the run grows. `plan`'s in-process
calibration measured about 1,250 MB/s on one core into a counting writer, against 15 MB/s per logical core for the
run, about 80 times less: as the consequences below anticipate, the write path, not generation, bounds a run (this
run did not separate the virtual disk from the runner's own write path). `plan`'s assumed 20 MB/s per core was about
30% optimistic end to end on this disk (286 s predicted, 384 s actual). It is a planning input, not a measured
default: real runs are IO-bound, so their speed is the storage's, and the only rate the project gates on is the
null-sink generation rate of the slice-1 gate.

### Evidence: slice 3

The learner's central test is the round trip `learn(generate(M)) ≈ M`, and `learn` must take minutes, not hours, on a
corpus of realistic size.

**Round trip (merge gate, CI scale).** The shipped default model generates 10,000 patients at seed 42, streamed straight
into the learner with no files, and `ModelVerifier` checks the learned layer against the model section by section with
the model's own thresholds. Chart density is 0.05 and labs, medication orders, ICU medications and ICU outputs are at
0.1, which keeps each run near a minute and a half; every other group is at full density. The thinning is a deliberate
trade for CI time, and it makes estimation harder, not easier: fewer events per stay leave lag-1 fewer pairs and the
count tables fewer events per bin. It runs twice: at the default correlated tiers, so that panel correlations and baselines
carry real values, and at the independent tier with the lab and charting groups alone, since a tier changes no other
kind's bytes. It runs on one target framework (net10.0), since it
checks the learner and the engine, not the runtime.

| Fidelity | Records | Checks | Passed | Failed | Skipped | Wall clock |
|---|---:|---:|---:|---:|---:|---:|
| correlated (default), every group | 7,139,420 | 373 | 351 | 0 | 22 | 313 s |
| independent, labs and charting | 5,404,749 | 281 | 236 | 0 | 45 | 307 s |

The two runs shared a busy machine, one thread each; the cost is linear in records, about 30 µs of CPU each, four fifths of
it in the learner. The independent run skips what it does not generate. Every skip of the correlated run is one of two
documented kinds: the drug formulary, which is
not learned from a sample with compound picks, and 21 cells the learner suppressed below 10 patients (two rare culture
tests' positivity, resistance and intermediate shares of eight rarely tested antibiotics, and the corrected-status rate of
the three microbiology result kinds). Every measured check's
allowance rests on counts the learner recorded for its cell.

The round trip passed with the first learner; one estimator was improved on the way. A baseline's lag-1 was read off the
lag-1 level `s + (1 − s)·φ`, which multiplies every error by `1/(1 − s)`. It is now estimated from within-patient
demeaned pairs, which remove the patient's baseline, matched to their exact expectation under demeaning. Over 12 seeds
of 200 patients at the correlated tier, the worst lag-1 error per sample fell from 0.09–0.73 to 0.05–0.09, so the
verifier no longer widens lag-1's allowance with the share.

Demeaning by the patient's mean rather than each stay's keeps the information in patients' short stays (by stay, the
lag-1 error doubled at a tenth of the lab density), but its expected ratio is not monotone in φ: a single-value stay
beside a stay of 5 to 20 values makes it rise and fall again near φ = 1, so one observed ratio can match two values of
φ several tenths apart (for stays [1, 8], φ = 0.99 and about 0.39). Among several roots the estimator takes the one
nearest the per-stay demeaned estimate, which is monotone and consistent, only noisier. On 8,000 synthetic patients
drawn from the model itself, such mixes now recover φ from 0.90 to 0.99 within 0.003, where the smallest root was
0.16 to 0.60 low; on the default model's own samples nothing changed, as their stay mixes give a single root.

**`learn` on a corpus written to disk (evidence only).** `run --patients 10000 --density chart=0.05 --max-bytes 40GB`
(seed 42, every other group at full density) wrote 31,005,359 resources, 25.9 GB of NDJSON in 125 parts, in 108 s.
`learn --input <run> --kinds <the engine's profiles>` then read and learned it in **392 s (6.5 min)**: 79,000 records/s
or 66 MB/s on one thread, with a peak working set of 3.2 GB. The run's output was deleted afterwards.

Learning is single-threaded and parse-bound: in a profile, parsing each line into a JSON document takes about a quarter
of the time and the reference-integrity census about 30%; the section analyzers share the rest. At this rate a corpus of
10,000 patients at full chart density (about 96 million records) takes about 20 minutes. Same machine as above.

### Evidence: final gate

**Calibration (merge gate).** `DefaultModelCalibrationTests` at engine version 5, with systematic quirks and the
default messiness on (both defaults), seed 42, 500 patients at full density, reference resources counted once per
facility. The standard shapes raised the bytes per resource (every observation's `issued` and category display) and
left margins of about 0.3% (resources) and 1.1% (bytes), so the headline targets stayed and two rates moved one
two-significant-figure step each: `volumes.lab` 12 to 11 draws per hospital day, then `volumes.chart` 130 to 120
rounds per ICU day (lowering lab alone left bytes at +7.4% and pushed the chart share to 0.736; no presence share of
the standard shapes changed; `default-model.sources.md` records both steps):

| Aggregate | Before | After | Headline | Tolerance |
|---|---:|---:|---:|---:|
| Resources per patient | 9,741 (+4.7%) | 9,050 (−2.7%) | 9,300 | ±5% |
| Raw NDJSON per patient | 9,039,438 B (+8.9%) | 8,407,492 B, 8.41 MB (+1.3%) | 8.3 MB | ±10% |
| Charted ICU observations, share of resources | 0.729 | 0.719 | 0.72 | ±0.02 |
| Lab observations, share of resources | 0.127 | 0.126 | 0.12 | ±0.02 |

The largest 1% of patients hold 7.9% of patient bytes, under `plan`'s 15% heavy-tail warning. At CI scale (1,000
patients, chart density 0.1) `plan` calibrated on 700 patients estimates 3,138,244 resources and 3,147,899,514 bytes,
−1.0% and −1.1% of the run's manifest (3,169,970 resources, 3,183,069,291 bytes; tolerance ±5%). The re-authored
medication presence shares that followed moved bytes per patient by about +0.1% (the table shows the re-measured
value); the CI-scale and throughput figures below were measured just before that change and stay within tolerance.


**Clinical coherence and recalibration.** Labs and charting default to the correlated tier; a round's diastolic, mean and
systolic pressures are correlated and ordered in every tier; ward doses follow their order's frequency until the discharge;
an ICU infusion lasts its dose over its rate; microbiology is effective at collection and issued a turnaround per stage
later; and results not performed are `cancelled`. `DefaultModelCoherenceTests` holds a clean default run to each. Ward doses
cut at the discharge took resources to −5.2%, so two authored values rose (`volumes.medication` 7 to 9 orders per hospital
day, planned doses per administered order from a median of 7 to 12): 9,087 resources (−2.3%) and 8,444,415 bytes (+1.7%)
per patient, chart share 0.717, lab share 0.126, top 1% of patients 7.9% of patient bytes. `verify` compares administrations
per order with a simulation of the expected model through the engine's own schedule, and still fails a run with half or
twice the planned doses at 3,000 patients.

**Cost of the correlated default.** One thread into a null sink, both tiers of one build measured alternately on a shared
machine, eight runs each of 100 patients: a median of 550 MB/s of CPU time independent and 497 MB/s correlated, 10% less.
The BenchmarkDotNet figures below are of the independent tier on a quiet machine.

**Throughput (engine version 5).** BenchmarkDotNet, .NET 10, one thread into a null sink, the default model's first
100 patients: 988 MB/s per core at full density (889,098,051 NDJSON bytes in 899.9 ms; 1.06 M resources/s) and
1,091 MB/s at chart density 0.1, about 49 times the 20 MB/s target. The chart emitter writes 2,029 MB/s with `issued`
on every row and reference ranges on one in five, and 2,674 MB/s without them, allocating nothing.

**Structural report against a local corpus copy (env-gated, never in CI).** `LocalSkeletonReportTests` reduces
a small run of the default model and a local corpus copy to the same skeleton: the kinds present and, per kind, the
element and Reference paths with their JSON and target types. No value is compared. It is an optional developer tool,
not a gate: the shapes are standards-led, adding the FHIR R4 and US Core structures each resource defines for realism
(engine version 5: the medication kinds' dosages and inline codes; US Core patient name, race, ethnicity, birth sex,
marital status and language; encounter identifier use and assigner, class display, type, priority and service type;
observation category displays, issued instants, chart reference ranges and text values, data-absent reasons, microbiology
`hasMember` groupings and MICs, procedure category and body site) with authored values and presence shares, rather than
matching the corpus element for element. It reports the structural differences as a count in the test output, never as
a list, and fails only when a record resolves to no kind.

**`learn` on a local corpus copy (env-gated).** `LocalCorpusTests` runs learn → run → verify on a local corpus copy and
passes. The learner derives panels from a corpus's co-drawn lab code sets when fewer than half of its sampled draws fall
on supported base panels (the derived panels replace the base ones, so a learned layer always loads over the shipped
default model); a baseline cell rests on the patients that inform its lag-1 estimate; and the fault census never treats
the base model's local code system as standard.

**Full validation.** `dotnet build All.sln`: 0 warnings, 0 errors. `dotnet test All.sln`: the cohort projects pass
(library 2,394 tests on net9.0 and 2,396 on net10.0, CLI 435 with the two env-gated tests skipped). The only failures
are environmental and fail identically on the branch's merge base: the SQL-on-FHIR suite needs an uninitialized
submodule, and the SQL integration and end-to-end tests need SQL Server with schema deployment (the end-to-end
project's two extra failures are the branch's `$import` smoke tests). With SQL Server and schema deployment on, the
`$import` smoke (`CohortImportSmokeTests`, two tests) passes. Both packages pack as `0.6.107-alpha` under CI's
versioning, and the library embeds its model, schema, sources and overlay resources.

**Remote sink: deferred.** The destination for large runs is still undecided, so the CLI ships only the local file
sink; the sink abstraction stays internal, and a remote sink (for example a blob store) plugs in when a destination is
chosen. Large runs remain owner-scheduled evidence.

## Consequences

- **Generation is not the bottleneck.** At the measured 988 MB/s per core into a null sink, a petabyte of raw NDJSON is
  roughly 280 core-hours of generation; real runs are IO-bound (the 100 GB local run wrote about 15 MB/s per core), so
  storage writes, and gzip when opted into, dominate. `plan` therefore estimates compute from an assumed
  `--mbps-per-core` (default 20) rather than this machine's timing, and gzip stays opt-in.
- **Shardable without coordination.** Shards are contiguous patient ranges; a shard task needs only the plan, and
  sharding plus per-shard manifests is the whole orchestration contract. No bespoke distributed runner is built.
- **Every byte change is visible.** Golden files and the engine-version table make silent output drift impossible,
  at the cost of a version bump and golden refresh for any intentional change.
- **Shapes are hand-authored.** Emitters must stay R4-valid; this is covered by sampled schema validation and golden
  skeletons rather than by construction. Kinds without a shape would need a slower fallback.
- **Frozen primitives are maintenance.** The hash, RNG and math kernels (now public in Fakes, where a change is a breaking
  change) and the cohort's DST rule must stay bit-stable; the guard test prevents accidental reintroduction of
  platform-dependent APIs.
- **Mess is closed.** Messiness is limited to a catalogue of fault kinds seen in real acute-care data; four default to a
  measured rate (a rounded headline aggregate of the reference corpus) and the rest to authored placeholders, all scaled
  by one dial; random corruption, broken references and invented fault kinds are out of scope.
- **Provenance.** The shipped default model carries rounded headline aggregates only (per-kind volume and size targets,
  chain shares, the measured fault rates and quirk presence shares) plus element shapes (structure only, following FHIR
  R4 and US Core, with every value and presence share in them authored from a cited standard, reference or stated
  rationale, none measured); fine distributions exist only in models users learn from their own corpus copy, which are
  never committed.
