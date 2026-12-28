# FHIR Fakes CLI

A command-line tool for generating and modeling FHIR test data.

## Installation

Install as a .NET global tool:

```bash
dotnet tool install --global Ignixa.FhirFakes.Cli
```

Or install locally in a project:

```bash
dotnet tool install Ignixa.FhirFakes.Cli
```

## Getting Help

Use the built-in help command to discover available options:

```bash
# General help
ignixa-fakes help

# List all available scenarios
ignixa-fakes help scenarios

# List all available observation states
ignixa-fakes help states

# List all available cities
ignixa-fakes help cities

# Show supported FHIR versions
ignixa-fakes help versions

# Command-specific help
ignixa-fakes r4 resource --help
ignixa-fakes r4 scenario --help
ignixa-fakes r4 population --help
```

## Usage

All commands start with a FHIR version and require an output folder:

```bash
ignixa-fakes <version> <command> --out <folder> [options]
```

Available FHIR versions: `stu3`, `r4`, `r4b`, `r5`, `r6`

### Generate Single Resources

Generate a Patient resource with specific attributes:

```bash
ignixa-fakes r4 resource Patient --out ./output --firstname Bob --surname Smith --from Seattle
```

Generate an Observation using a predefined state:

```bash
ignixa-fakes r4 resource Observation BloodGlucose --out ./output
```

### Generate Predefined Scenarios

Generate a complete patient scenario with related resources:

```bash
ignixa-fakes r4 scenario DiabeticPatient --out ./output --resolved-references

# Override a scenario parameter (repeatable)
ignixa-fakes r4 scenario DiabeticPatient --out ./output --param age=60 --param severity=3
```

Available scenarios include:
- `DiabeticPatient` - Type 2 diabetes with medication escalation
- `WellnessVisit` - Routine wellness visit with observations
- `UrinaryTractInfection` - UTI diagnosis and treatment
- `AsthmaticChild` - Pediatric asthma management
- And many more...

Run `ignixa-fakes help scenarios` for the full, current list — or discover them programmatically via
`ScenarioCatalog.GetAll()` in the `Ignixa.FhirFakes` library.

### Generate at Maximum Density with a Clinical Theme

Fill in every optional element, keeping sibling coded fields thematically coherent:

```bash
ignixa-fakes r4 resource Procedure --out ./output --density maximum --theme cardiology

# Omit --theme for a random (but still coherent) theme; use --theme none to disable theming
ignixa-fakes r4 resource Procedure --out ./output --density maximum
```

### Generate Populations

Generate multiple patients from a specific location:

```bash
ignixa-fakes r4 population --out ./output --from Seattle --count 100 --resolved-references
```

Generate populations in ndjson format (useful for `$import` operations):

```bash
ignixa-fakes r4 population --out ./output --from Seattle --count 100 --ndjson
```

## Options

- `--out <folder>` - **Required** - Output folder for generated files (will be created if it doesn't exist)
- `--resolved-references` - Write batch bundles with resolved `ResourceType/id` references instead of transaction bundles (`scenario`, `population` and `workflow`)
- `--ndjson` - Write one LF-delimited ndjson file per resource type instead of bundles (implies --resolved-references, only available for population command)
- `--firstname <name>` - Set patient first name (`resource`, minimal Patient or Observation subject)
- `--surname <name>` - Set patient surname (`resource`, minimal Patient or Observation subject)
- `--from <city|state>` - For `population`, the state to generate from, named directly or through a known city; any other value exits with code `2` before anything is written, and the error lists the valid states. For a minimal `resource`, configures the Patient or the Observation's subject: a known city sets the address city, state and postal code and samples that city's demographics, while any other value (including a state name) is written verbatim as the address city
- `--count <number>` - Number of resources/patients to generate
- `--param <name=value>` - Override a scenario or workflow parameter, repeatable (`scenario` and `workflow`)
- `--density <minimal|realistic|maximum>` - Control how many optional elements are populated (`resource` command; default `minimal`). `minimal` supports `Patient` and `Observation <stateName>`; other types need `realistic` or `maximum`
- `--theme <domain|none>` - Clinical theme for coherent code selection, e.g. `cardiology`, `orthopedic-surgery`, or `none` to disable (`resource` command)
- `--seed <number>` - Seed for reproducible generation. `scenario`, `population` and `workflow` default to `0`, so their output is reproducible out of the box; `resource` output is new on every run unless a seed is given
- `--reference-time <iso-8601>` - Instant that generated timestamps (`meta.lastUpdated`, ages, scenario start dates) are computed from; default `2025-01-01T00:00:00Z` (all generating commands)
- `--edge-cases [selectors]` - Apply edge-case/fuzz mutations, optionally scoped to families or categories (`resource` command). An unknown selector exits with code `2` before anything is written
- `--validate` - Validate generated resources against the FHIR schema

**Exit codes** (scripting/CI): `0` success, `1` runtime error (generation/I/O failure, `--validate` failing without `--include-invalid`, a validation infrastructure failure even with `--include-invalid`, or an unseeded `resource` run that finds existing output) or a command-line parse error (a missing required option or argument, an unknown option, or a value of the wrong type such as `--seed abc`), `2` usage error (an invalid `--reference-time` or `--param` value, unknown scenario/state/selector/theme/density value, unknown `population --from` location, unsupported resource type, including an unknown type with `--density maximum`).

### `resource` and existing files

A seeded `resource` run replaces the resource at its path and replaces its `.manifest.json`, or removes it when no edge cases apply. Both files are staged before either is published, but publishing the pair is not atomic: do not run seeded runs against the same path concurrently. An unseeded run never replaces an existing resource or manifest; it exits with code `1` if either exists, and if another run's manifest appears while it writes, it keeps that manifest and exits with code `1`.

## Reproducibility

With the same tool version, a fixed `--reference-time` (the default is fixed), and the same `--seed` and other options, `scenario`, `population` and `workflow` produce byte-identical files, including resource ids and `meta.lastUpdated`; for `workflow` this holds for the built-in packs and custom packs that draw only from the options they are given. Pass different seeds to generate different data.

## Output

Files are written to the `--out` folder. For example, `ignixa-fakes r4 population --from Massachusetts --count 50 --ndjson --out ./output` writes `r4-population-Massachusetts-Patient-50-seed0.ndjson` and one file for each other resource type; a city in `--from` is named by its state. `workflow` writes a bundle plus a separate workflow manifest; `scenario` writes only the bundle.

The [FHIR Fakes documentation](https://brendankowitz.github.io/ignixa-fhir/docs/core-sdk/fhir-fakes#cli-tool) is the reference for every command's output file names, overwrite rules and the [reproducibility contract](https://brendankowitz.github.io/ignixa-fhir/docs/core-sdk/fhir-fakes#deterministic--reproducible-generation).

## Examples

```bash
# Generate a single patient from R4
ignixa-fakes r4 resource Patient --out ./output --firstname Alice --surname Johnson

# Generate a diabetic patient scenario using R4
ignixa-fakes r4 scenario DiabeticPatient --out ./output --resolved-references

# Generate 50 patients from Boston using R4 as bundles
ignixa-fakes r4 population --out ./output --from Boston --count 50 --resolved-references

# Generate 50 patients from Boston using R4 as ndjson files (for $import)
ignixa-fakes r4 population --out ./output --from Boston --count 50 --ndjson

# Generate a blood glucose observation using R4
ignixa-fakes r4 resource Observation BloodGlucose --out ./output
```

## FHIR Versions

Supported FHIR versions:
- **stu3** - FHIR STU3 (v3.0.2)
- **r4** - FHIR R4 (v4.0.1)
- **r4b** - FHIR R4B (v4.3.0)
- **r5** - FHIR R5 (v5.0.0)
- **r6** - FHIR R6 (v6.0.0)

## More Information

Visit the [Ignixa FHIR repository](https://github.com/brendankowitz/ignixa-fhir) for more information.
