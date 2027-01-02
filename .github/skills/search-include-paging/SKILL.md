---
name: search-include-paging
description: Checks that every page of a FHIR search with _include or _revinclude holds exactly its own matches plus the resources those matches link to, following next, related and $includes links with and without _sort on a real SQL Server. Use when changing ShapeEmitter, IncludeEmitter, MatchPageEmitter, IncludeStagePlanner, SqlServerCompiledSearchService, SearchResourcesHandler, IncludesResourceHandler, the paging links in StreamingBundleSerializer, or paging-probe (lookahead) rows, or when a search page lacks an included resource, repeats one, or returns an unrelated one.
---

# Search include paging

**Property.** For every search and graph in the bound, each match page, together with the `$includes` pages its
`related` links lead to, holds its own matches and exactly the other resources one requested reference away from them,
each once. The match pages together hold every match once.

**Harm if it breaks.** A client reading a page is missing a resource that the page refers to, or gets one that has
nothing to do with it, and nothing in the bundle says so.

## Known findings: this check fails today

At the sync commit `run.cs` exits 1, with only these two kinds of violation. Any other kind, or a higher count, is new.

| Kind | Without `_sort` | With `_sort` |
|---|---|---|
| `MissingIncludeIsNextMatch` | 760 | 12,160 |
| `UnexpectedInclude` | 48 | 768 |

**1. A page loses an include that is also the next page's first match.** With `a has-member b`:

```
GET /Observation?code=g8&_include=Observation:has-member&_count=1
page 1: a (match), next link, no related link      <- b is missing
page 2: b (match)
```

The search reads one match more than `_count` to learn whether a next page exists. `ShapeEmitter.ExcludeMatchPageRows`
removes that extra row from the includes as if it were a match on this page, and the row itself is then dropped.
`SqlServerCompiledSearchService.MergeCrossPhaseResults` makes the same mistake for sorted searches, so both places need the fix.

**2. `_revinclude` without `:iterate` follows included resources.** With `a has-member c` and `b has-member c`:

```
GET /Observation?code=g80&_include=Observation:has-member&_revinclude=Observation:has-member&_count=1
page 2: b (match), a (include)                     <- a has no link to b, only to the included c
```

`IncludeStagePlanner.BuildIncludeStages` lets every include start from the results of earlier ones, not only those
marked `:iterate`.

When one is fixed in the product, delete its patch from `diagnostics/`, its row above and its text here.

## The contract

- FHIR R4 search: each page of results **should** include the matching includes for the resources in that page, so
  each page stands alone. This is a SHOULD, not a SHALL.
- FHIR R4 search: inclusion is iterative "if (and only if)" `:iterate` is present.
- `docs/site/docs/server/fhir/search-parameters.md`, "Paginated Includes": following `related` links finishes that
  page's includes, and rows read only to detect the next page do not seed includes.

Finding 1 breaks Ignixa's own documentation and a FHIR recommendation. Finding 2 breaks a FHIR rule.

## Run it

From the repository root, on Windows or Linux, with the .NET SDK from `global.json` and Docker or WSL containers (see
`../SkillHost/README.md`):

```shell
dotnet run .github/skills/search-include-paging/run.cs           # whole bound, about 8 minutes, 3 GB of memory
dotnet run .github/skills/search-include-paging/run.cs --first   # stop at the first violation
dotnet run .github/skills/search-include-paging/run.cs --sql     # also print the SQL of each example
```

It starts a throwaway SQL Server container (pinned by digest, bound to 127.0.0.1) and removes it on exit. To use a
server you already have, set `IGNIXA_PAGING_SQL` to a connection string that may create databases. The run creates
one database with a random name and drops it.

| Exit | Meaning |
|---|---|
| 0 | `PASS` for the whole bound. |
| 1 | `FAIL`. Compare the kinds and counts with the known findings. |
| other | No answer: build failure, server not reachable, or timeout. Never read this as a pass. |

`--first` cannot tell a new violation from a known one. While the findings are open, use the full run, or `mutate.cs`,
which removes them first.

## How it works

This is exhaustive bounded testing of the real code, not a model. The question is about inputs, not the order of
events, and no verifier runs on C# that emits T-SQL.

1. `SearchClient` sends each URL through the production parser, `SearchOptionsBuilder` (R4), handler,
   `SqlServerCompiledSearchService` and `StreamingBundleSerializer`. The SQL runs on tables made from the repository's
   DDL.
2. `Checker` reads the bundle, then follows its `next` and `related` links until they end.
3. `Query.ExpectedIncludes`, the oracle, works out each page's includes from the graph and the page's matches. It
   never looks at the plan or the SQL.

**Graphs: 512.** Three Observations; every set of `has-member` references between different ones (64), and every
choice of which have a date (8). Date order differs from storage order. All graphs share one database, told apart by
`code`.

**Searches: 19,584.** `_include=Observation:has-member`, `_revinclude=Observation:has-member`, or both; `_count` 1, 2
or 3; no `_sort`, `_sort=date` or `_sort=-date`; `_includesCount` absent or 1. Unsorted searches run only on graphs
without dates, which cannot affect them.

## Code covered

| Check | Code |
|---|---|
| Which includes a page keeps | `src/Core/Ignixa.Search.Sql/Builders/ShapeEmitter.cs`: `EmitIncludesShape`, `ExcludeMatchPageRows` |
| Include joins and their seeds | `Builders/IncludeEmitter.cs`; `Lowering/IncludeStagePlanner.cs`: `BuildIncludeStages` |
| Match page and lookahead row | `Builders/MatchPageEmitter.cs`: `EmitMatchPage`, `EmitMatchSeed` |
| Dated and undated sort phases, row to entry, include limit | `src/DataLayer/Ignixa.DataLayer.SqlServer/Search/SqlServerCompiledSearchService.cs`: `MergeCrossPhaseResults`, `MaterializeAsync`, `IncludeWindowLimit` |
| Search and `$includes` pages | `src/Application/Ignixa.Application/Features/Resource/SearchResourcesHandler.cs`, `IncludesResourceHandler.cs` |
| Links and entry roles | `src/Application/Ignixa.Application/Features/Bundle/Serialization/StreamingBundleSerializer.cs`: `SerializeWithPaginationAsync`, `BuildNextLink`, `BuildRelatedLink` |

`SearchClient` repeats the option wiring of `FhirEndpoints.HandleSearchResource` and
`OperationEndpoints.HandleIncludesOperation`, and the verifier writes rows directly. Changes to those endpoints or to
indexing are not checked.

**Sync commit:** `c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0`

```shell
git diff --stat c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0 -- src/Core/Ignixa.Search.Sql src/DataLayer/Ignixa.DataLayer.SqlServer/Search src/DataLayer/Ignixa.DataLayer.SqlServer.Database src/Application/Ignixa.Application/Features/Resource src/Application/Ignixa.Application/Features/Bundle/Serialization
```

Move the sync commit forward only after a run at the new commit and after confirming that this file still describes the
code there.

## Read a failure

Each example prints the graph, every URL read, and each bundle as `[id (role), ...] +links`.

1. By hand, list the page's matches, then the resources one requested reference away that are not among them.
2. If the bundles differ from that list, the product is wrong. Report the URLs and graph. Do not change the oracle.
3. If your list differs from what the check expected, fix `Query.ExpectedIncludes` and cite the FHIR rule.

`ViolationKind.cs` defines every kind.

## Update it

- New search option: add it to `Query` and to `ExpectedIncludes`. The number of searches multiplies, so check the time.
- New resource shape: add it to `World.EnumerateAll` and `GraphDatabase`.
- New guard in the code: add a patch to `mutations/` that removes it.

## Prove it can pass and fail

```shell
dotnet run .github/skills/search-include-paging/mutate.cs
```

On a scratch copy, never the checkout, this applies the patches in `diagnostics/`, which remove the two findings, and
requires a full pass. It then applies each patch in `mutations/` alone on top and requires a violation. It exits 0
only if all of that holds, and 2 if a run gives no answer. The diagnostics show what causes the findings; they are
not reviewed product fixes. A patch that no longer applies means the code moved: regenerate it.

At the sync commit it exits 0 in about 10 minutes: the full bound passes with the diagnostics applied, and all four
mutations are caught.

| Mutation | First violation seen |
|---|---|
| `includes-page-ignores-offset` | `EndlessLinks`: `$includes` returns its first page for ever |
| `includes-page-loses-match-page` | `MissingInclude`: `$includes` continues page 1 instead of page 2 |
| `lookahead-row-seeds-includes` | `UnexpectedInclude`: page 1 has an include that only the next page's match refers to |
| `other-sort-phase-match-kept-as-include` | `WrongMatches`: an undated match is returned as an include, never as a match |

## Not covered

- `:iterate`, wildcard includes, includes across resource types, and FHIR versions other than R4.
- `_total`, `_includesCount=0`, multiple sort keys, deleted resources and old versions.
- The order of matches under `_sort`. Each page's includes are judged against the matches that page returned.
- Writes between page reads, HTTP, `MergeResources`, indexing, other storage providers, and graphs larger than three.
