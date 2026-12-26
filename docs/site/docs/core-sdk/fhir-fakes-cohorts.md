---
sidebar_position: 7.5
title: FHIR Fakes Cohorts
description: Deterministic synthetic FHIR R4 acute-care cohorts as NDJSON, from 100 patients to a petabyte, with the ignixa-cohort CLI
keywords: [fhir, synthetic data, cohort, ndjson, bulk import, deterministic, test data, acute care, icu]
---

# Ignixa.FhirFakes.Cohort

Generate large, realistic and **reproducible** synthetic FHIR R4 cohorts of hospital patients as NDJSON, ready for
`$import`. The same seed and model always give the same bytes, on any machine and in any shard layout, so a petabyte run
can be split across thousands of workers and checked shard by shard.

:::warning Alpha
`Ignixa.FhirFakes.Cohort` and its CLI `ignixa-cohort` are **alpha** packages. The API, the model format and the generated
output may change between releases without notice. Pin the engine version you depend on (see
[Determinism and engine versions](#determinism-and-engine-versions)).
:::

## Overview

The generator produces one flavor, `acute-care`: adult hospital stays with emergency department (ED) visits, ICU stays,
diagnoses, procedures, medication orders, dispenses and administrations, labs, microbiology and heavy ICU charting. It
writes 30 resource kinds across 13 FHIR resource types.

| Piece | Package | Use |
|---|---|---|
| Library | `Ignixa.FhirFakes.Cohort` | Pure generation engine: no file, network or blob I/O, no DI. |
| CLI | `Ignixa.FhirFakes.Cohort.Cli` (command `ignixa-cohort`) | Runs, plans, shards, manifests, `learn` and `verify`. |

The library builds on [`Ignixa.FhirFakes`](./fhir-fakes.md): it uses Fakes' deterministic primitives
(`Ignixa.FhirFakes.Determinism`), its US Core terminology (`Ignixa.FhirFakes.Terminology`) and its data-quality fault
vocabulary (`Ignixa.FhirFakes.DataQuality`), and adds a byte-level engine that writes NDJSON without building object
graphs, which is what makes petabyte-scale runs practical.

What it is for:

- **Load and scale testing** of FHIR servers and pipelines, from a laptop-sized run to a petabyte.
- **Realistic mess.** The output is as messy as real acute-care data is, in a closed, catalogued way (missing units,
  sentinel values, duplicates, corrected results...), not randomly corrupted.
- **Ground truth.** Every injected fault is counted per shard, can be listed in a ledger, and can be explained per resource.
- **What-if runs.** Change one model value and only the dependent output changes.

What it is not: a source of clinically valid data, a fuzzer (use the [edge-case pipeline](./fhir-fakes.md#edge-case--fuzz-data-generation)
in `Ignixa.FhirFakes` for that), or a distributed runner (you bring the orchestration; see
[Kubernetes Indexed Job](#sample-kubernetes-indexed-job)).

The default model was shaped against a public, de-identified critical-care research dataset, called **the reference
corpus** in this documentation and the code (see [Data Provenance](#data-provenance)). It ships only rounded headline
aggregates of that dataset (per-kind volumes and sizes, chain shares, and a few fault and quirk presence rates) and its
element shapes (structure only, following FHIR R4 and US Core). Everything finer, including every value and presence
share within those shapes, is independently authored: from a cited public clinical reference, standard or stated
practice rationale, or, where marked illustrative, as a plausible value chosen by hand; code displays are the defining
terminologies' own text.

## Installation

```bash
# The CLI (alpha packages are pre-release versions)
dotnet tool install --global Ignixa.FhirFakes.Cohort.Cli --prerelease

# The library
dotnet add package Ignixa.FhirFakes.Cohort --prerelease
```

From a clone of the repository you can run the CLI without installing it:

```bash
dotnet run --project tools/Ignixa.FhirFakes.Cohort.Cli -- run --seed 42 --patients 10 --out ./out
```

## Quick Start

```bash
ignixa-cohort run --seed 42 --patients 100 --out ./out
```

This writes about 0.9 GB of raw NDJSON and an `import-manifest.json`, a `$import` request that lists every part. By default
its URLs are `file://` ones on this machine, which an Ignixa server cannot import from: pass `--url-prefix` for the
server's storage first (see [Load with $import](#load-with-import)). The shipped default model
averages roughly 9,100 resources and 8.5 MB per patient, 72% of them charted ICU observations; this run's first 100
patients run heavier than that average:

```text
out/
├── Patient/patient/s000000-p0000.ndjson
├── Encounter/hospital-encounter/s000000-p0000.ndjson
├── Encounter/ed-encounter/s000000-p0000.ndjson
├── Observation/icu-chart-observation/s000000-p0000.ndjson
├── Observation/lab-observation/s000000-p0000.ndjson
├── ...                                  one folder per resource type, one sub-folder per kind
├── _manifests/shard-000000.json         counts, bytes, part checksums, fault counts, model hash, engine version
├── effective-model.json                 the model the run was generated from
└── import-manifest.json                 a FHIR Parameters resource for $import
```

Every command prints its outcome on standard output and anything else on standard error, and returns one of these exit
codes:

| Exit code | Meaning |
|---|---|
| `0` | Done (including skipping a shard that is already complete). |
| `1` | Error: invalid arguments or model, a failed `verify` check (or a sample too small for any statistical check, without `--allow-unmeasured`), an I/O failure, cancellation. A defect in the learner itself is reported as `internal error: <Type>` with its stack trace. |
| `2` | Refused by a safety cap (`--max-patients`, `--max-bytes`), a `--ledger` rerun of a shard written without one or with one cut short below `--ledger-cap`, or `manifest merge` of an incomplete run (a missing shard or part). |
| `3` | Mismatch: existing output or a plan disagrees with the request (seed, range, model hash, engine version), or a part is not as its shard manifest records it. |

Ctrl+C (or SIGTERM) cancels a command, which then reports what it left incomplete and exits 1; the process waits up to
30 seconds for that before exiting 130 (143 for SIGTERM) without it. A failure while cleaning up after an error or a
cancellation never replaces the original message: it is reported on standard error beside it.

### Output format

- **NDJSON only.** One UTF-8 JSON resource per line, one file per kind per shard per part:
  `<ResourceType>/<kind>/s<shard>-p<part>.ndjson`. Parts roll at the first patient past `--part-size` (default `256MB`).
- **Gzip is opt-in.** `run --compress` writes `.ndjson.gz` parts. The server's `$import` reads plain NDJSON only, so a
  compressed run gets no `import-manifest.json`.
- **Ids** are seed-derived UUIDs (version 8), stable across runs. Every resource also carries a source-style business
  `identifier`.
- **Dates** are far in the future (births 2062–2106, stays between roughly 2080 and 2200), with US Eastern offsets
  computed by an owned daylight-saving rule.
- **Canonicals are neutral**: profiles and code systems live under `http://ignixa.dev/fhir/cohort/...` and are model
  data (`canonicals.*`), so you can patch them.
- **Standard element shapes.** Patients carry a synthetic official name (`Synthetic-` and the record number), the
  US Core race, ethnicity and birth-sex extensions, a marital status and a preferred language; encounters carry a usual
  identifier assigned by the facility, the class display and a SNOMED CT type, hospital stays an HL7 priority and
  hospital service, and ED visits the patient's arrival source. Observations carry category displays and an `issued`
  instant; a share of ICU chart rounds carries reference ranges and a text heart rhythm, every triage records a text
  chief complaint, and a few ED vital signs and rejected lab draws are `cancelled` with a `dataAbsentReason` instead of a
  value (a rejected lab result also a note). A culture lists its organisms and an organism its susceptibilities as
  `hasMember` (each keeps its `derivedFrom`); each is effective at collection and `issued` when its stage is reported. Most susceptibilities report a MIC with a comparator. ICU procedures carry a
  SNOMED CT category and, where it has one, a body site. Codes and shares are authored from public standards,
  statistics and practice rationale, listed in
  [`default-model.sources.md`](https://github.com/brendankowitz/ignixa-fhir/blob/main/src/Core/Ignixa.FhirFakes.Cohort/Resources/default-model.sources.md).

## The Cohort Model

Everything the generator does is driven by a JSON **cohort model**. The shipped default model is embedded in the library;
print it with `ignixa-cohort model show`.

| Section | Holds |
|---|---|
| `canonicals` | Profile URLs and identifier and code systems written into resources. |
| `population` | Birth years, age at first admission, gender mix, deceased share. |
| `timeline` | Time zone rule, gaps between admissions, ED-to-admission hours. |
| `topology` | Stays per patient, length of stay (LOS) and its bins, ED and ICU shares, ICU LOS, units, patients per facility, admit source (removing it also removes the ED visit's arrival source) and discharge disposition. |
| `volumes` | Per-stay event counts for each volume group, by LOS bin, with a `density` multiplier each. |
| `chains` | Shares and counts of linked resources: request to dispense to administration, test to organism to susceptibility. A request's administrations are the doses *planned*: they are given on its drug's frequency and stop at the discharge. |
| `items` | Catalogs keyed by code: `lab`, `chart`, `diagnosis`, `procedure`, `drug`, `compound` and more, with displays, units, value distributions and reference ranges. An entry may name its code's `system` (an absolute URI); without one, its code is written in the catalog's standard terminology (LOINC, SNOMED CT, ICD-10-CM, ICD-10-PCS or RxNorm). A `drug` or `compound` may carry `dosing` (dose and unit, SNOMED CT route and method, a timing-abbreviation frequency, an optional infusion duration and rate), written as the dosage of its orders, hospital dispenses and administrations; the frequency spaces its ward administrations, and an ICU infusion lasts the dose over the rate, which must be per hour or minute in the dose's kind of unit; a `compound` may carry its own `code`, written where a resource codes its medication inline. |
| `panels` | Lab panels: the items reported together from one specimen, a weight, and an optional correlation matrix. |
| `baselines` | Per-item, per-patient variance share and lag-1 autocorrelation. |
| `messiness` | `scale` and the per-fault, per-kind rates (`messiness.faults.<Fault>.<Kind>`). |
| `fidelity` | Tier per provider (`labs`, `charting`): `independent`, `baseline` or `correlated`. |
| `quirks` | The flavor's systematic temporal quirks (see [Systematic quirks](#systematic-quirks)). |
| `support` | What each section rests on, and the `verify` thresholds (`support.verification`). |

Distributions are closed families sampled by inverse transform from one uniform number: `const`, `categorical`
(`weights`), `quantiles` (`knots`, linearly interpolated) and `mixture` (weighted `components`); categorical and mixture
selection use a binary search over cumulative weights. Anything a user may tweak is a keyed
object rather than an array, so it can be addressed by a merge patch or a `--set` path.

### Layers and precedence

The effective model is built from layers merged in order with [RFC 7396](https://www.rfc-editor.org/rfc/rfc7396) JSON
merge patch semantics, **last wins**:

1. **The shipped default model.**
2. **`--model <file>`**: one model layer (a merge patch). It is either hand-written or the output of
   [`learn`](#learn-a-model-from-your-own-corpus).
3. **Overlays** (`--overlay`, at most 6, in the order given). Each applies only to the patients it selects.
4. **CLI flags**: `--set`, `--density`, `--fidelity` and `--messiness`, applied in command-line order. They are applied
   again over every overlay's patch, so **a CLI flag always overrides an overlay**.

The run's effective model is hashed; the hash is recorded in every shard manifest and in `plan.json`, and the model itself
is written to `effective-model.json` in the run root.

```bash
# Print the effective model (JSON on stdout, its hash on stderr)
ignixa-cohort model show --set population.deceasedShare=0.2 > effective.json

# Print a --model file that reproduces an effective model exactly
ignixa-cohort model show --model ./pediatric.json --as-layer > pediatric-layer.json

# Validate a model and every combination of its overlays; errors are reported by JSON path
ignixa-cohort model validate --model ./pediatric.json --overlay septic-icu --overlay older-adult-renal

# List what a layer changes against the shipped default (or against --base <file>)
ignixa-cohort model diff --model ./pediatric.json
```

### Dials

`run`, `plan`, `verify`, `explain` and the `model` commands share the model flags:

| Flag | Form | Effect |
|---|---|---|
| `--model` | `<file>` | Merge a model layer over the shipped default model. |
| `--set` | `path=json` (repeatable) | Set one model value. The path is dotted; keys holding dots or other special characters go in quoted brackets: `items.diagnosis['A41.9'].weight=0`. The value is JSON: a number, a `"string"`, an object (merged member by member) or `null` (deletes the member). |
| `--density` | `group=factor` (repeatable) | Multiply a volume group's counts; sets `volumes.<group>.density`. |
| `--fidelity` | `provider=tier` (repeatable) | Set `fidelity.labs` or `fidelity.charting` to `independent`, `baseline` or `correlated`. |
| `--messiness` | `<scale>` | Multiply every fault rate; sets `messiness.scale`. `0` is a clean run, `1` (default) the default rates. |
| `--overlay` | `<name or file>` (repeatable) | Apply a shipped overlay by name, or an overlay JSON file (a value holding a path separator or ending in `.json`). Not taken by `verify` and the `model diff` command. |

`--density` keys are the **volume groups**. Each group is counted per encounter of one scope and scales one kind (and the
resources chained to it):

| Group | Scales | Counted per |
|---|---|---|
| `lab` | Lab draws (`LabSpecimen`, each running one panel of `LabObservation`s) | Hospital stay |
| `microbiology` | Microbiology specimens and tests | Hospital stay |
| `diagnosis` | `HospitalCondition` | Hospital stay |
| `procedure` | `HospitalProcedure` | Hospital stay |
| `medication` | `MedicationRequest` (with its dispenses and administrations) | Hospital stay |
| `chart` | Charting rounds of `IcuChartObservation` | ICU stay |
| `output` | Rounds of `IcuOutputObservation` | ICU stay |
| `procedureEvent` | `IcuProcedure` | ICU stay |
| `icuMedication` | `IcuMedicationAdministration` | ICU stay |
| `datetimeEvent` | `IcuProcedureDatetimeObservation` | ICU stay |
| `edDiagnosis` | `EdCondition` | ED visit |
| `edProcedure` | `EdProcedure` | ED visit |
| `edMedication` | `EdMedicationDispense` | ED visit |
| `edMedicationStatement` | `EdMedicationStatement` | ED visit |
| `edTriage` | Triage rounds of `EdObservation` | ED visit |
| `edVitalSigns` | Rounds of `EdVitalSignsObservation` | ED visit |

Counts round per stay, so the dial is not linear everywhere: `edTriage` (one event per visit) emits nothing below 0.5, and
`diagnosis` and `edDiagnosis`, whose codes are distinct within an encounter, saturate above 1 at the number of diagnosis
codes. A density of `0` removes the group.

### Fidelity tiers

| Tier | What values get |
|---|---|
| `independent` | Each value is drawn from the item's marginal distribution on its own. |
| `baseline` | Adds each patient's random effect from `baselines.<item>.betweenPatientShare`. |
| `correlated` (default) | Also correlates a lab panel's items through `panels.<panel>.correlation`, and chains successive values within a stay by `baselines.<item>.lag1` (AR(1)). |

Every tier keeps each item's marginal distribution, and keeps a round's blood pressures coherent: diastolic, mean and
systolic are correlated and always in that order. `learn` does not learn fidelity: a learned layer runs at the default
`correlated` tiers, which use its panels and baselines, unless `--fidelity` selects another. `independent` generates labs and
charting fastest and suits load tests that never read values.

### Overlays

An overlay is a named patch applied to **some patients only**, plus optional forced clinical episodes:

```json
{
  "name": "septic-icu",
  "description": "A septic ICU pattern for 15% of patients with an ICU stay.",
  "applies": { "fraction": 0.15, "when": { "encounter.hasIcu": true } },
  "patch": { "volumes": { "chart": { "density": 1.4 } } },
  "episodes": [
    {
      "at": "icu.start",
      "condition": "A41.9",
      "labs": [ { "item": "2524-7", "trajectory": "rise-then-plateau", "peakRatio": 2.5 } ]
    }
  ]
}
```

- **`applies.when`** predicates (all optional; every given one must hold): `encounter.hasIcu` and `encounter.hasEd`
  (some stay has an ICU stay or arrives through the ED; `false` means none does), `age.min` and `age.max` (inclusive,
  in completed years **at the patient's first admission**), and `losBin` (some stay falls in that `topology.losBins` bin).
- **`applies.fraction`** thins the matching patients to that share with a stateless hash draw, so the same patients are
  selected in every run and shard.
- **`patch`** is merged over the base model for the selected patients. Patient skeletons and facility reference data
  always come from the base model, so an overlay cannot patch `population`, `timeline`, `topology`, `canonicals`,
  `items.drug`, `items.compound`, `modelVersion` or `flavor`. Change those in a model layer (`--model` or `--set`).
- **`episodes`** fire on **every stay of a selected patient that has the anchor** (`admit`, `ed.arrival` or `icu.start`):
  a hospital condition recorded at the anchor (`condition`, an `items.diagnosis` code, with an optional `display`) and
  lab trajectories after it (`rise-then-plateau`, `rise-then-fall` or `fall-then-recover`, scaled by `peakRatio`).

Shipped overlays (authored illustrations, not learned from data):

| Name | Selects | Does |
|---|---|---|
| `icu-heavy` | 30% of patients with an ICU stay | Doubles ICU charting and outputs; 1.5× ICU procedures, medications and datetime events. It cannot add ICU stays; raise `topology.icuShare` for that. |
| `older-adult-renal` | 50% of patients aged 75 or more at first admission | Shifts creatinine (`2160-0`) and urea nitrogen (`3094-0`) values upward. |
| `septic-icu` | 15% of patients with an ICU stay | ICU chart density 1.4, a sepsis diagnosis (`A41.9`) at each ICU start, and lactate (`2524-7`) rising to 2.5× and holding. |

## Recipes

Each recipe is a complete command; add `--seed` and `--patients` as you need.

**An ICU-heavy cohort.** More patients with ICU stays (a model change) and heavier ICU documentation for some of them (an
overlay):

```bash
ignixa-cohort run --set topology.icuShare=0.9 --overlay icu-heavy --patients 1000 --out ./icu-heavy
```

**A pediatric shift.** The default population is adult, and a population change belongs in a model layer, not an overlay.
Save this as `pediatric.json`:

```json
{
  "population": {
    "ageAtFirstAdmission": { "family": "quantiles", "knots": [0, 1, 2, 4, 7, 10, 13, 15, 17] }
  }
}
```

```bash
ignixa-cohort run --model ./pediatric.json --patients 1000 --out ./pediatric
```

Lab value distributions and reference ranges stay adult; patch `items.lab.<code>` in the same layer if that matters to you.

**Mess at 3× the default rates.** Every fault rate is multiplied by 3 (probabilities are clamped to 1):

```bash
ignixa-cohort run --messiness 3 --patients 1000 --out ./messy
```

**A clean run.** No injected faults and no systematic quirks:

```bash
ignixa-cohort run --messiness 0 --set quirks.enabled=false --patients 1000 --out ./clean
```

**10× lab frequency.** Ten times the lab draws per hospital stay:

```bash
ignixa-cohort run --density lab=10 --patients 1000 --out ./lab-heavy
```

**A new lab item correlated with an existing panel.** Add the item, put it in a panel (a merge patch replaces arrays
whole, so give the full `items` list and correlation matrix), and give it a baseline; the default `correlated` tier reads both. Save as
`ionized-calcium.json`:

```json
{
  "items": {
    "lab": {
      "1994-3": {
        "display": "Calcium.ionized [Moles/volume] in Blood",
        "unit": "mmol/L",
        "decimals": 2,
        "values": { "family": "quantiles", "knots": [0.85, 1.0, 1.08, 1.13, 1.17, 1.21, 1.25, 1.3, 1.45] },
        "referenceLow": 1.12,
        "referenceHigh": 1.32
      }
    }
  },
  "panels": {
    "magnesium-phosphate": {
      "items": ["19123-9", "2777-1", "1994-3"],
      "correlation": [
        [1, 0.2, 0.3],
        [0.2, 1, 0.1],
        [0.3, 0.1, 1]
      ]
    }
  },
  "baselines": {
    "1994-3": { "betweenPatientShare": 0.4, "lag1": 0.6 }
  }
}
```

```bash
ignixa-cohort model validate --model ./ionized-calcium.json
ignixa-cohort run --model ./ionized-calcium.json --patients 1000 --out ./ionized-calcium
```

The correlation matrix must be symmetric with a unit diagonal and positive definite, and an item may be in only one
panel with a matrix.

**No charting.** Remove every group of the charting provider (ICU chart, output and datetime events, ED triage and
vital signs). The run shrinks by about 70%:

```bash
ignixa-cohort run --density chart=0 --density output=0 --density datetimeEvent=0 \
  --density edTriage=0 --density edVitalSigns=0 --patients 1000 --out ./no-charting
```

## Messiness

The rule is **messy only the way real acute-care data is**. Faults come from a closed catalogue; each entry reproduces a
phenomenon seen in real acute-care data. Four faults (`MissingUnit`, `DroppedOptionalLink`, `ExactDuplicate` and
`DuplicateIdentifier`) default to a measured rate, a rounded headline aggregate of the reference corpus; every other
fault defaults to an authored placeholder of 0.1%. A model can rate only catalogued faults, on
the kinds each lists. There is no random corruption: output is always schema-valid R4 with intact references (use the
[edge-case pipeline](./fhir-fakes.md#edge-case--fuzz-data-generation) for adversarial data).

A fault decision is a stateless Bernoulli draw on `hash(seed, resource key, fault kind) < rate × messiness.scale`, so it
never shifts any other value.

### Fault catalogue

| Fault | What it does | Can apply to | Shipped default rate |
|---|---|---|---|
| `UnitVariant` | Writes the unit with a case or spelling variant of the usual unit. | Lab, ED, ED vital signs, ICU chart and ICU output observations | Lab 0.11%, ICU chart 0.12% |
| `MissingUnit` | Keeps the numeric value but drops its unit. | Same as above | Lab 5.8%, ICU chart 14% |
| `SentinelValue` | Records a placeholder number such as 999999 instead of a measurement. | Same as above | Lab and ICU chart 0.1% |
| `ImplausibleValue` | Records a physiologically implausible reading: ten times the largest magnitude the item's values reach, and at least 10. | Same as above | Lab and ICU chart 0.1% |
| `FloatNoise` | Writes the decimal with binary floating-point noise in its trailing digits. | Same as above | Lab and ICU chart 0.1% |
| `ReducedDatePrecision` | Writes a clinical event time as a date only. | Lab specimen and observation, hospital/ED/ICU procedures, medication request, hospital and ED dispenses, ED medication statement, hospital and ICU administrations | 0.1% each |
| `TrailingWhitespace` | Ends a display or text value in whitespace. | Hospital and ED conditions, hospital/ED/ICU procedures, ED medication statement, lab observation | 0.1% each |
| `PlaceholderText` | Replaces a text value or comment with a run of underscores. | ED medication statement, lab observation | 0.1% each |
| `FreeTextCode` | Carries a coded element as free text only, with no coding. | Hospital and ED conditions, hospital/ED/ICU procedures, ED medication statement | 0.1% each |
| `CodeSystemFallback` | Records the code in a local code system instead of the standard terminology. | As `TrailingWhitespace` | 0.1% each |
| `DroppedOptionalLink` | Leaves an optional element out, such as the discharge disposition. | Hospital encounter | 15% |
| `ExactDuplicate` | Emits a second copy of the resource, identical apart from its id. | Lab, ED vital signs, ICU chart and ICU output observations | Lab 0.17%, ICU chart 0.29% |
| `DuplicateIdentifier` | Files a distinct result under another result's business identifier. | Lab and ICU chart observations | 0.097% each |
| `CorrectedStatus` | Sets the result status to `corrected` rather than `final`. | Lab, microbiology test/organism/susceptibility and ICU chart observations | 0.1% each |
| `BoilerplateNarrative` | Gives the result a generic, repeated comment instead of a specific one. | Lab and microbiology test observations | 0.1% each |

Kinds the shipped model does not rate (for example `MissingUnit` on ED vital signs) carry no fault until a model layer
rates them: `--set messiness.faults.MissingUnit.EdVitalSignsObservation=0.02`. The same path set to `0` switches one
fault off for one kind. A model that rates `ImplausibleValue` on a kind is rejected if an item of that kind's catalog
cannot write the reading at its `decimals`. The catalogue is also available from the library as `FaultCatalogue.All`.

### Systematic quirks

Three temporal quirks are part of the `acute-care` flavor's shape. They are **on by default**, are **not faults** (no
catalogue entry, ledger line or fault count), and are **not scaled by `messiness.scale`**:

| Switch | Quirk |
|---|---|
| `quirks.lastLocationOverrun` | A **hospital stay's** last location period ends a little after the stay (an authored documentation lag: median 12 minutes, up to 4 hours). ED and ICU locations end with their encounter. |
| `quirks.edEndsBeforeAdmission` | An ED visit ends before the hospital stay it leads to starts (99% of visits). |
| `quirks.midnightProcedureTimes` | Hospital procedure times are padded to local midnight of their day. |

Switch the whole group off with `--set quirks.enabled=false`, or one quirk with, for example,
`--set quirks.midnightProcedureTimes=false`. A quirk applies only when both `quirks.enabled` and its own switch are on.

### Ground truth: manifests, ledger and explain

Every shard manifest counts the injected faults by fault (`faultCounts`). For a per-resource record, add `--ledger`:

```bash
ignixa-cohort run --seed 42 --patients 100 --out ./out-ledger --ledger
head -n 3 ./out-ledger/_ledger/shard-000000.ledger.jsonl
```

```json
{"kind":"HospitalMedicationAdministration","id":"57b62fd7-621c-822b-acc5-08ad11699b20","fault":"ReducedDatePrecision"}
{"kind":"LabObservation","id":"11869872-0293-89aa-9a8b-aa9b4ebbd3c9","fault":"MissingUnit"}
{"kind":"LabObservation","id":"9ecfa8c6-2158-8631-83e3-86625054c301","fault":"MissingUnit"}
```

The ledger holds one line per injected fault in emission order, at most `--ledger-cap` lines per shard (default 100,000;
the manifest still counts every fault). Its `.ledger.jsonl` extension keeps `learn` and `verify` from reading it as
resources. A shard that is already complete without a ledger, or with one cut short below the `--ledger-cap` now asked for,
is refused with exit 2 when rerun with `--ledger`; add `--force` to regenerate it.

To ask "why is this resource like this?", `explain` recomputes every fault of one resource from the run's model and seed,
with or without a ledger:

```bash
ignixa-cohort explain --run ./out-ledger --id 57b62fd7-621c-822b-acc5-08ad11699b20
```

```text
Resource: MedicationAdministration/57b62fd7-621c-822b-acc5-08ad11699b20
Kind: HospitalMedicationAdministration
Shard: 0
Patient: Patient/a8880a27-b7c0-8726-8f42-da778cda9ee1 (index 0)
Faults: ReducedDatePrecision
```

`run` writes `effective-model.json` into the run root, so `explain` needs no model flags. Without it, `explain` falls back
to the run's `plan.json`, then to the shipped default model; `--plan` or the model flags override. An `--id` that is not a
FHIR id, or a damaged part line (named by part and line number), exits 1; a resource that regenerating its patient from
the run's model and seed does not produce exits 3, as the run's parts disagree with its model.

## Learn a Model from Your Own Corpus

The shipped model is demo-sized and rounded. For full fidelity, learn a model layer from an acute-care FHIR NDJSON corpus
you are entitled to use. The learner is source-agnostic: no corpus-specific string is compiled into the tool, so you tell
it which kind each record is with a **kind map**.

```json
{
  "byProfile": {
    "https://example.org/fhir/StructureDefinition/lab-result": "LabObservation",
    "https://example.org/fhir/StructureDefinition/icu-chart-event": "IcuChartObservation"
  },
  "byFile": {
    "patients": "Patient",
    "admissions": "HospitalEncounter",
    "ed-visits": "EdEncounter"
  }
}
```

- `byProfile` matches a record's `meta.profile`; `byFile` matches its file stem (the file name without `.gz` and then
  `.ndjson`, `.jsonl` or `.json`). Both are optional and exact (case-sensitive); any profile match outranks the file.
- An entry matches only records whose `resourceType` is its kind's resource type.
- Values are kind names:

| Resource type | Kinds |
|---|---|
| `Patient` | `Patient` |
| `Encounter` | `HospitalEncounter`, `EdEncounter`, `IcuEncounter` |
| `Condition` | `HospitalCondition`, `EdCondition` |
| `Procedure` | `HospitalProcedure`, `EdProcedure`, `IcuProcedure` |
| `Specimen` | `LabSpecimen`, `MicrobiologySpecimen` |
| `Observation` | `LabObservation`, `EdObservation`, `EdVitalSignsObservation`, `MicrobiologyTestObservation`, `MicrobiologyOrganismObservation`, `MicrobiologySusceptibilityObservation`, `IcuChartObservation`, `IcuOutputObservation`, `IcuProcedureDatetimeObservation` |
| `Medication` | `MedicationCatalogEntry`, `CompoundMedication` |
| `MedicationRequest` | `MedicationRequest` |
| `MedicationDispense` | `HospitalMedicationDispense`, `EdMedicationDispense` |
| `MedicationStatement` | `EdMedicationStatement` |
| `MedicationAdministration` | `HospitalMedicationAdministration`, `IcuMedicationAdministration` |
| `Organization`, `Location` | `Organization`, `Location` |

Records whose kind does not resolve are ignored; `learn` prints how many there were of each resource type.

```bash
# Learn a model layer (a --model file) from a directory, a .zip, or a .ndjson / .ndjson.gz file
ignixa-cohort learn --input ./my-corpus --kinds ./my-corpus.kinds.json --out ./my.cohort.json

# Generate from it; the default correlated tiers use the learned panels and baselines
ignixa-cohort run --model ./my.cohort.json --seed 42 --patients 100 --out ./out-learned

# Check the generated sample against the model
ignixa-cohort verify --model ./my.cohort.json --sample ./out-learned

# Or check the corpus itself against the learned model, with your kind map
ignixa-cohort verify --model ./my.cohort.json --sample ./my-corpus --kinds ./my-corpus.kinds.json --report ./my-corpus-verify
```

**Hygiene.** `learn` suppresses every learned cell (category, catalog entry, quantile table, correlation) resting on fewer
than `--min-patients-per-cell` patients (default 10) and keeps no row-level values. What a few patients alone show is
withheld too, however many patients the cell counts: a share when the patients with a hit, or those without, are some but
too few; events per encounter, stays per patient and children per order when too few patients have any, or more than one;
an item's baseline and correlation when its values differ in too few; a reference range or a number of decimals that only a
few patients' results have. Each knot of a table is a mean of values of at least that many patients. So that no suppressed
group can be worked out by subtraction, a section's `support` counts only patients, rounded down to a multiple of that
minimum, and suppressed cells; `learn` prints the exact counts of odd records on standard output instead.

This is suppression of small groups, not a formal privacy guarantee. A patient with far more values than the others a knot
rests on can dominate its mean, and two layers learned from corpora differing in a few patients can be compared. A model
learned from a corpus carries that corpus's terms of use: keep it where those terms allow, and do not commit it to a public
repository.

Rates are learned only for catalogued faults. A learned formulary (`items.drug`) replaces the shipped one, its compounds
included. `learn` fails with `file:line` and a nonzero exit, and writes nothing, on a bad line, a truncated archive or a
corpus with no resolvable records. When no cell meets `--min-patients-per-cell`, it still writes the layer (which then
changes nothing but `support`) and warns on standard error.

**Values the discharge cuts.** The engine ends an ICU stay and an order's doses at the discharge, so `learn` estimates
`topology.icuLosDays` and `chains.requestToAdministration.children` as they were before that cut (a product-limit
estimate). For doses it needs an order's `authoredOn`, its hospital stay's end, and its frequency: a timing abbreviation in
`dosageInstruction.timing.code`, or `timing.repeat` with a `frequency` per `period` of hours or days.
`support.chains.administrations` says `planned` when it had them, and `given` when the table is the doses as recorded, which
a run then cuts again.

**Code systems.** Each learned catalog entry names the system most of its code's records use when that is not the
catalog's standard terminology, so a run labels the corpus's local codes as the corpus does. A record counts as a
`CodeSystemFallback` only when its system differs from its own code's (for a code too thin to have one, from the systems
the catalog uses), so a corpus that codes a catalog in two systems by code learns its mis-coding rate, not its split.

**Panels.** Lab results are grouped into draws by the Specimen they reference. When at least half of the sampled draws
fall on the shipped model's panels, `learn` re-weights those panels. Otherwise, as for a corpus that codes its labs in a
code system of its own, it derives panels from the corpus: each distinct set of co-drawn codes that the learned
`items.lab` catalog keeps and that rests on at least `--min-patients-per-cell` patients becomes a panel named
`learned-01`, `learned-02`, … (most frequent first). Draws of thinner code sets count toward the panel sharing most of
their codes. Weights are draw shares, and correlations are learned as for the shipped panels. The derived panels replace
the shipped ones (`support.panels.definitions` is `corpus`). A lab item that no derived panel lists stays in the catalog
but is never drawn, and `verify` skips its checks as `in no panel, so the engine never draws it`. `verify` itself never
derives panels: it weighs the sample over the model's own panels, however thin some of them are in the sample.

**`verify`** re-learns the sample with the same analyzers and diffs every section against the model (distribution
distances, count percentiles, chain rates against binomial intervals, correlation distance, fault rates), validates a
deterministic sample of resources against the R4 core definitions, their invariants included, censuses references and
checks that every fault is catalogued. Thresholds are the model's `support.verification`. It writes `verify.json` and
`verify.md`, both or neither: to `_verify` under a sample directory, to `<file>.verify` beside a sample file, or to
`--report`. It exits 0 only when no check fails (warnings and skips do not fail) and at least one statistical check is
measured (or `--allow-unmeasured` is given), and the reports' `passed` and the summary line say the same. Without `--kinds`
it recognizes the profiles the engine writes under the model.

A sample too small to measure is not a pass. Statistical checks (quantiles, counts, shares, weights, correlations,
baselines, fault rates) are skipped for cells resting on fewer than 10 patients, learn's default
`--min-patients-per-cell`, when the model puts few enough patients there. A code, item or group that the model shows in
clearly more of the sample's patients fails instead: a run without its most common diagnosis is not a small sample. Drug
weights are not compared when the sample orders compounds, as every run of the default model does (`$.items.drug` is then
skipped), but a drug or compound missing from such a sample still fails by name. When none of the checks can be measured,
`verify` still writes its reports (with `passed: false`) but exits 1 with
`no statistical check could be measured: the sample is too small for --min-patients-per-cell 10`, unless
`--allow-unmeasured` accepts that (it then warns and exits as the checks say). When fewer than half are measured,
standard error says `measured K of M statistical checks`. A volume group the model draws but the sample holds none of
(cultures in a three-patient run, say) fails only when the sample's encounters make that absence unlikely, beyond `z`
standard errors of the events the model expects there; otherwise its check is skipped as too few. Where
`volumes.maxResourcesPerPatient` cuts a kind for some patients, its counts, chains and baselines are skipped with that
reason, and so is whatever the model says cannot occur, such as charting in a model without ICU stays. At a messiness above
about five times the default, baselines are skipped too: re-drawn copies hide them. An overlay's run cannot be verified, as
`verify` takes no `--overlay`.

What `verify` can see depends on the sample's size, as each check allows for sampling error. Doubled lab volumes fail with
150 patients. Doubled planned doses per order need about 3,000: the discharge hides most of the extra ones, and at 1,000
patients the difference is still within the allowance. Verify as many patients as the change you want to catch needs.

## Determinism and Engine Versions

Output for patient *i* is a pure function of `(engine version, effective model hash, flavor, seed, i, output-affecting
options)`. It does not depend on shard layout, parallelism (`--parallelism` never changes output), machine, wall clock or
run order. The guarantees, each covered by tests:

1. The same inputs give identical bytes on any machine.
2. Shards concatenated per kind, in patient order, equal the single run.
3. Patients `[0, n)` of an N-patient run equal an n-patient run (apart from the facility count of the reference data).
4. Patient *i* generated alone equals patient *i* in a run.
5. Changing one provider's model section changes no other provider's bytes (except what depends on the patient
   skeleton by design).
6. Messiness decisions are stateless per `(seed, resource key, fault kind)`: `--messiness 0` reproduces the clean base
   exactly, and messy output differs only where a fault fired.

How it is achieved: counter-based randomness keyed by `(seed, patient, provider, scope, slot)` instead of a random stream;
seed-derived ids; no wall clock, `Random`, `Guid.NewGuid`, `GetHashCode` or dictionary-order dependence; arithmetic-only
value paths with frozen `Exp`/`Log` kernels and integer-scaled decimal formatting (float-noise faults, and dosing numbers
taken from the model, use invariant round-trip double formatting); an owned US daylight-saving rule instead
of the OS time zone database. The hash, keyed random draws, ids and math kernels are the public, frozen
`Ignixa.FhirFakes.Determinism` primitives that Fakes' own reproducible generation also uses.

**What is reproducible across machines:** uncompressed part bytes, their SHA-256 checksums, and every count and total in
the manifests. **What is not:** the SHA-256 of `--compress` parts is reproducible only on the same OS and runtime build,
because the gzip header records the OS and the bundled zlib's deflate output can differ between builds. Reruns on the
same machine are identical.

**Engine versions.** Any byte change to existing output bumps `CohortInfo.EngineVersion` and adds a row to
[`ENGINE-VERSIONS.md`](https://github.com/brendankowitz/ignixa-fhir/blob/main/src/Core/Ignixa.FhirFakes.Cohort/ENGINE-VERSIONS.md).
Every shard manifest and plan records the engine version, and `run --plan` refuses a plan made by another engine version
(exit 3).

| Version | Change |
|---|---|
| 1 | Initial engine. |
| 2 | Encounter location, `partOf`, `serviceProvider`, hospitalization; ED and ICU charting kinds; source-style business identifiers on every kind. |
| 3 | Messiness on by default (graph faults, default rates in the default model); UCUM `system` and `code` on every quantity. |
| 4 | Systematic quirks on by default. |
| 5 (current) | Acute-care element shapes (medication kinds; US Core patient and encounter elements; FHIR R4 observation, microbiology, procedure and condition elements); nine-digit medical record numbers; authored hospital last-location overrun. |

## Scale Operations

The unit of work is a **shard**: a contiguous patient range one task generates. Shards need no coordination; a run is
complete when every shard's manifest exists.

### Plan

`plan` calibrates the model in process on the first `--calibration-patients` patients (default 2,000) and estimates the
run:

```bash
ignixa-cohort plan --target-size 1PB --size-basis raw --shard-size 64GB --cores 512 --out ./plan.json
```

```text
Calibrated on 2,000 patients: 18,284,611 resources, 16,997,705,328 bytes (8,498,852 bytes per patient).
...
Patients:   117,662,908
Resources:  1,075,710,839,281
Bytes:      999,999,993,080,974 raw NDJSON (1 PB); about 62.5 TB gzip at ratio 16
...
Shards:     15,625 of up to 64 GB raw
Core-hours: 13,888.9 at 20 MB/s per core
Wall clock on 512 cores: 27.1 hours
Objects:    4,296,875 (parts plus one manifest per shard)
Plan written to ./plan.json; run each shard with: run --plan <plan> --shard i --out <run> --max-patients 7531 --max-bytes 80.01GB
```

- Size by `--patients N` or `--target-size` (`--size-basis raw`, the default, counts uncompressed NDJSON;
  `compressed` converts with `--compression-ratio`, default 16).
- A `--target-size` smaller than one patient is an error (exit 1); no plan is written.
- `--cores N` estimates wall clock; `--deadline <hours>` estimates the cores needed instead.
- `plan.json` holds the patients, shard count, seed, engine version, flavor and the full effective model with its
  overlays and hash. Every `run --plan` refuses a plan whose model no longer matches its hash (exit 3).
- The printed `--max-patients` is the largest shard's patient count, and `--max-bytes` its estimated size with 25%
  headroom. Heavy-tailed patients can push a small shard past the byte cap; such a shard stops incomplete with exit 2
  and writes no manifest, so rerun it with a higher `--max-bytes`.

**Sizing compute.** Core-hours assume `--mbps-per-core` (default 20 MB/s). Generation itself is much faster, about
900 MB/s per core into a null sink, and `plan` prints this machine's measured rate. Real runs are usually **bound by
storage, not CPU**: a 100 GB local run on 16 logical cores wrote about 241 MB/s in total (about 15 MB/s per core). Measure
your own sink with a trial shard and pass its per-core rate as `--mbps-per-core`.

### Run shards

```bash
# A shard of a plan (0-based); falls back to COHORT_SHARD_INDEX
ignixa-cohort run --plan ./plan.json --shard 0 --out ./run --max-patients 7531 --max-bytes 80.01GB

# Without a plan: shard i of N of a run defined by flags; falls back to COHORT_SHARD_INDEX and COHORT_SHARD_COUNT
ignixa-cohort run --seed 42 --patients 10000 --shard 3/8 --out ./run2

# An explicit patient range [a, b), written as shard 0 of its own --out
ignixa-cohort run --seed 42 --range 3000:4000 --out ./range-3000
```

- **Caps.** `run` refuses a shard above `--max-patients` (default 10,000) and stops before `--max-bytes` (default `10GB`)
  of uncompressed output, with exit 2, so a typo cannot write a petabyte.
- **Atomic.** Parts are committed only when complete and the shard manifest is written last: a shard is complete if and
  only if its manifest exists. A stopped or killed shard leaves no manifest and no part with a partial line. A hard kill
  can leave `*.tmp` files, which no command reads; the shard's next run deletes its own, never another shard's.
- **Idempotent.** Rerunning a complete shard with the same inputs skips it (exit 0); `--force` regenerates it, with
  identical checksums. A complete shard with a different seed or range is refused (exit 3) unless `--force` is given, and so
  is one with a part that is missing or, uncompressed, not of its recorded length. Part contents are not hashed, and
  `--part-size` is not compared.
- **One model per run root.** `plan.json` and `effective-model.json` in the run root are left alone when identical and
  refused with exit 3 when different, **even with `--force`**: use another `--out` for another model or plan. They are
  created only if absent, the model file first, so of two shards started at once on an empty run root with different
  models, one runs and the other is refused with exit 3 before writing anything; of two plans of the same model, the
  one that loses `plan.json` is refused leaving only the model file both record.
- **Reference data.** A facility's Organization, Location and Medication resources are written once per run, by the shard that
  holds the facility's first patient (every 5,000th by default, `topology.patientsPerFacility`), so concatenated shards
  equal one run. A shard whose first patients belong to a facility that began earlier therefore references resources in
  another shard: to `verify` a sample of shards, include the shard that owns each facility, or verify a `--range` instead.
- **Import manifest.** Generating any shard (a missing one, or with `--force`) first removes the run's
  `import-manifest.json` (every numbered file, when it is split), so a shard regenerated after a merge invalidates it; a
  whole run writes it again, and a sharded run gets it again from `manifest merge`. A shard that is skipped or refused up front leaves it alone. `manifest merge`
  requires a quiescent run: run it only when no shard is generating, since a shard regenerated while the merge reads the
  manifests can leave an import manifest that lists parts the shard has since replaced. If a whole run's
  shard completes but its import manifest cannot be written, `run` says so and exits 1; rerun it to write the manifest.
- **`--out`.** A local path, or a URI with `scheme://`. A value with a scheme but no `//` (such as `https:/x/y`) is
  refused (exit 1) rather than taken for a local path; write `./https:/x/y` for such a directory.
- **Ranges.** A `--range` run also writes the reference data of every facility its patients belong to, byte for byte as the
  full run does, so all its references resolve and `verify` accepts it on its own. Ranges of one facility therefore repeat
  that facility: they are samples, not shards to concatenate. A `--range` run refuses (exit 3, even with `--force`) an
  `--out` whose shard 0 manifest covers another range or cannot be read.

### Run layout

```text
<run>/
├── <ResourceType>/<kind>/s<shard>-p<part>.ndjson   parts; shard padded to 6 digits, part to 4; .ndjson.gz with --compress
├── _manifests/shard-<shard>.json                   one per complete shard
├── _ledger/shard-<shard>.ledger.jsonl              with --ledger
├── _verify/verify.json, verify.md                  written by verify --sample <run>
├── plan.json                                       with --plan
├── effective-model.json                            every run
└── import-manifest.json                            whole uncompressed runs, or manifest merge; above 50,000 parts,
                                                    import-manifest-0001.json, -0002.json, ... instead
```

A **shard manifest** records `shardIndex`, `firstPatient`, `endPatient`, `engineVersion`, `modelHash`, `seed`,
`compressed`, `truncations` (resources dropped by the per-patient heavy-tail cap), `kinds` (resources and bytes per kind),
`faultCounts` and `parts` (kind, path, bytes, resources and SHA-256 of each part).

### Merge manifests

A whole run (no `--shard`, `--range`, `--plan` or shard environment variables, and not `--compress`) writes
`import-manifest.json` itself, unless it has no patients. A run made shard by shard gets it from `manifest merge`, which
also prints the run's totals:

```bash
ignixa-cohort manifest merge --run ./run --url-prefix https://storage.example.org/cohorts/run1
```

| Exit code | When |
|---|---|
| `0` | Merged. A compressed run, or one without patients, prints its totals but gets no import manifest. |
| `1` | No shard manifest, or one cannot be read. |
| `2` | Refused, the run is incomplete: a shard below the highest present, or any shard of the run's `plan.json`, has no manifest, or a part that a manifest lists is missing. |
| `3` | Refused, the shards are not one run's: they differ in seed, model hash or engine version, ranges do not follow on, or they disagree with `plan.json`; or an uncompressed part is not of its recorded length. |

Every check runs before anything is written. Without a `plan.json`, missing shards **after** the highest complete one
cannot be detected; `merge` says so on standard error and names the patients covered.

### Load with $import

`import-manifest.json` is a FHIR `Parameters` resource with `inputFormat` `application/fhir+ndjson`, mode
`IncrementalLoad` and one `input` (`type`, `url`) per part, in shard order and, within a shard, in dependency order
(reference data, patients, encounters, then the resources that reference them).

The server reads each `url` through its configured [blob storage](/docs/server/configuration#blob-storage), so give `run` or
`manifest merge` the `--url-prefix` that matches it, and copy the run there:

| Server storage | Copy the run to | `--url-prefix` |
|---|---|---|
| `BlobStorage:Provider` `Local` | `<RootDirectory>/import/run1`, where `BlobStorage:RootDirectory` is an absolute path | `import/run1` (relative to that root) |
| `BlobStorage:Provider` `Azure` | `import/run1` in a container of the configured storage account | `https://<account>.blob.core.windows.net/<container>/import/run1` |

```bash
# Local storage rooted at /var/fhir/blobs: generate straight into it
ignixa-cohort run --seed 42 --patients 100 --out /var/fhir/blobs/import/run1 --url-prefix import/run1
```

A relative prefix has `/` separators and no leading `/`, drive, whitespace, or empty, `.` or `..` segment. A prefix with a
query or fragment is refused, so no storage signature ends up in the manifest: the server uses its own credentials.

Without `--url-prefix` the URLs are `file://` ones for the run directory. They locate the parts on the machine that wrote
them, for local scripts or another server that reads `file://`; an import into an Ignixa server fails on them with either
provider. Rerun the same command with `--url-prefix` to rewrite the manifest: the complete shard is skipped.

```bash
curl -X POST "https://fhir.example.org/tenant/1/\$import" \
  -H "Content-Type: application/fhir+json" \
  --data-binary @./run/import-manifest.json
```

**Each manifest file is one `$import` request.** A run of more than 50,000 parts gets numbered files, `import-manifest-0001.json`
and up, of at most 50,000 inputs (about 15 MB) each, since the server refuses a request body above
`Kestrel:Limits:MaxRequestBodySize` (30 MB by default). Post every file; the order does not matter.

The import runs as a background job: the server answers `202 Accepted` with a `Content-Location` status URL
(`/tenant/{tenantId}/_import/{jobId}`) to poll until it returns `200 OK`.

- **Order does not matter.** An end-to-end test imports the inputs in reverse order (observations and administrations
  before patients, encounters and medications), one file at a time, with no errors: the server stores references without
  resolving them at import time. Shards and kinds can be imported in any order.
- **No gzip.** `$import` reads plain NDJSON lines only; do not use `--compress` for runs you will import.
- Tune the server with the [bulk import settings](/docs/server/configuration#bulk-import-tuning).

### Sample: Kubernetes Indexed Job

Orchestration is yours to choose; the contract is "one task per shard index". This cloud-neutral sample runs every shard
of the 1 PB plan above as a Kubernetes [Indexed Job](https://kubernetes.io/docs/concepts/workloads/controllers/job/#completion-mode),
mapping the job completion index to `COHORT_SHARD_INDEX`. It assumes an image with the .NET 10 runtime and `ignixa-cohort`
installed, the plan in a ConfigMap, and a shared `ReadWriteMany` volume for the run root. Its per-index retry limit
(`backoffLimitPerIndex`, `maxFailedIndexes`) and the `FailIndex` action of its pod failure policy need Kubernetes 1.29
or later (beta and on by default from 1.29, stable from 1.33; `podFailurePolicy` itself is stable from 1.31).

```bash
kubectl create configmap cohort-1pb-plan --from-file=plan.json=./plan.json
```

```yaml
apiVersion: batch/v1
kind: Job
metadata:
  name: cohort-1pb
spec:
  completionMode: Indexed
  completions: 15625            # the plan's shard count
  parallelism: 128              # shards running at once
  backoffLimitPerIndex: 3       # transient failures: a retried shard regenerates identical bytes
  maxFailedIndexes: 10          # stop the Job early when shards keep failing deterministically
  podFailurePolicy:
    rules:
      # Exit 2 (a cap stopped the shard) and exit 3 (plan or model mismatch) recur on every retry: fail the index at
      # once. Rerun a capped shard with a higher --max-bytes; fix the plan or model for a mismatch.
      - action: FailIndex
        onExitCodes:
          containerName: cohort
          operator: In
          values: [2, 3]
      # Preemption and eviction are not the shard's fault: retry without counting them.
      - action: Ignore
        onPodConditions:
          - type: DisruptionTarget
  template:
    spec:
      restartPolicy: Never
      containers:
        - name: cohort
          image: registry.example.org/ignixa-cohort:alpha
          command: ["ignixa-cohort"]
          args:
            - run
            - --plan
            - /plan/plan.json
            - --out
            - /data/cohort-1pb
            - --max-patients
            - "7531"
            - --max-bytes
            - 80.01GB
            - --parallelism
            - "4"
          env:
            # Kubernetes sets JOB_COMPLETION_INDEX in an Indexed Job from this annotation. Declaring it first lets
            # COHORT_SHARD_INDEX reference it.
            - name: JOB_COMPLETION_INDEX
              valueFrom:
                fieldRef:
                  fieldPath: metadata.annotations['batch.kubernetes.io/job-completion-index']
            - name: COHORT_SHARD_INDEX
              value: $(JOB_COMPLETION_INDEX)
          resources:
            requests:
              cpu: "4"              # match --parallelism; size memory from a trial shard
          volumeMounts:
            - name: plan
              mountPath: /plan
              readOnly: true
            - name: data
              mountPath: /data
      volumes:
        - name: plan
          configMap:
            name: cohort-1pb-plan
        - name: data
          persistentVolumeClaim:
            claimName: cohort-data
```

`run --plan` reads the shard index from `COHORT_SHARD_INDEX` when `--shard` is absent (`COHORT_SHARD_COUNT` is optional and
must equal the plan's shard count). When the Job has finished, merge the manifests and load the run:

```bash
ignixa-cohort manifest merge --run /data/cohort-1pb --url-prefix https://storage.example.org/cohorts/cohort-1pb
```

`--out` takes a local path (including a mounted network volume or object-storage mount); remote sink URIs are not
supported yet.

### Scale ladder

All rungs use the same model and seed, so smaller runs are prefixes of larger ones. Sizes are raw NDJSON at the default
density unless the rung says otherwise.

| Rung | Patients | Raw size | Use |
|---|---|---|---|
| dev | 100 | ~0.9 GB | Local development; quick smoke run. |
| CI | ~1,000 at `--density chart=0.1` | ~3.3 GB | Merge gates: `verify`, `plan` accuracy, learn/generate round trip. |
| local perf | ~12,000 | ~100 GB | Throughput and `plan` accuracy on a real disk. |
| perf | 100,000–1,000,000 | 0.8–8 TB | Throughput and fidelity at scale. |
| 10 TB | ~1,200,000 | ~10 TB | End to end, verified on sampled patient ranges (`--range`, each in its own `--out`). |
| max | ~120,000,000 | ~1 PB | The largest scenario. |

## Library Usage

The library generates in process with no I/O; the CLI adds files, shards and manifests on top of it.

```csharp
using Ignixa.FhirFakes.Cohort;
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Messiness;
using Ignixa.FhirFakes.Cohort.Model;

// The shipped default model, with a model layer merged over it (RFC 7396, last wins).
EffectiveModel defaults = ModelLoader.LoadDefault();
ModelLayer clean = ModelLoader.ReadLayer("clean", """{ "messiness": { "scale": 0 } }"""u8);
EffectiveModel model = ModelLoader.Load([new ModelLayer("default", defaults.Merged), clean]);

CohortEngine engine = CohortEngine.Create(model, new EngineOptions(Seed: 42));
var writer = new InMemoryResourceWriter();

// A run emits each facility's reference data (Organization, Location, Medication) once, with its first patient.
engine.GenerateReference(engine.FacilityOf(0), writer);
long dropped = engine.GeneratePatient(patientIndex: 0, writer); // resources dropped by the heavy-tail cap

string patients = writer.ToNdjson(ResourceKind.Patient);
Console.WriteLine($"engine v{CohortInfo.EngineVersion}, model {model.Hash}");

foreach (FaultEntry fault in FaultCatalogue.All)
{
    Console.WriteLine($"{fault.Name}: {string.Join(", ", fault.AppliesTo)}");
}
```

Implement `IResourceWriter` to stream resources somewhere else, and pass an `IFaultLedger` (such as `FaultCounter`) to
`GeneratePatient` to record faults.

## Command Reference

| Command | Purpose | Key options |
|---|---|---|
| `run` | Generate a whole run or one shard. | `--seed`, `--patients`, `--out`, `--shard`, `--range`, `--plan`, `--compress`, `--ledger`, `--ledger-cap`, `--force`, `--url-prefix`, `--parallelism`, `--part-size`, `--max-patients`, `--max-bytes`, model flags, `--overlay` |
| `plan` | Estimate size, shards and compute; write `plan.json`. | `--patients` or `--target-size`, `--size-basis`, `--compression-ratio`, `--shard-size`, `--part-size`, `--cores` or `--deadline`, `--mbps-per-core`, `--calibration-patients`, `--seed`, `--out`, model flags, `--overlay` |
| `model show` | Print the effective model and its hash. | `--as-layer`, model flags, `--overlay` |
| `model validate` | Validate a model and every overlay combination. | model flags, `--overlay` |
| `model diff` | List changed JSON paths against `--base`. | `--base`, model flags |
| `learn` | Learn a model layer from an NDJSON corpus: a directory, a `.zip`, or a `.ndjson` / `.ndjson.gz` file. | `--input`, `--kinds`, `--out`, `--min-patients-per-cell`, `--max-duplicate-index` |
| `verify` | Check a sample against a model. | `--sample`, `--kinds`, `--report`, `--allow-unmeasured`, model flags |
| `explain` | Recompute one resource's faults. | `--run`, `--id`, `--plan`, model flags, `--overlay` |
| `manifest merge` | Check a sharded run's parts, write its `import-manifest.json` (split above 50,000 parts) and print its totals. | `--run`, `--url-prefix` |

Model flags are `--model`, `--set`, `--density`, `--fidelity` and `--messiness`. Run any command with `--help` for full
details.

## Data Provenance

The default model's headline aggregates (per-kind volumes and sizes, chain shares, and a few fault and quirk presence
rates, all rounded to one or two significant figures) and its element shapes (structure only, following FHIR R4 and US
Core) were calibrated against a public, de-identified critical-care research dataset. No record, code, text or finer
statistic from it is included, and every value and presence share within the element shapes is authored, none
measured. Everything finer is independently authored, in one of two ways that
[`default-model.sources.md`](https://github.com/brendankowitz/ignixa-fhir/blob/main/src/Core/Ignixa.FhirFakes.Cohort/Resources/default-model.sources.md)
records row by row: from the specific public reference or stated rationale the row cites, or, where the row says **authored
(illustrative)**, as a plausible value chosen by hand with no reference behind its exact number. Which codes a catalog
holds is authored too, but each code's display is the defining terminology's own text, checked against public
terminology services.

A model learned with `ignixa-cohort learn` carries the terms of the data it was learned from: keep it under those
terms, and do not commit or publish it.

## Related Documentation

- [FHIR Fakes](/docs/core-sdk/fhir-fakes)
- [Package stability](/docs/core-sdk/stability)
- [Server configuration](/docs/server/configuration)
- [ADR 2611: Deterministic cohort generation](https://github.com/brendankowitz/ignixa-fhir/blob/main/docs/features/fhir-faker/adr-2611-deterministic-cohort-generation.md)
