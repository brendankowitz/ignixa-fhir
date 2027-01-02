---
name: import-file-redelivery
description: Checks that a completed $import stored each accepted input line exactly once, kept client updates made meanwhile, and reports the right count, when the server is killed or restarted mid-file and DurableTask runs the file again. Use when changing ImportOrchestration, StreamingImportFileActivity, UpdateProgressActivity, CompleteJobActivity for imports, id generation for imported resources, SqlServerFhirRepository.BatchWriteAsync, or DurableTask lock and shutdown settings, or when an import leaves duplicate resources or unexpected versions.
---

# $import when a file is run again

**Property.** When an `$import` job reports complete, each accepted input line has been written exactly once, no client
update made during the import has been overwritten by a second write of its line, and `count` equals the accepted lines.

**Harm if it breaks.** The client gets 200 and a correct-looking count, but the server holds duplicate patients, or has
replaced a newer client update with the old imported data.

**Contract.** `adr-2510-background-jobs.md` requires activities to be "stateless, retriable, idempotent", and
`bulk-operations.md` lists "Survives process restarts" and "Resume from failures". The saved progress is per completed
file, so running an unfinished file again is by design; writing its lines twice is not. No document says that imports
may duplicate. The docs do not mention extra history versions, so treat those as weaker evidence than the other two.

## Known violation

At `c1f9b6b5` the property does **not** hold. `replay.cs` reproduces it on the real server:

1. `StreamingImportFileActivity` commits some batches of the file.
2. The server is killed, or gets SIGTERM and exits before the file is finished. The task has no result.
3. A client reads an imported patient, updates it, and gets 200.
4. After a restart the task's lock expires (about 2 minutes) and DurableTask runs the file again from line 1.
5. `ParseResource` gives a line without an id a new `Guid.NewGuid()`, so it becomes a second patient. A line with an
   id is written as the next version, on top of the client's update.
6. The job completes. `count` comes from the second run alone, so it looks right.

| Run | Accepted | Reported | Stored | Lines stored twice | Extra versions | Client update |
|---|---|---|---|---|---|---|
| `uninterrupted`, 5,000 lines | 4,950 | 4,950 | 4,950 | 0 | 0 | kept |
| `crash`, 5,000 lines | 4,950 | 4,950 | 5,000 | 50 | 48 | lost |
| `shutdown`, 30,000 lines | 29,700 | 29,700 | 34,200 | 4,500 | 4,409 | lost |

`shutdown` is an ordinary restart: the server exited 8 s after SIGTERM with the file unfinished. On Windows the replay
sends Ctrl+Break instead, which .NET's host handles the same way.
Nothing was missing in any run of the current code, and the model finds no order that loses a line.

**For a fix:** ids derived from the job, file and line stop the duplicates but not the overwrites. In the model, only
recording each line in the same transaction that writes it, then skipping but still counting recorded lines, holds for
everything; recording after the write still duplicates. `AGENTS.md` forbids changing the existing `MergeResources`
procedures and TVPs. `mutations/fix-*.patch` are test probes, not proposed product code.

## Run it

From the repository root, on Windows or Linux, with the .NET SDK from `global.json` and Docker or WSL containers (see
`../SkillHost/README.md`):

```shell
dotnet run .github/skills/import-file-redelivery/model.cs                       # 22 cases, 2 GB of memory
dotnet run .github/skills/import-file-redelivery/model.cs code-crash-duplicate  # one case, with TLC's full trace
dotnet run .github/skills/import-file-redelivery/replay.cs                      # uninterrupted, crash and shutdown: about 7 minutes
dotnet run .github/skills/import-file-redelivery/replay.cs crash                # one scenario
dotnet run .github/skills/import-file-redelivery/mutate.cs                      # baselines, then patches on a scratch copy
```

| Script | Exit 0 | Exit 1 | Exit 2 |
|---|---|---|---|
| `model.cs` | Every case gave its expected result | Some case did not | A tool did not run: no answer |
| `replay.cs` | Every import was correct | **Expected today**: `crash` and `shutdown` are `WRONG` | Build, database, server or job failed: no answer |
| `mutate.cs` | The break was caught and the fix probes behaved as listed | One did not | Something did not run: no answer |

The replay snapshots current SQL rows before each attempt. It reads line identifiers and versions from all newly
stored resources in `dbo.Resource`. Every non-Patient is unexpected, even if the job reported the right rejection
count. It compares the Patient ids with the family search so a missing index cannot hide a duplicate.
It compares each stored Patient with the input, allowing generated ids only where the line omitted one,
the client's `gender` change and server metadata. It checks versions separately.

Read each `replay.cs` line, not only the exit code:

- `uninterrupted` must be `CORRECT`. If it is `WRONG`, a change broke plain imports.
- `missing` or `unexpected` above 0, or a wrong count, is always a new defect.
- `changed bodies` counts stored Patients that differ from their expected contents. A lost update also counts here.
- The number of lines stored twice varies with how far the first run got.
- `NO ANSWER: The import ended before the client update` in `shutdown` means the file finished before the server
  exited. Raise the line count in `replay/Program.cs`.

The server log stays in `.scratch/replay/`. Read TLC output with the `/statechart` skill.

## What the model covers

TLC 1.7.4 and its Java image are pinned by hash. Bounds: 1 file of 4 accepted lines, 2 of them with an id, batches of 1
or 2, at most 3 runs of the file, 1 client update, 1 consumer. Safety only.

| Model action | Code | Atomic because |
|---|---|---|
| `Deliver` | `dt._LockNextTask`: takes a task whose lock is free or expired. The activity reads no earlier progress | One SQL transaction |
| `Merge` | `BatchWriteAsync`: `GetExistingResourceVersionsAsync`, then `dbo.MergeResources` | One SQL transaction for the write. The version read is separate, but the procedure throws 50409 if another write took the version |
| `Commit` | `CommitTransactionAsync`, then `successCount` grows | Bookkeeping: the rows are already current after `Merge` |
| `Return` | Activity result, `dt._CompleteTasks`: refused if the task row is gone | One SQL transaction |
| `Crash` | The process dies; its rows stay | |
| `LeaseExpires` | The task's lock passes without renewal | |
| `ClientUpdate` | An ordinary `PUT` of a stored resource | One `MergeResources` call |
| `Complete` | `ImportOrchestration` outputs, `CompleteJobActivity` | Uses only the recorded result |

## Does the check notice a broken import?

Model of the behavior at `c1f9b6b5`:

| Cases | Changed from the code | Result |
|---|---|---|
| `code-crash-*` | nothing | duplicates, extra versions, lost update |
| `code-missing`, `code-count` | nothing | hold, 292,058 states |
| `code-one-run-*` | file runs once | hold, 134 states |
| `line-id-*` | ids derived from the line | no duplicates; extra versions and lost update remain |
| `late-marker-duplicate` | line recorded after its write | duplicates |
| `marker-*` | line recorded with its write | hold, 434,085 states |
| `marker-skips-uncounted` | same, but skipped lines not counted | wrong count |
| `result-before-last-batch` | result recorded before the last batch | loses lines |

`reach-redelivery` must reach a third run. `reach-late-writer` must reach a `Merge` that writes at least one line
after completion. `marker-no-late-write` checks that the atomic marker prevents that write even if a worker resumes.

Real code, by `mutate.cs`:

| Patch | Replay | Result |
|---|---|---|
| `break-drop-last-line-of-batch` | `uninterrupted` | WRONG: 50 of 4,950 missing |
| `fix-id-from-line` | `crash` | WRONG: 0 lines stored twice, extra versions, update lost |
| `fix-skip-written-lines` | `uninterrupted`, `crash` | CORRECT |

If a patch no longer applies, the code it changes has moved: re-make the patch and recheck the table above.

## Is it a real bug?

A TLC trace is a real bug only if each step maps to code in the action table and `replay.cs` shows it. If a trace needs a
step the code forbids, fix the action. If the replay fails where the model holds, trust the replay and fix the model.

## Limits

- Only in the model: a worker that is frozen past its lock, then resumes beside the second run.
- Not modelled: a version conflict or other write error. The orchestration does not retry those; the job fails visibly.
- The replay freezes the server briefly to stop it after the first batch, and uses local files, SQL Server storage,
  `BackgroundJobs:Repository=SqlServer`, one tenant, one file, `Patient`, and the shipped settings (one consumer,
  batches of 100). With the default `InMemory` repository a restart loses the job row, as documented.
- Not covered: several files or consumers, the Azure Storage DurableTask provider, cancellation, and whether a job
  ever finishes.

Read in the code but not run, so unconfirmed:

- `ValidateFileActivity` checks only that the file exists. The submitted `etag` appears unused, so a file that changes
  between two runs would probably go unnoticed.
- Two lines with the same id in one batch would get the same next version, and would probably fail the job.

## Keep it in sync

Last checked against `c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0`, with `Microsoft.DurableTask.SqlServer` 1.5.2. To see
what changed since:

```shell
git diff --stat c1f9b6b5 -- src/Application/Ignixa.Application.BackgroundOperations/Import src/DataLayer/Ignixa.DataLayer.SqlServer/SqlServerFhirRepository.cs src/DataLayer/Ignixa.DataLayer.SqlServer/SqlServerMergeRepository.cs src/DataLayer/Ignixa.DataLayer.SqlServer.Database/StoredProcedures/MergeResources.sql src/Application/Ignixa.Api/Endpoints/ImportEndpoints.cs src/Application/Ignixa.Api/Infrastructure Directory.Packages.props
```

Move that commit forward only after you confirm the action table still describes the code. When the violation is fixed,
set the `code-*` cases in `model.cs` to the id source and marker the fix uses and expect `holds`, drop the `fix-*`
patches, and update this file.
