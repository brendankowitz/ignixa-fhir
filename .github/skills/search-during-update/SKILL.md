---
name: search-during-update
description: Checks that a FHIR search returns a resource exactly once while an ordinary update of it commits, and that a conditional update or create relying on that search does not create a duplicate, on a real SQL Server with and without READ_COMMITTED_SNAPSHOT. Use when changing MergeResources, the SqlServerMergeRepository write transaction, SqlServerCompiledSearchService statements, CteEmitter index-table joins, ConditionalUpdateHandler or ConditionalCreateHandler, or database isolation settings, or when a search briefly misses a resource that exists.
---

# Search while an update commits

**Property.** If every committed version of a resource matches a search, the search returns that resource exactly once,
even when an update of it commits while the search runs. Either version may be returned.

**Harm if it breaks.** The search returns 200 without a patient that was never deleted. A conditional update takes
the empty result to mean "create" and stores the patient a second time.

## Known violation

At `c1f9b6b5` the property does **not** hold when `READ_COMMITTED_SNAPSHOT` is off. That is SQL Server's default, and
nothing in this repo turns it on. It holds in every case here when the setting is on.

`GET Patient?family=X&identifier=X`, while a PUT changes only the birth date:

1. `MergeResources` deletes the old `TokenSearchParam` rows and has not yet reached `StringSearchParam`.
2. The search reads the family row of version 1, then waits for the lock on the identifier rows.
3. The PUT commits version 2 with a new surrogate id. The search continues and reads the identifier row of version 2.
4. `CteEmitter` joins the two criteria on surrogate id. Version 1's id does not equal version 2's, so nothing matches.

The server returns an empty bundle. The same search a moment later returns version 2.

No document describes this as accepted. `docs/site/docs/server/fhir/history.md` rules out a snapshot for history only,
and `SqlServerFhirRepositoryDeleteAtomicityTests` treats the same kind of anomaly for GET against DELETE as a bug.

Candidate fix: turn on `READ_COMMITTED_SNAPSHOT`. The `row-versions` model case and the replays with it on support
that for this property only. `AGENTS.md` forbids changing the existing `MergeResources` procedures.

## Run it

From the repository root, on Windows or Linux, with the .NET SDK from `global.json` and Docker or WSL containers (see
`../SkillHost/README.md`). Inside WSL, with WSL's default `net.ipv4.tcp_tw_reuse=2`, the connection-heavy
`GivenOrdinaryTraffic...` replays lost a connection in every run, so `replay.cs` gave no answer; with `0`, it gave one:

```shell
dotnet run .github/skills/search-during-update/model.cs         # about 1 minute
dotnet run .github/skills/search-during-update/model.cs code    # one case, with TLC's full trace
dotnet run .github/skills/search-during-update/replay.cs        # about 4 to 9 minutes, 3 GB of memory
dotnet run .github/skills/search-during-update/mutate.cs        # about 7 to 15 minutes
```

| Script | Exit 0 | Exit 1 | Exit 2 |
|---|---|---|---|
| `model.cs` | Every case gave the result in its table | Some case did not | A tool did not run: no answer |
| `replay.cs` | All 11 pass: the violation is fixed | **Expected today**, with the three failures below, sometimes a fourth | Build, database or server did not run, or a test failed in a setup step rather than on an assertion of the property: no answer |
| `mutate.cs` | Unmutated searches pass and every mutation is caught | One of those is false | Something did not run: no answer |

The three expected failures all have `rowVersioning: False` and two criteria:

- `GivenASearchStartedMidUpdate...`: `found` is empty.
- `GivenAConditionalUpdateStartedMidUpdate...`: 201, and two current patients share the identifier.
- `GivenOrdinaryTraffic_WhenAPatientIsUpdatedRepeatedly...`: some searches returned nothing.

`GivenOrdinaryTraffic_WhenUpdatesAndConditionalUpdatesOverlap...` with `rowVersioning: False` can also fail, with
`duplicated` above 0. That is the same defect without a forced hold. Both conditional replays check for a 201 and
read identifiers from current Patient bodies in `dbo.Resource`. Only the original patient may match, even if a
duplicate has no token index.

Any other failure is new. Read the assertion in `.scratch/replay.log` before calling it a product bug. A failure in
"Nothing was blocked by session" means the hold no longer stops the update where it should: that is a harness problem.

`replay.cs` passes extra arguments to `dotnet test`, for example `--filter DisplayName~GivenASearchStarted`. The SQL
Server image often hangs on start, so the script retries. To use your own server, set `TEST_SQL_CONNECTION_STRING`;
the replay creates and drops its own databases.

Read TLC output with the `/statechart` skill.

## Replay results at `c1f9b6b5`

"Forced" holds update locks on the patient's `StringSearchParam` rows from another connection, which stops the PUT
inside `MergeResources` until the search has started. It stands in for a slow write. "Ordinary traffic" holds nothing.

| Replay | Snapshot off | Snapshot on |
|---|---|---|
| Forced, one criterion | returned once | returned once |
| Forced, two criteria | **returned nothing** | returned once |
| Forced, conditional update on two criteria | **201, duplicate patient** | 412, no duplicate |
| Traffic, one criterion, 30 s | 0 of 32,212 lost | not run |
| Traffic, two criteria, 30 s | **320 of 26,334 lost** | 0 of 31,401 lost |
| Traffic, update and conditional update at once, 30 s | 0 duplicates in 160 pairs | 0 duplicates in 152 pairs |

Traffic is one updater and eight searchers on one patient, far hotter than normal use, so its rate is not a
production estimate. At `c1f9b6b5` the duplicate was seen only when forced. At `b9190817`, one run on WSL containers
also left one under traffic: 1 duplicate in 151 pairs with snapshot off, 0 in 151 with it on.

The order of the criteria matters: `identifier=X&family=X` was not lost in the one forced run tried.

## What the model covers

TLC 1.7.4, pinned by SHA-256, on a Java image pinned by digest. One resource, up to 3 updates, one search, two index
tables, every interleaving. Safety only.

| Model action | Code | Atomic because |
|---|---|---|
| `Statement` | One UPDATE, DELETE or INSERT in `MergeResources.sql`, in source order | Coarser than the code: rows change together, but only one row per table is modelled |
| `Commit` | `COMMIT` at the end of `MergeResources`, or of the batch in `SqlServerMergeRepository.MergeResourcesAsync` when a version is expected | One commit; locks are held until then |
| `ReadIndexRow`, `EndTable` | The scans in one match statement, `CteEmitter.EmitParamSource` | One row under a shared lock. Any interleaving of tables stands for any join plan |
| `EndMatch` | `CteEmitter.Intersect`, `SqlServerCompiledSearchService.ExecuteMatchRowsAsync` | End of one statement |
| `Fetch` | `FetchResourcesAsync` | A second statement, reading by surrogate id |

`RowVersions` is `READ_COMMITTED_SNAPSHOT`: the match statement reads only what was committed when it started.

| Case | What differs from the code | Invariant | Result | Distinct states |
|---|---|---|---|---|
| `code` | nothing | `NeverOmitted` | violated | about 1,200 |
| `one-criterion` | nothing | `NeverOmitted` | holds | 620 |
| `row-versions` | snapshot on | `NeverOmitted` | holds | 528 |
| `row-versions-twice` | snapshot on | `NeverTwice` | holds | 528 |
| `one-criterion-twice` | nothing | `NeverTwice` | violated | about 500 |
| `split-merge` | snapshot on, commit after the token delete | `NeverOmitted` | violated | about 350 |
| `fetch-current-only` | snapshot on, fetch skips history rows | `NeverOmitted` | violated | about 400 |
| `fetch-current-only-lock` | fetch skips history rows | `NeverOmitted` | violated | about 300 |
| `reach-new-version` | nothing | reachability | violated, as it must be | about 620 |

`one-criterion-twice` is a model result only. The replay has never seen a search return a patient twice.

`mutate.cs` makes the `split-merge` and `fetch-current-only` changes to the real server, in a copy under `.scratch`.

## Limits

- Snapshot on or off is a database setting. Check the deployed database: Azure SQL is understood to default to on.
- Not covered: sorted searches, `_include`, chains, paging, `_total`, bundles, imports, creates, deletes, and several
  resources in one write. A sorted search runs its phases as separate statements, so a snapshot per statement may not
  be enough there. That has not been tested.
- `ConditionalCreateHandler` makes the same "0 matches means create" decision but was not replayed.
- The model assumes scans in ascending surrogate id order. SQL Server may choose another plan.
- The replay uses a nearly empty database on one server instance, where plans can differ from a large one.

**Also seen, separate from this property.** Once, with the snapshot on, a lone client updating one patient in sequence got
412 "Resource was recently updated". `MergeResourcesBeginTransaction` had allocated 5114714727751840000 after
5114714727751919000: the same millisecond, with `ResourceSurrogateIdUniquifierSequence` wrapping from 79000 to 0.
`MergeResources` refuses an id lower than the previous version's (50409). A whole PUT fell between the two, so the
server's clock probably stepped back. Each write takes 1,000 of the 80,000 values, so it wraps every 80 writes. The
cause of the clock reading is not established. The traffic replay counts these refusals and carries on.

## Keep it in sync

Last checked against `c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0`. To see what changed since:

```shell
git diff --stat c1f9b6b5 -- src/DataLayer/Ignixa.DataLayer.SqlServer/Search src/DataLayer/Ignixa.DataLayer.SqlServer/SqlServerMergeRepository.cs src/DataLayer/Ignixa.DataLayer.SqlServer/SqlServerFhirRepository.cs src/DataLayer/Ignixa.DataLayer.SqlServer.Database src/Core/Ignixa.Search.Sql/Builders src/Application/Ignixa.Application/Features/ConditionalOperations
```

If the order or number of statements changed, update `Script` and the action table before trusting a pass. Move the
commit forward only after confirming that the model still describes the code and running all three scripts.

When the violation is fixed by the snapshot setting, set `RowVersions=TRUE` in the `code` case and expect `holds`. The
`rowVersioning: False` replays then describe an unsupported setting: remove them, and update this file.
