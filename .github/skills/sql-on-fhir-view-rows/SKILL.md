---
name: sql-on-fhir-view-rows
description: Checks that a SQL on FHIR ViewDefinition gives exactly the right rows, none lost, repeated or missing a column, for every combination of nested select, forEach, forEachOrNull, repeat, unionAll and %rowIndex in a bound, by running the real SqlOnFhirEvaluator. Use when changing SqlOnFhirEvaluationVisitor (MergeSelectGroup, EvaluateSelect, ProcessNestedSelects, ProcessUnionAll, EvaluateBatch), ViewDefinitionExpressionParser (ParseSelectGroups, ParseNestedSelectGroups, ValidateUnionAllColumns, GetEffectiveColumns), or when a view, a Parquet or CSV export has missing, extra or duplicated rows or columns.
---

# SQL on FHIR view rows

**Property.** For every view and resource in the bound, `SqlOnFhirEvaluator` returns exactly the rows the SQL on FHIR v2
processing algorithm gives: the same rows, the same number of times, with the same columns.

**Harm.** Exports and the CLI write these rows to Parquet, CSV and NDJSON. A lost or repeated row makes every count
downstream wrong, with no error.

`run.cs` runs every view with the real parser and evaluator. There is no model of the product: no verifier runs on C#,
so the inputs are generated exhaustively within the bound. The expected rows come from `verifier/Oracle.cs`, which works
on its own small records and uses no JSON, FHIRPath or Ignixa code.

## Run it

From the repository root, on Windows or Linux, with the .NET SDK from `global.json` (see `../SkillHost/README.md`):

```shell
dotnet run .github/skills/sql-on-fhir-view-rows/run.cs      # up to 4 selects in a view, about 2.5 minutes
dotnet run .github/skills/sql-on-fhir-view-rows/run.cs 3    # up to 3, about 10 seconds; cannot show the second finding
```

It needs only the .NET 10 SDK.

| Exit | Meaning |
|---|---|
| 0 | No violation. |
| 1 | Exactly the violations in `known-findings.txt`. This is the expected result at the sync commit. |
| 3 | A `NEW` violation, or a known one whose count `CHANGED`. |
| 2 | Something did not run, so there is no answer. |

A `GONE` line means a known finding no longer happens. If you fixed it on purpose, delete its lines from
`known-findings.txt`.

## What it finds at the sync commit

Two causes account for all 207,804 violations. Both were also seen with the `ignixa-sqlonfhir` CLI.

### `later-plain-select-drops-nested-selects`

A top-level `select`, not the first, that has nested `select`s but no `forEach`, `forEachOrNull`, `repeat` or `unionAll`
of its own loses its nested selects.

```json
"select": [
  { "column": [{ "name": "id", "path": "id" }] },
  { "select": [{ "forEach": "name", "column": [{ "name": "family", "path": "family" }] }] }
]
```

1. Patient `p0` has no name, and `p2` has the names Alpha and Beta.
2. The specification gives two rows: `p2, Alpha` and `p2, Beta`.
3. The product gives two rows: `p0` and `p2`, without a `family` column. `p0` is extra, and one row of `p2` is lost.
4. Swapping the two top-level selects gives the right rows.

Cause: the shortcut at the top of `SqlOnFhirEvaluationVisitor.MergeSelectGroup` evaluates only `select.Columns` and does
not check `select.NestedSelect`. `SqlOnFhirSchemaVisitor` still reports the `family` column. The bound has 4,536 such
views; in 43,558 of the 83,388 wrong answers the number of rows is wrong too.

### `union-branch-with-nested-columns-rejected`

A valid `unionAll` fails when its branches have the same columns, but one has them in a nested `select`.

```json
"unionAll": [
  { "column": [{ "name": "id", "path": "id" }] },
  { "select": [{ "column": [{ "name": "id", "path": "id" }] }] }
]
```

The product throws "All SELECT expressions in unionAll must have the same columns in the same order". No rows are wrong,
but the view cannot run.

Cause: `ViewDefinitionExpressionParser.GetEffectiveColumns` ignores `NestedSelect`, and ignores a select's own columns
when it has a `unionAll`. The bound has 5,184 such views.

## What the bound covers

- **277,746 views**: every valid view with 1 to 4 selection structures. Each is a top-level select, a nested `select` or
  a `unionAll` branch, in every arrangement. Each iterates over nothing, `forEach` or `forEachOrNull` on `item` or
  `code`, or `repeat: ["item"]`. Each has the two columns `id` and `%rowIndex`, or no columns if it has children.
- **23 resources**: every R4 Questionnaire with 0 to 3 items and codes in total, at any depth. All ids are distinct, so
  a row shows which elements it came from.
- **6,665,904 checks**: every view on each resource alone, and on all 23 in one `EvaluateBatch` call.

Rows are compared as a multiset, and columns by name. The specification does not guarantee row order.

## Where the specification leaves room

The rules are from "Processing Algorithm" in FHIR/sql-on-fhir-v2
`input/pagecontent/StructureDefinition-ViewDefinition-notes.md` at commit `13a5071687602fcf606c7f3a83b7586ffed4ff49`.
The text disagrees with the reference runner or itself in two places. The check follows the conformance fixtures in
`test/Ignixa.SqlOnFhir.Tests/sql-on-fhir-tests` (`59953a4ff8d0bcceac368232ac8ae7454c53d5c8`), and so does the product.
Neither place is a product defect.

- **`forEachOrNull` on an empty collection, with children.** Step 3 says one row with every column null. The fixtures and
  the reference runner run the select once on an absent element, so a `unionAll` of two branches gives two rows, and a
  nested `forEach` gives none. The two readings differ in 1,193,094 of the checks. See "forEachOrNull & unionAll on the
  same level" in `foreach.json`.
- **`%rowIndex` in a select that does not iterate.** Step 2 sets it to 0. The "Behaviour" section says a `unionAll`
  branch inherits it, and `row_index.json` requires that. The check inherits it in nested selects too.

`reference.cs` guards against a wrong oracle. It compares `Oracle.cs` with the `index.js` of the sql-on-fhir.js reference
runner, on all 277,746 views and the 8 resources with at most 2 elements. All 2,221,968 checks agree. It takes about a
minute and needs Node.js and `git submodule update --init test/Ignixa.SqlOnFhir.Tests/sql-on-fhir-tests`. Its stand-ins
for FHIRPath and schema validation are in `reference/`.

## Read a violation

Each one gives the view, the resource, the product's rows and the expected rows. `i2=q1-0.c0` is the `id` column of the
third column pair, and `r2` is its `%rowIndex`. Work out the rows by hand first: columns, nested selects and the
`unionAll` rows are multiplied together, and branches are added.

- If the hand result is the expected rows, the product is wrong. Report it; do not change the oracle.
- If it is the product's rows, `Oracle.cs` is wrong. Correct it, quote the sentence, and run `reference.cs`.
- `Finding.cs` matches a known finding only on its exact wrong rows or its error message. Anything else is `NEW`, named
  `single` (one resource) or `batch` (all in one call).

## Prove it can fail

`mutate.cs` works on a scratch copy, never on the checkout, and takes about 3 minutes. Pass names to run only some.

| Patch | Change | Result |
|---|---|---|
| `for-each-or-null-drops-empty` | `forEachOrNull` gives no row for an empty collection | Caught: 0 rows, not 1 |
| `union-removes-duplicates` | `unionAll` drops equal rows | Caught: 1 row, not 2 |
| `empty-nested-select-keeps-parent` | An empty nested select keeps the parent row | Caught: 1 row, not 0 |
| `batch-union-replaces-first-select` | `EvaluateBatchWithUnionAllOrdering` replaces select 0, not the `unionAll` | Caught: columns of select 0 missing |
| `union-uses-outer-row-index` | `unionAll` inside `forEach` gets the outer `%rowIndex` | Caught: second item has index 0, not 1 |
| `diagnostics/resolve-all-findings` | Removes the two causes above | Passes, exit 0 |

The last one shows that the two causes are the only ones in the bound. It is a diagnostic, not a reviewed fix.

## Keep it in step

Sync commit: `c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0`.

| Covered code in `src/Core/Ignixa.SqlOnFhir` | What the check relies on |
|---|---|
| `Evaluation/SqlOnFhirEvaluationVisitor.cs` | `EvaluateBatch`, `IsBatchOrderedUnionAllSelect`, `EvaluateBatchWithUnionAllOrdering`, `EvaluateViewDefinition`, `MergeSelectGroup`, `EvaluateSelect`, `ProcessNestedSelects`, `ProcessUnionAll`, `RecursivelyCollectItems` |
| `Evaluation/SqlOnFhirEvaluator.cs` | `Evaluate`, `EvaluateBatch` |
| `Parsing/ViewDefinitionExpressionParser.cs` | `ParseSelectGroups`, `ParseNestedSelectGroups`, `ValidateUnionAllColumns`, `GetEffectiveColumns` |

```shell
git diff c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0 -- src/Core/Ignixa.SqlOnFhir
```

If a change is intended, update `Oracle.cs` from the specification and the fixtures, then `Bound.cs` if a new clause
exists, then rerun `run.cs`, `reference.cs` and `mutate.cs`. A patch that no longer applies makes `mutate.cs` exit 2:
remake it against the new code. Move the sync commit forward only after you confirm that this file describes the code
there.

## Not covered

- Invalid views. One gap was seen by hand, not checked here: a `unionAll` whose branches have different own columns
  before an inner `unionAll` is accepted, because `GetEffectiveColumns` ignores those columns.
- `where`, constants, `collection`, column types, `repeat` with several paths, and `forEach` paths longer than one step.
- Column order, `SqlOnFhirSchemaEvaluator`, the CSV, NDJSON and Parquet writers, and the export pipeline.
- Views with more than 4 selection structures, larger resources, and FHIR versions other than R4.
