---
name: search-sql-lowering
description: Checks that the SQL Ignixa.Search.Sql emits for :not, :missing, chained (subject:Patient.x) and _has searches returns exactly the right resources, by running every query in a bound over every small reference graph on a real SQL Server. Use when changing StructuralLoweringDispatcher, StructuralContext, ChainLoweringRule, CteGraphBuilder, MissingParameterLoweringRule, Lower, CteEmitter, SearchKeyBinder, or the dbo.Resource, dbo.TokenSearchParam or dbo.ReferenceSearchParam tables, or when a chained or negated search returns wrong results.
---

# Search SQL lowering: negation, :missing and chains

**Property.** For every query and every reference graph in the bound, the SQL returns each current, non-deleted
resource that satisfies the query under FHIR search rules, once, and returns nothing else.

**Harm if it breaks.** A clinical search silently omits a patient's record or returns one that does not match.

## Run it

From the repository root, on Windows or Linux, with the .NET SDK from `global.json` and Docker or WSL containers (see
`../SkillHost/README.md`):

```shell
dotnet run .github/skills/search-sql-lowering/run.cs
```

It starts a throwaway SQL Server container (pinned by digest, bound to 127.0.0.1) and removes it on exit. To use a
server you already have, set `IGNIXA_LOWERING_SQL` to a connection string that may create databases. The run creates
one database with a random name and drops it. Expect about 5 to 10 minutes and 3 GB of memory.

| Exit | Meaning |
|---|---|
| 0 | `PASS`. The property holds for the whole bound. |
| 1 | `FAIL`. At least one query did not compile, was rejected by SQL Server, or returned the wrong rows. Any `UNDECIDED` lines printed too do not change that. |
| other | No answer: build failure, server not reachable, or an `UNDECIDED` query that timed out while no query failed. Never read this as a pass. |

## How it works

This is exhaustive bounded testing of the real code, not a model of it. No verifier runs on C# that emits T-SQL, and
the question is about inputs, not the order of events, so a TLA+ model would only restate the code.

1. Each query string goes through the production `QueryParameterParser`, `SearchOptionsBuilder` with the R4
   definitions, and `SearchSqlCompiler`.
2. The emitted SQL runs unchanged on SQL Server, on tables created from the repository's own DDL.
3. The rows are compared with an oracle that evaluates the graph directly (`Holds` in `verifier/*Criterion.cs`). The
   oracle never looks at the expression tree, the plan or the SQL.

All graphs sit in one database as separate islands, so a query that leaks from one graph to another also fails.

## Bounds

**Graphs: 51,840**, every combination of (`World.EnumerateAll`):

| Resource | Choices |
|---|---|
| Observation 1 | code none, a, b, or both; subject none, patient 1, patient 2, both, dangling, or external with patient 1's type and id; performer none, the practitioner, or patient 1 |
| Observation 2 | absent, or code none or a, with subject patient 1 or 2 |
| Patient 1 | email none, a, b, or both, with or without a general-practitioner; or deleted |
| Patient 2 | email none or a, with or without a general-practitioner |
| Practitioner | email none, a, or b; or deleted |

Observation 1, patient 1 and the practitioner share one id, and `email` is one search parameter shared by Patient and
Practitioner, so SQL that forgets a resource type finds the wrong row. Every resource also has an older version.

**Queries: 1,927** (`Query.EnumerateAll`) on Observation, Patient and Practitioner:

- every single criterion through 0 to 3 chain links, forward and `_has` mixed;
- every pair of criteria with up to 1 link each;
- every triple of `=a` or `:not=a` criteria with up to 1 link each.

Criteria are `=a`, `:not=a`, `=a,b`, `:not=a,b` and `:missing=true|false` on the token parameter, and `:missing` on
`subject` and `general-practitioner`.

## FHIR rules the oracle uses

- `code:not=a,b` matches a resource with no code in the list, including one with no code at all.
- `subject:Patient.email:not=a` matches when some reachable patient lacks `a`. It does not mean "no reachable patient
  has `a`". An Observation with no reachable patient does not match.
- Two chains joined with `&` may be satisfied by different targets.
- A chain never reaches an external, dangling or deleted target. For `:missing`, external and dangling references
  count as present.

## Code covered

| Check | Code |
|---|---|
| AND, `:not`, `:missing` | `src/Core/Ignixa.Search.Sql/Lowering/StructuralLoweringDispatcher.cs`: `LowerNode`, `LowerSearchParameter`, `LowerMissing`, `LowerAnd`, `Intersect`, `TryGetNegatedInner`, `LowerScopedExpression` |
| Negation base set, set operations | `Lowering/StructuralContext.cs`: `LowerNot`, `LowerNegationAnchor`, `Except`, `LowerChain`, `LowerParameterPresence`; `Lowering/CteGraphBuilder.cs` |
| Presence table for `:missing` | `Lowering/MissingParameterLoweringRule.cs`, token and reference parameters only |
| Forward and reverse chains | `Lowering/ChainLoweringRule.cs`: `Lower` |
| Match set | `Lowering/Lower.cs`: `Run`, `LowerMatchSet`, for typed searches without access constraints |
| SQL text | `Builders/CteEmitter.cs`: `EmitParamSource`, `EmitChainJoin`, `EmitResourceSource` and the intersect, union and except cases |
| Query binding | `src/Core/Ignixa.Search/Expressions/Parsers/SearchKeyBinder.cs`: `BindForward`, `BindReverse` |
| Schema | `Resource.sql`, `TokenSearchParam.sql`, `ReferenceSearchParam.sql` in `src/DataLayer/Ignixa.DataLayer.SqlServer.Database/Tables/` |

The loader assumes what `StoredProcedures/MergeResources.sql` does: superseding or deleting a resource removes the old
version's index rows. The verifier writes rows directly and does not run that procedure.

**Sync commit:** `c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0`

To see whether the covered code has changed since then:

```shell
git diff --stat c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0 -- src/Core/Ignixa.Search.Sql src/Core/Ignixa.Search/Expressions src/DataLayer/Ignixa.DataLayer.SqlServer.Database
```

Move the sync commit forward only after `run.cs` passes at the new commit and you have confirmed that this table, the
bounds and the `MergeResources` assumption still describe the code there.

## Read a failure

Each failure prints the shortest failing queries, the smallest graph that shows each one, the surrogate ids that must
come back, the ids that did, and the compiled plan.

1. Work out by hand, from the printed graph and the rules above, which resources should match.
2. If the "must return" list is right, the product is wrong. Report the query and graph. Do not change the oracle.
3. If it is wrong, the oracle has a modeling error. Fix `Holds` and cite the FHIR rule.
4. If the graph could never be stored, fix `World.Create` and cite the writer code that rules it out.

## Update it

- New chain or modifier behaviour: add a `Criterion` with its FHIR meaning, then add it to `Query.CriteriaFor`.
- New resource state: add a choice to `World.EnumerateAll`. Graph count multiplies, so check the run time.
- New guard in the SQL: add a patch to `mutations/` that removes it, and run it.

## Prove it can fail

```shell
dotnet run .github/skills/search-sql-lowering/mutate.cs
```

The unmodified scratch copy must pass first. If it fails, the script exits 1 without applying any patches.
Then the script applies each patch in `mutations/` to that copy, never to the checkout. It exits 0 only if every
patch causes a violation. If any run gives no answer, the script exits 2. Pass patch paths or names to run only some.
A patch that no longer applies means the covered code moved: regenerate it against the new code.

At the sync commit all six are caught. Allow time for seven runs of the check, including the unmodified copy.

| Mutation | Failing queries | Shortest one |
|---|---|---|
| `and-keeps-only-first-child` | 866 | `Observation?code=a&subject:missing=false` |
| `and-treats-negated-child-as-positive` | 316 | `Observation?code=a&code:not=a` |
| `chain-follows-external-reference` | 330 | `Observation?subject:Patient.email=a` |
| `negation-moves-outside-chain` | 916 | `Observation?subject:Patient.email:not=a` |
| `reverse-chain-returns-old-versions` | 592 | `Patient?_has:Observation:subject:code=a` |
| `search-parameter-ignores-resource-type` | 19 | `Patient?email=a` |

The current-version filter on `dbo.Resource` in the *forward* chain has no mutation. The inner match appears to imply it,
because index rows exist only for current versions, so removing it should not change any result.

## Not covered

- Paging, `_sort`, `_include`, `_revinclude`, `_total`, and searches across resource types.
- Access constraints, allowed resource types, compartments, `$everything` and `_not-referenced`.
- Parameter types other than token without a system; `_id` and `_lastUpdated`, alone or inside a chain.
- FHIR versions other than R4, versioned references, and history searches.
- Indexing, `MergeResources` itself, writes that overlap a search, and larger graphs or longer queries than the bound.
