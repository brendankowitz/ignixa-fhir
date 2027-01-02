---
name: patch-list-operations
description: Checks that a FHIRPath Patch that adds, inserts, deletes, replaces or moves items of an ordinary list (Patient.telecom, Patient.name.given) saves exactly the list the FHIR specification gives, each operation working on the result of the one before, by sending every short sequence to the real PatchResourceHandler. Use when changing FhirPatchEngine, FhirPatchParametersParser, FhirPatchOperationResolver, the Add/Insert/Delete/Replace/Move operation executors, or DeleteProperty, InsertIntoArray, ReplaceArrayElement and AppendToArray in JsonNodeMutator, or when a PATCH changes the wrong list item, is refused unexpectedly, or puts an extension on another value.
---

# FHIRPath Patch on lists

**Property.** For every start list and sequence of operations in the bound, the PATCH saves the list that results from
applying the operations in order, each to the result of the one before, or refuses and saves nothing when the
specification says it is an error.

**Harm.** A client that patches one phone number or given name changes, keeps or loses a different one, with a success
answer.

There is no model: the code under test is the product. No verifier runs on C#, so the patches are generated exhaustively
within the bound. `verifier/Server.cs` builds the real `PatchResourceHandler` as `RegisterPatchServices` does, and passes
its save through the real `ValidationBehavior` at the default depth, `Spec`. The repository, the mediator and the final
write are stand-ins. The expected lists come from `verifier/Oracle.cs`, written from the specification without Ignixa code.

## Run it

From the repository root, on Windows or Linux, with the .NET SDK from `global.json` (see `../SkillHost/README.md`):

```shell
dotnet run .github/skills/patch-list-operations/run.cs
```

It needs only the .NET SDK and takes under a minute at the sync commit, about three minutes when nothing is wrong.
`run.cs --probe` prints single operations and the exact JSON that is saved.

| Exit | Meaning |
|---|---|
| 0 | No violation. |
| 1 | Exactly what `known-findings.txt` holds. This is the expected result at the sync commit. |
| 3 | A `NEW` line, or a `GONE` one. A changed count shows as both. |
| 2 | Something did not run, so there is no answer. |

A sequence is made longer only while the product and the oracle agree. Fixing a finding therefore opens more sequences
and changes the totals and other counts. Check each `NEW` line, then run `run.cs --accept`.

## What it finds at the sync commit

Each was observed on the product. `B+eB` is a given name with an extension, stored in `_given`.

| Finding | Smallest example | Product | Specification | Cause |
|---|---|---|---|---|
| Delete leaves the value | given `[A, B+eB]`, delete `[1]` | Success, saves `[A, B]` | `[A]` | For a primitive with an extension the match is its `_given` entry, so `DeleteProperty` removes only that. |
| Extension goes to another value | given `[A, B+eB]`, insert X at 0; given `[A, B+eB, C]`, delete `[0]` | Success, saves `[X, A+eB, B]`; `[B, C+eB]` | `[X, A, B+eB]`; `[B+eB, C]` | `InsertIntoArray` and `DeleteProperty` change `given` and not `_given`. |
| Replace of such a value is refused | given `[A, B+eB]`, replace `[1]` with X | Refused, `structure-1` | `[A, X]` | `ReplaceArrayElement` writes the new value into `_given`. |
| FHIR `move` is refused | telecom `[A, B]`, path, source 1, destination 0 | Refused, "'source' is required" | `[B, A]` | `FhirPatchParametersParser` reads `source` and `destination` only from `valueString`; FHIR has `valueInteger`. |
| Last item cannot be deleted | telecom `[A]`, delete `[0]` | Refused, `ele-1` | No telecom | `DeleteProperty` leaves `[]`, which validation refuses. Deleting it and then adding one works. |
| Delete of an absent item is refused | telecom `[]`, delete `[0]` | Refused, "did not match" | Unchanged | `DeleteProperty` uses `EvaluateSingle`. |
| Path move from `[0]` to its own list is refused | source `Patient.telecom[0]`, destination `Patient.telecom` | Refused, "non-array property" | Not FHIR: moves to the end, as from any other index | `MoveOperationExecutor` deletes, then adds against the cached elements, where the first match is the deleted one. |
| Path move ignores the destination index | telecom `[A, B]`, `telecom[1]` to `telecom[0]` | Success, saves `[A, B]` | Not FHIR: `[B, A]`, or refuse | The add always appends. |

In `known-findings.txt`, the extension findings also show in the `MovePathToIndex` and `MovePathToList` lines for given.

What is right: apart from these, every add, insert, delete and replace on telecom, alone or after others, gave the
specified list, and every refused patch saved nothing.

## What the bound covers

- Start lists of 0 to 3 different items, and 1 to 3 operations in one PATCH.
- At each step, on a list of n items: add with `name`; insert at 0 to n+1; delete, replace and path move to the list from
  0 to n; both forms of move from and to 0 to n. Each new value is different.
- R4 `Patient.telecom` (objects), R4 `Patient.name[0].given` (strings, where B has an extension if present), R5
  `Patient.telecom`. That is 85,100 patches each when nothing is wrong. At the sync commit the findings cut this to
  22,128, 7,316 and 22,128.
- The whole saved Patient is compared, so a stray property or a damaged item is a violation.

## Where the specification leaves room

The rules are from https://hl7.org/fhir/R4/fhirpatch.html; R5 has the same text. `Oracle.cs` quotes them.
`SelfTest.cs` first checks the oracle against 12 published list cases in
`test/Ignixa.FhirPath.Tests/TestData/fhir-test-cases/r4/patch/fhir-patch-tests.xml`. No repository test names that file.

- **Move.** The text does not say whether the destination counts before or after the removal. "Reorder List #4" (0 to 3
  of four gives 2, 3, 4, 1) shows that it is the index afterwards.
- **Insert at 0 into an absent list.** Inserting and refusing are both accepted.
- **Replace of a value with an extension.** Dropping and keeping the old extension are both accepted.
- **Moves with paths as source and destination.** This form is Ignixa's own. `MoveOperationExecutorTests` moves to a list
  path and expects an append. For an indexed destination the check accepts that index or a refusal; what it should mean is
  a decision for the maintainers.

## Read a violation

A line gives the last operation's kind, what went wrong, the count, and the shortest patch. All operations before the
last one were right. Apply them to the list by hand with the rules above.

- If your list is the expected one, the product is wrong. Report it; do not change the oracle.
- If your list is the product's, `Oracle.cs` is wrong. Correct the rule and quote the sentence.
- If the product's constructors changed, compare `Server.cs` with `RegisterPatchServices` in
  `src/Application/Ignixa.Api/Registrations/ApplicationServicesRegistration.cs`.

## Prove it can fail

`mutate.cs` works on a scratch copy, never on the checkout, and takes about 7 minutes. Pass names to run only some.

| Patch | Change | Result |
|---|---|---|
| `insert-one-late` | Insert uses index + 1 | Caught: `[A]`, insert X at 0 gives `[A, X]` |
| `insert-past-end-appends` | An index past the end appends | Caught: `[]`, insert X at 1 gives `[X]` |
| `delete-last-element` | Delete removes the last item | Caught: `[A, B]`, delete `[0]` gives `[A]` |
| `replace-keeps-old` | Replace inserts and keeps the old item | Caught: `[A]` gives `[X, A]` |
| `reverse-operations` | Operations run in reverse | Caught: add X, add Y gives `[Y, X]` |
| `keep-cached-views` | `FhirPatchEngine` does not call `InvalidateCaches` between operations | Caught by a three-step sequence: replace `[0]`, delete `[0]`, add |
| `diagnostics/resolve-all-findings` | Removes the causes above | Passes, exit 0, all 85,100 patches right on each list |

The last one shows that those causes are the only ones in the bound, and that the check can pass. It is a diagnostic, not
a reviewed fix.

## Keep it in step

Sync commit: `c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0`.

| Covered code | What the check relies on |
|---|---|
| `src/Application/Ignixa.Application/Features/Patch/` | `PatchResourceHandler.HandleAsync`, `FhirPatchParametersParser`, `FhirPatchValidator`, `FhirPatchOperationResolver`, `FhirPatchEngine.ApplyPatchAsync`, all five executors |
| `src/Core/Ignixa.FhirMappingLanguage/Mutator/JsonNodeMutator.cs` | `Evaluate`, `EvaluateSingle`, `DeleteProperty`, `InsertIntoArray`, `ReplaceArrayElement`, `AppendToArray`, `GetParentAndProperty` |
| `src/Application/Ignixa.Application/Infrastructure/Behaviors/ValidationBehavior.cs` | Refuses an invalid result before the write |

```shell
git diff c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0 -- src/Application/Ignixa.Application/Features/Patch src/Core/Ignixa.FhirMappingLanguage/Mutator/JsonNodeMutator.cs src/Application/Ignixa.Application/Infrastructure/Behaviors/ValidationBehavior.cs
```

If a change is intended, update `Oracle.cs` from the specification text, then `Bound.cs` if there is a new operation or
form, then rerun `run.cs` and `mutate.cs`. A patch that no longer applies makes `mutate.cs` exit 2: remake it against the
new code. Move the sync commit forward only after you confirm that this file describes the code there.

## Not covered

- HTTP, other mediator behaviors, the storage layer, `If-Match` and concurrent writers. "Saved" means the resource that
  passed validation and reached the write.
- Conditional PATCH, PATCH inside a bundle, and JSON Patch.
- Protected elements (`id`, `meta`), and moves between two different lists.
- Filtered paths such as `telecom.where(...)`, values given as nested parts, `add` without `name`, equal items in one
  list, lists longer than 6, and other elements, versions and validation depths.
