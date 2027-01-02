---
name: profile-slice-validation
description: Checks that validating a resource against a FHIR profile that slices an array (value and exists discriminators; open, closed, openAtEnd, ordered; slice min and max) reports exactly the broken slicing rules, by running the real PackageBackedValidator on every slicing and array in a bound. Use when changing SlicingCheck, StructureDefinitionTypeAdapter (ExtractSlicing, BuildSliceMatch, ResolveExpectedValue), ElementMerger.InsertNewElement, SnapshotGenerator or ProfileLayeredSchemaProvider, or when a profile accepts items it should reject, rejects a valid resource with slicing-unmatched or a slice cardinality error, or reports slicing-deferred unexpectedly.
---

# Profile slice validation

**Property.** For every slicing of `Patient.telecom` and every array in the bound, `PackageBackedValidator` at `Full`
depth reports exactly the R4 slicing rules that the array breaks: too few or too many items in a slice, an item that no
slice allows, and items out of order.

**Harm.** A wrong answer rejects a valid resource, or accepts one that breaks the profile it claims to follow.

`run.cs` loads each profile with `PackageBackedValidator` and validates real JSON. There is no model of the product: no
verifier runs on C#, so the inputs are generated exhaustively within the bound. The expected rules come from
`verifier/Oracle.cs`, which works on its own small records and uses no JSON, FHIRPath or Ignixa code.

## Run it

From the repository root, on Windows or Linux, with the .NET SDK from `global.json` (see `../SkillHost/README.md`):

```shell
dotnet run .github/skills/profile-slice-validation/run.cs      # arrays of up to 3 items, 4 to 7 minutes on 16 cores
dotnet run .github/skills/profile-slice-validation/run.cs 2    # up to 2, about a minute
```

It needs only the .NET 10 SDK.

| Exit | Meaning |
|---|---|
| 0 | No violation. |
| 1 | Exactly the violations in `known-findings.txt`. This is the expected result at the sync commit. |
| 3 | A `NEW` violation, or a known one whose count `CHANGED`. |
| 2 | Something did not run, so there is no answer. |

A `GONE` line means a known finding no longer happens. If you fixed it on purpose, delete its lines from
`known-findings.txt`. Fixing one finding also changes the counts of the other, because some cases show both.

## What it finds at the sync commit

Two causes account for all 726,032 violations: with both removed, all 1,657,040 checks pass. In 186,574 of them the
verdict itself is wrong: 85,862 valid arrays are rejected and 100,712 invalid ones accepted. In the rest the verdict is
right, but the reported rules are wrong or the slicing is deferred.

### `absence-slice-takes-items-with-the-element`

With an `exists` discriminator, a slice whose element has `max: 0` should take the items without that element. The
product gives it the items that have the element.

Profile: `telecom` is sliced by `exists:period`, closed, with one slice `without-period` 0..* whose `period` is 0..0.

| `telecom` | R4 | Product |
|---|---|---|
| `[{"system": "phone"}]` | valid | Error `slicing-unmatched` |
| `[{"system": "phone", "period": {...}}]` | not allowed | valid |

Cause: `StructureDefinitionTypeAdapter.ResolveExpectedValue` returns null for `Exists`, so whether the slice requires or
forbids the element is lost. `SlicingCheck.DiscriminatorMatches` then tests `targets.Count > 0` for every slice. It
happens with a correct shipped snapshot too. `docs/features/validation/investigations/slicing-discriminators.md` lists
`exists` as implemented, so this is a defect, not a missing feature.

### `differential-second-slice-loses-its-children`

When a profile ships only a differential, the constraints on the children of its second slice are put under the first.

Profile, differential only: `telecom` is sliced by `value:system`, closed, with slices `phone` 0..1 and `email` 0..1,
each with a fixed `system`.

1. The generated snapshot has `telecom:email.system` under `telecom:phone`, not under `telecom:email`.
2. `email` then has no fixed value, so the whole slicing is reported as `slicing-deferred` (Information).
3. Two phones, or an item with `system: url`, are accepted.

With `value:system` and `exists:period` together the slicing is not deferred. The second slice then takes nothing, so
valid resources are rejected as well.

Cause: `ElementMerger.InsertNewElement` chooses the position by `path`, which both slices share, not by the slice in the
element id. A profile that ships its own snapshot is not affected.

## What the bound covers

- **4,200 slicings.** The discriminators are `value:system` (slices `phone`, `email`), `exists:period` (slices with and
  without), or both (four slices). There are 1 or 2 different slices in either order. Each is 0..*, 1..*, 0..0, 0..1,
  1..1, 0..2 or 2..2. The rules are open or closed, each ordered and not, and openAtEnd ordered.
- **8,400 profiles**: each slicing with its own correct snapshot (`Snapshot`), and with only a differential
  (`Differential`).
- **Arrays** of 0 to 3 items: phone, email or url, with and without a period. Only what the slicing looks at varies.
- **1,657,040 checks**, 334,496 of them on valid arrays. With `run.cs 2`: 287,280 and 68,708.

## Where the rules come from

"Slicing" and "Discriminator" in https://hl7.org/fhir/R4/profiling.html, and the `resource-slicing-rules` and
`discriminator-type` value sets.

- R4 allows openAtEnd only with ordered slices, so the unordered combination is left out.
- R4 does not spell out how an `exists` slice says "absent". The check uses `min` 1 for present and `max` 0 for absent,
  as the HL7 Java validator does (`InstanceValidator`, `exists()` and `exists().not()`).

`reference.cs` guards against a wrong oracle. It compares valid or invalid with Firely's validator 3.7.0, with no Ignixa
code, on the differential profiles and arrays of up to 2 items. All 106,400 checks compared agree. It leaves out 37,240
where an item without a period could enter a slice that requires one: Firely 3.7.0 accepts it there, and its authors
fixed that after the release (commit `1635547d` of FirelyTeam/firely-validator-api). Slices that forbid the period, the
subject of the first finding, are compared. It downloads Firely's packages from NuGet and takes 10 minutes or more.

## Read a violation

Each one gives the form, the slicing, the array, the rules the product reported and the expected ones. `[phone+period]`
is one item with a period. Work it out by hand: put each item in the slice it fits, then count, then check the leftover
items and the order.

- If the hand result is the expected one, the product is wrong. Report it; do not change the oracle.
- If it is the product's, `Oracle.cs` is wrong. Correct it, quote the sentence, and run `reference.cs`.
- `Finding.cs` matches a known finding only on its exact wrong answer. Anything else is `NEW`, named `new`. A case that
  either cause explains counts for the differential one, so the counts divide the violations; they do not measure each
  defect alone.
- A new defect can combine with a known one, so the example shown for `new` may contain both. To see the new one alone,
  apply `diagnostics/resolve-all-findings.patch` in a scratch copy first.

## Prove it can fail

`mutate.cs` works on a scratch copy, never on the checkout, and takes about 15 minutes. Pass names to run only some.

| Patch | Change | New violations |
|---|---|---|
| `closed-allows-other-items` | A closed slicing allows an only item that fits no slice | Caught: 10,228 |
| `open-at-end-allows-items-anywhere` | openAtEnd allows another item just before the last matched one | Caught: 5,556 |
| `max-allows-one-more` | A slice may have one item more than its max | Caught: 13,812 |
| `min-ignored-when-empty` | min is not checked on an empty array | Caught: 5,190 |
| `any-discriminator-is-enough` | An item fits when one discriminator matches, not all | Caught: 124,848 |
| `ordered-not-read` | `ordered` is not read from the profile | Caught: 1,238 |
| `other-item-resets-order` | An item outside every slice resets the order; needs 3 items | Caught: 4,486 |
| `diagnostics/resolve-all-findings` | Removes the two causes above | Passes, exit 0 |

The last one shows that the two causes are the only ones in the bound. It is a diagnostic, not a reviewed fix.

## Keep it in step

Sync commit: `c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0`.

| Covered code in `src/Core` | What the check relies on |
|---|---|
| `Ignixa.Validation/Checks/SlicingCheck.cs` | `Validate`, `AssignSlices`, `ReportUnmatched`, `AccountCardinality`, `SliceMatches`, `DiscriminatorMatches`, `ComputeDeferred` |
| `Ignixa.PackageManagement/Infrastructure/StructureDefinitionTypeAdapter.cs` | `ExtractSlicing`, `ExtractSlices`, `BuildSliceMatch`, `ResolveExpectedValue` |
| `Ignixa.PackageManagement/Infrastructure/Snapshot/` | `SnapshotGenerator`, `ElementMerger.InsertNewElement` |
| `Ignixa.PackageManagement/Infrastructure/ProfileLayeredSchemaProvider.cs` | Loading a profile, with or without a snapshot |
| `Ignixa.PackageManagement/Validation/PackageBackedValidator.cs` | The entry point |

```shell
git diff c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0 -- src/Core/Ignixa.Validation src/Core/Ignixa.PackageManagement
```

If a change is intended, update `Oracle.cs` from the specification, then rerun `run.cs`, `reference.cs` and `mutate.cs`.
A patch that no longer applies makes `mutate.cs` exit 2: remake it against the new code. Move the sync commit forward
only after you confirm that this file describes the code there.

## Not covered

- The server. `PackageBackedValidator` is the library entry point; nothing in `src/Application` uses it.
- `profile` discriminators, and slices with no fixed or pattern value to compare. The product defers these on purpose,
  with an Information issue. Depths below `Full` do not check slicing.
- `type` and `pattern` discriminators, paths longer than one step, extensions, reslicing, `@default`, slices inherited
  from another profile, and other constraints on a slice's children.
- More than 2 slices, more than 3 items, arrays other than `Patient.telecom`, and FHIR versions other than R4.
