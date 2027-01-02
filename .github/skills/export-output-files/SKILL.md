---
name: export-output-files
description: Checks that the files named by a completed $export manifest hold every exported resource exactly once and match their count, when a server crashes or stalls mid-export and DurableTask runs a partition again. Use when changing ExportOrchestration, ExportWorkerActivity, CompleteJobActivity, BlobStorageExportStreamWriter, AppendBlobAsync in LocalFileBlobClient or AzureBlobStorageClient, export output paths or the export manifest, or DurableTask lock and shutdown settings, or when an NDJSON export file has more lines than its count.
---

# Export output files after a crash or a stall

**Property.** When an `$export` job reports complete, the files in its manifest hold every resource of their partition
exactly once, and each `count` equals the number of resources in its file.

**Harm if it breaks.** The client gets 200 and a finished manifest, then loads duplicate resources, or drops data if it
trusts `count`.

The Bulk Data STU2 spec defines `count` as "the number of resources in the file". `adr-2510-background-jobs.md` requires
activities to be idempotent, and `bulk-operations.md` says exports survive restarts.

## Known violation

At `c1f9b6b5` the property does **not** hold for NDJSON. `replay.cs crash` reproduces it on the real server:

1. `ExportWorkerActivity` appends part of a partition to `{type}-{start}-{end}.ndjson`. It appends about every 1 MB.
2. The server dies before the activity returns, so the task has no result.
3. After a restart the task's lock expires (about 2 minutes) and DurableTask runs the activity again with the same input.
4. The activity starts from the first resource and appends to the same file. Nothing empties the file.
5. The job completes. `count` comes from the second run alone; the file also holds what the first run wrote.

One run: 600 patients stored, manifest counts 600, files hold 726 lines, 126 patients repeated, none missing.
In another the kill cut a local append in half, and the second run continued on that line, which is not valid JSON.

`replay.cs pause` shows a second route: a server frozen past its lock resumes and keeps appending, even **after** the job
is reported complete. The replay causes that freeze; what would cause one in production has not been established.

Nothing was missing in any run of the current code, and the model finds no order that loses a resource.

**For a fix:** emptying the file first repairs the crash only. In the model a resumed worker can then empty or
repeat a published file. Giving each run its own file, and listing the file of the run whose result was recorded, holds
for both. That leaves abandoned files to clean up. `mutations/fix-*.patch` are test probes, not proposed product code.

## Run it

From the repository root, on Windows or Linux, with the .NET SDK from `global.json` and Docker or WSL containers (see
`../SkillHost/README.md`):

```shell
dotnet run .github/skills/export-output-files/model.cs                      # 14 cases, 2 GB of memory
dotnet run .github/skills/export-output-files/model.cs code-crash-repeated  # one case, with TLC's full trace
dotnet run .github/skills/export-output-files/replay.cs                     # uninterrupted, crash and pause: about 7 minutes
dotnet run .github/skills/export-output-files/replay.cs crash               # one scenario
dotnet run .github/skills/export-output-files/mutate.cs                     # about 15 minutes, on a scratch copy
```

| Script | Exit 0 | Exit 1 | Exit 2 |
|---|---|---|---|
| `model.cs` | Every case gave its expected result | Some case did not | A tool did not run: no answer |
| `replay.cs` | Every export was correct | **Expected today**: `crash` and `pause` report `repeated` | Build, database, server or job failed: no answer |
| `mutate.cs` | The break was caught and the fixes passed | One was not | Something did not run: no answer |

Read each `replay.cs` line, not only the exit code:

- `uninterrupted` must be `CORRECT`. If it is `WRONG`, a change broke plain exports.
- `missing` above 0 is always a new defect. Today's finding only repeats.
- `missing files` above 0 means the manifest names a file that does not exist. That is always a new defect.
- `malformed lines` above 0 after `crash` means the kill cut a local append in half. It appears in some runs.

Server logs stay in `.scratch/replay/`. Read TLC output with the `/statechart` skill.

## What the model covers

TLC 1.7.4 and its Java image are pinned by hash. Bounds: 1 job, 2 partitions, 2 appends each, at most 3 runs of each
partition. Safety only.

| Model action | Code | Atomic because |
|---|---|---|
| `Deliver` | `dt._LockNextTask`: takes a task whose lock is free or expired | One SQL transaction |
| `Open` | `ExportWorkerActivity` creates its writer; it reads no earlier progress | Touches no file in the code |
| `Append` | `BlobStorageExportStreamWriter.FlushAsync`, `AppendBlobAsync` | One append; see Limits for a torn one |
| `Return` | Activity result, `dt._CompleteTasks`: refused if the task row is gone | One SQL transaction |
| `Crash` | The process dies; its files stay | |
| `LeaseExpires` | `LockExpiration` passes without renewal | |
| `Complete` | `Task.WhenAll`, manifest loop, `CompleteJobActivity` | Publishes only recorded results |

## Does the check notice a broken export?

Model of the behavior at `c1f9b6b5`:

| Case | Changed from the code | Result |
|---|---|---|
| `code-crash-repeated`, `code-pause-repeated` | nothing | repeats |
| `code-missing` | nothing | holds, 1,102,270 states |
| `truncate-crash-*` | file emptied first, crashes only | holds, 27,725 states |
| `truncate-pause-*` | file emptied first, stalls too | repeats, and loses |
| `own-file-*` | one file per run | holds, 1,102,270 states |
| `no-wait` | job completes before all partitions | loses |
| `result-before-last-append` | result recorded before the last append | loses |

`reach-redelivery` must reach a third run. `reach-late-writer` must reach an `Append` after completion.
`crash-no-late-append` checks that this cannot happen when only dead workers lose their leases.

Real code, by `mutate.cs`:

| Patch | Replay | Result |
|---|---|---|
| `break-publish-after-one-partition` | `uninterrupted` | WRONG: 506 of 600 missing |
| `fix-file-per-delivery` | all three | CORRECT |
| `fix-replace-file` | `crash` | CORRECT |

If a patch no longer applies, the code it changes has moved: re-make the patch and recheck the table above.

## Is it a real bug?

A TLC trace is a real bug only if each step maps to code in the action table and `replay.cs` shows it. If a trace needs a
step the code forbids, fix the action. If the replay fails where the model holds, trust the replay and fix the model.

## Limits

- The model treats an append as whole, so it does not cover the half-written line that local storage can leave. If the
  cut falls inside the first resource of a file, that resource's only full copy would share the broken line. Not seen.
- Local file storage only. `AzureBlobStorageClient.AppendBlobAsync` also appends to an existing blob without a position
  check, so it should repeat too, but that was read, not run. SDK retries of an append are not covered either.
- A process frozen **inside** a local append keeps the file locked, and the job then fails visibly. `pause` avoids that case.
- Jobs use `BackgroundJobs:Repository=SqlServer`, as the Azure templates do. With the `InMemory` default a restart
  loses the job row and polling returns 404, as documented.
- 600 patients of about 50 KB, one tenant, `_type=Patient`. A partition that fits in one append (under about 1 MB) is
  exposed only between that append and its recorded result.
- Not covered: Parquet and ViewDefinition output (they overwrite one file), graceful shutdown, cancellation, worker
  errors, `_since`, filters, groups, data changing during the export, and whether a job ever finishes.

## Keep it in sync

Last checked against `c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0`, with `Microsoft.DurableTask.SqlServer` 1.5.2. To see
what changed since:

```shell
git diff --stat c1f9b6b5 -- src/Application/Ignixa.Application.BackgroundOperations/Export src/DataLayer/Ignixa.DataLayer.BlobStorage src/Application/Ignixa.Api/Endpoints/ExportEndpoints.cs src/Application/Ignixa.Api/Infrastructure Directory.Packages.props
```

Move that commit forward only after you confirm the action table still describes the code. When the violation is fixed,
set the `code-*` cases in `model.cs` to the output mode the fix uses and expect `holds`, drop the `fix-*` patches, and
update this file.
