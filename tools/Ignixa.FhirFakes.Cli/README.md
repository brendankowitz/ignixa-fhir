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
- `--resolved-references` - Creates a batch bundle instead of references (for scenario and population commands)
- `--ndjson` - Write ndjson files instead of bundles (implies --resolved-references, only available for population command)
- `--firstname <name>` - Set patient first name
- `--surname <name>` - Set patient surname
- `--from <city>` - Generate from a specific city
- `--count <number>` - Number of resources/patients to generate
- `--param <name=value>` - Override a scenario parameter, repeatable (`scenario` command only)
- `--density <minimal|realistic|maximum>` - Control how many optional elements are populated (`resource` command; default `minimal`)
- `--theme <domain|none>` - Clinical theme for coherent code selection, e.g. `cardiology`, `orthopedic-surgery`, or `none` to disable (`resource` command)
- `--seed <number>` - Seed for reproducible generation. `scenario`, `population` and `workflow` default to `0`, so their output is reproducible out of the box; `resource` output is new on every run unless a seed is given
- `--reference-time <iso-8601>` - Instant that generated timestamps (`meta.lastUpdated`, ages, scenario start dates) are computed from; default `2025-01-01T00:00:00Z` (all generating commands)
- `--edge-cases [selectors]` - Apply edge-case/fuzz mutations, optionally scoped to families or categories (`resource` command)
- `--validate` - Validate generated resources against the FHIR schema

**Exit codes** (scripting/CI): `0` success, `1` runtime error (generation/I/O failure), `2` usage error (invalid arguments, unknown scenario/state/selector/theme/density value).

## Reproducibility

`scenario`, `population` and `workflow` are pure functions of their arguments: with the same tool version, the same `--seed`, `--reference-time` and other options produce byte-identical files, including resource ids and `meta.lastUpdated`. Pass different seeds to generate different data.

## Output

Files are written to the `--out` folder. For example, `ignixa-fakes r4 population --from Massachusetts --count 50 --ndjson --out ./output` writes `r4-population-Massachusetts-Patient-50-seed0.ndjson` and one file for each other resource type; a city in `--from` is named by its state.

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
