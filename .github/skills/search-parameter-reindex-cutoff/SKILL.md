---
name: search-parameter-reindex-cutoff
description: Checks that a SearchParameter becomes Enabled only when every current resource it applies to is indexed for it, across concurrent writers, the reindex barrier, drain, scan, retries, failed ranges, cancellation and the transaction watcher. Use when changing ReindexOrchestration, the Start/RaiseBarrier/AwaitDrain/PlanReindex/ReindexRange/CompleteReindex activities, ReindexRangeProcessor, ReindexJobReconciler, SqlServerReindexStore, SqlServerMergeRepository transaction allocation or merge, TransactionWatcherActivity, or CanStartReindex/CanFinishReindex, or when an Enabled search parameter misses resources after a reindex.
---

# SearchParameter activation against the reindex cutoff

**Property.** While a parameter is `Enabled`, every current row of an affected type is indexed under definitions at or
after its activation (`docs/features/reindex/spec.md` F2, §5.2, §9.1).

**Harm if it breaks.** A search on the parameter returns 200 and silently omits resources that match.

## Known violation

At `c1f9b6b5` the property does **not** hold. `replay.cs` reproduces it on the real server:

1. A writer whose definitions predate the activation allocates transaction X, then stalls before `MergeResources`.
2. X passes `StallThreshold`. `TransactionWatcherActivity` sets `IsCompleted = 1` without checking whether X has any rows.
3. The job raises the barrier and drains. The drain asks only for `IsCompleted = 0`, so it does not wait for X.
4. The scan finishes and the parameter becomes `Enabled`.
5. The writer resumes. `MergeResourcesCommitTransaction` sees X is already completed, logs it and returns without an
   error because it runs inside the caller's transaction. `MergeResources` commits the row. The PUT returns 201.

The row has no index entry for the parameter. In spec §9.1 terms, X ≤ B_t but its row was not there to be reindexed.
Nothing prevents step 2 for a live writer: `PutTransactionHeartbeatAsync` has no production caller.

It needs a stall longer than `StallThreshold` (5 minutes by default) between two adjacent SQL calls. The replay
injects that stall. What would cause one in production has not been established.

A fix must make a late merge fail, or make the drain wait for the writer. The `refuse-late-merge` cases show the first
is enough within the bounds. `AGENTS.md` forbids changing the `MergeResources` procedures, so the check would belong in
the calling batch in `SqlServerMergeRepository`, atomic with the merge.

## Run it

From the repository root, on Windows or Linux, with the .NET SDK from `global.json` and Docker or WSL containers (see
`../SkillHost/README.md`):

```shell
dotnet run .github/skills/search-parameter-reindex-cutoff/model.cs          # about 10 minutes, 4 GB of memory
dotnet run .github/skills/search-parameter-reindex-cutoff/model.cs code     # one case, with TLC's full trace
dotnet run .github/skills/search-parameter-reindex-cutoff/replay.cs         # about 3 to 8 minutes, 3 GB of memory
```

| Script | Exit 0 | Exit 1 | Exit 2 |
|---|---|---|---|
| `model.cs` | Every case gave the result in its table | Some case did not | A tool did not run: no answer |
| `replay.cs` | Both replays find exactly the stored patients | **Expected today.** `...AfterTheWatcherCompletedIt...` fails because `found` lacks the `slow-` id | Build, database or server did not run, or a test failed in a setup step rather than on an assertion of the property: no answer |

The late replay holds the writer through job completion unless the tenant spends 30 seconds draining a cutoff that
includes the writer. In that case it releases the writer and waits for completion. Both paths require an Enabled
parameter. A refused late PUT (409 or 412) counts only if the patient is absent on GET (404 or 410) and in the
built-in identifier search. The control requires both writes to succeed.

A failure of the control replay, `...BeforeTheWatcherActs...`, means the harness is broken and the other result means
nothing. To use your own server, set `TEST_SQL_CONNECTION_STRING`; the replay creates and drops its own databases.

Read TLC output with the `/statechart` skill.

## What the model covers

TLC 1.7.4, pinned by SHA-256, on a Java image pinned by digest. One tenant, one parameter, one resource type. Safety
only. `code` uses 1 writer, 1 resource, 1 activation and 1 job. `refuse-late-merge` uses 2, 1, 2 and 2;
`refuse-late-merge-two-rows` uses 2, 2, 1 and 2. All mutations use the bounds of `refuse-late-merge`.

| Model action | Code | Atomic because |
|---|---|---|
| `Extract` | `SqlServerFhirRepository` writes, with a definitions handle that may be behind | Reads only |
| `DrawId`, `InsertTransaction`, `CheckBarrier` | `SqlServerMergeRepository.BeginTransactionAsync`, `MergeResourcesBeginTransaction` | Separate statements |
| `Merge` | `MergeResourcesAsync`, `MergeResources.sql` | One SQL transaction |
| `WatcherCompletes` | `TransactionWatcherActivity`, `CommitTransactionAsync` | One update |
| `StartJob` | `StartReindexActivity`, `CanStartReindex` | One event append |
| `Raise1`, `Raise2` | `SqlServerReindexStore.RaiseBarrierAsync` | Barrier update, then cutoff read |
| `Drain` | `AwaitDrainActivity`, `GetOldestIncompleteTransactionAsync` | One read |
| `ReadRow`, `WriteIndex`, `RetryRange` | `ReindexRangeProcessor`, `ReadRangeAsync`, `UpdateSearchIndicesAsync` | One read; one fenced update |
| `GiveUp` | Drain timeout, extraction failure, exhausted range retries | Orchestration step |
| `AppendOutcome` | `CompleteReindexActivity`, `ReindexLifecycleEventWriter`, `CanFinishReindex` | One event append |
| `Close` | Terminal status write, `CancelReindexHandler`, `ReindexJobReconciler` | Coarser than the code: allows more |

`CompletedRefusesMerge = FALSE` is the code. `TRUE` is the assumption the spec's argument needs, and every case except
`code` sets it, so those cases say the rest of the protocol is sound **if** late merges are refused.

## Does the check notice a broken protocol?

Results at `c1f9b6b5`:

| Case | What is removed | Result | Distinct states |
|---|---|---|---|
| `code` | nothing | violated | about 1,000 |
| `refuse-late-merge` | nothing | holds | 7,890,264 |
| `refuse-late-merge-two-rows` | nothing | holds | 19,839,286 |
| `no-allocation-check` | barrier check at allocation | violated | 52,264 |
| `cutoff-before-barrier` | barrier raised before the cutoff is read | violated | 73,693 |
| `no-drain` | drain before scan | violated | 54,030 |
| `unfenced-index-write` | barrier check on the index write | violated | 1,062,613 |
| `failed-range-ignored` | a failed range keeps the parameter off | violated | 3,591 |
| `finish-ignores-owner` | job and activation check on completion | violated | 35,186 |

The three `reach-*` cases must also report `violated`. They prove the model reaches an enabled parameter after a
reindexed stale write, after a second activation, and after a refused allocation. State counts of violated cases vary
between runs.

## Limits

- Not modelled: several tenants, tenants added mid-job, deleted rows, import id ranges (first ≠ last), staged
  transitions, missing catalog rows, and whether a job ever finishes.
- The model is written by hand. If an action's code changes, update the action before trusting a pass.
- The replay shortens waits (stall 3 s, scan 1 s) and holds the merge in a decorator of `ISqlExecutionService`. All
  other code is the shipped code, on a single instance with one tenant plus the system partition.
- The replay covers PUT. Bundle and import writes share the merge path but were not replayed.

## Keep it in sync

Last checked against `c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0`. To see what changed since:

```shell
git diff --stat c1f9b6b5 -- docs/features/reindex src/Application/Ignixa.Application.BackgroundOperations/Reindex src/Application/Ignixa.Application.BackgroundOperations/TransactionWatcher src/Application/Ignixa.Application/Features/Conformance src/DataLayer/Ignixa.DataLayer.SqlServer src/DataLayer/Ignixa.DataLayer.SqlServer.Database/StoredProcedures
```

If the fix refuses completed merges, set `CompletedRefusesMerge=TRUE` in the `code` case. If it changes the drain
instead, model that change. In either case expect `holds` and update this file.
