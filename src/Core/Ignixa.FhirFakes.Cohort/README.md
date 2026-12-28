# Ignixa.FhirFakes.Cohort

Ignixa.FhirFakes.Cohort generates deterministic synthetic FHIR R4 `acute-care` cohorts. It builds on Ignixa.FhirFakes (which builds individual resources), taking its deterministic primitives, US Core terminology and data-quality fault vocabulary, and adds a byte-level engine for scale: the same engine version, model, seed and options always produce the same NDJSON bytes, on any machine and in any shard layout. The library is pure (no file, network or blob I/O); the `ignixa-cohort` CLI (`Ignixa.FhirFakes.Cohort.Cli`) drives runs and writes output.

> **Alpha:** this package is experimental. Its API, model format and generated output may change between releases without notice.

## Installation

```bash
dotnet add package Ignixa.FhirFakes.Cohort --prerelease
dotnet tool install --global Ignixa.FhirFakes.Cohort.Cli --prerelease
```

## Quick Start

```bash
# 100 patients (about 0.9 GB of NDJSON) plus an import-manifest.json for $import, whose URLs
# --url-prefix points at the server's storage
ignixa-cohort run --seed 42 --patients 100 --out ./out
```

```csharp
using Ignixa.FhirFakes.Cohort.Engine;
using Ignixa.FhirFakes.Cohort.Model;

EffectiveModel model = ModelLoader.LoadDefault();
CohortEngine engine = CohortEngine.Create(model, new EngineOptions(Seed: 42));
var writer = new InMemoryResourceWriter();
engine.GenerateReference(engine.FacilityOf(0), writer);
engine.GeneratePatient(patientIndex: 0, writer);
string patients = writer.ToNdjson(ResourceKind.Patient);
```

## Documentation

The [FHIR Fakes Cohorts](https://brendankowitz.github.io/ignixa-fhir/docs/core-sdk/fhir-fakes-cohorts) page covers the cohort
model and its layers, the `--set`, `--density`, `--fidelity`, `--messiness` and `--overlay` dials, recipes, the fault
catalogue and systematic quirks, `learn` and `verify` with your own corpus, the determinism guarantees, and scale operations
(`plan`, sharded runs, manifests, `$import` and a Kubernetes Indexed Job sample).

Output changes are tracked by engine version in [ENGINE-VERSIONS.md](ENGINE-VERSIONS.md). The shipped default model's
sources are listed in [Resources/default-model.sources.md](Resources/default-model.sources.md), and the shipped overlays' in
[Resources/overlays.sources.md](Resources/overlays.sources.md).
