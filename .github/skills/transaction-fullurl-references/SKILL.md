---
name: transaction-fullurl-references
description: Checks that links between entries of a FHIR transaction bundle end up naming the resource the server actually stored, in every entry order, by posting every transaction in a bound to the real server. Use when changing BundleReferencePreProcessor, ReferenceResolutionContext, BundleProcessor.ProcessAtomicTransactionAsync, DeferredWriteCoordinator reference aliases, conditional create or update inside a transaction, or fullUrl handling in the bundle parser, or when a resource imported by a transaction refers to a missing or wrong resource.
---

# Links between entries of a transaction

**Property.** When a transaction returns 200, every link that names another entry's `fullUrl` is stored naming the
resource the server wrote or matched for that entry, whatever the order of the entries. Otherwise the server refuses the
transaction and stores nothing.

**Harm.** The server assigns new ids, so a link that is not updated names nothing, or names a different resource that
already has the old id. An Observation can end up on the wrong patient, with a 200 response.

`run.cs` posts 426 transactions to the shipped `Ignixa.Web` (R4 tenant, throwaway SQL Server) and reads back what was
stored. There is no model: the code under test is the product. No verifier runs on C#, so the inputs are generated
exhaustively within the bound below.

## Run it

```shell
dotnet run .github/skills/transaction-fullurl-references/run.cs
```

It needs the .NET SDK, about 4 minutes, and Docker or WSL containers (see `../SkillHost/README.md`). To use your own SQL
Server, set `TEST_SQL_CONNECTION_STRING`; the check creates and drops its own database.

| Exit | Meaning |
|---|---|
| 0 | No violation. |
| 1 | Only violations listed in `known-findings.txt`. This is the expected result at the sync commit: 288 violations. |
| 3 | A new violation, printed as `NEW`. Your change probably caused it. |
| 2 | Something did not run, so there is no answer. Read the last lines and `.scratch/run/server.log`. |

A `GONE` line means a known finding no longer happens. If you fixed it on purpose, delete its line from
`known-findings.txt`.

## What it finds at the sync commit

Every row was observed on the running server, in both entry orders. Each returned 200.

| Link is spelled as | In a `Reference` | In `uri` or a narrative `<a href>` | In `Attachment.url` |
|---|---|---|---|
| `urn:uuid:` | correct | **stored unchanged** | refused |
| `urn:oid:` | **stored unchanged** | **stored unchanged** | refused |
| `http://source.example/fhir/Patient/x` | **stored unchanged** | **stored unchanged** | **stored unchanged** |
| `Patient/x`, in an entry whose fullUrl is `http://source.example/fhir/Observation/y` | **names another patient** | not checked | not checked |

The worst case, as steps:

1. The server already has `Patient/x`, an unrelated patient.
2. A client posts a transaction that creates a Patient with fullUrl `http://source.example/fhir/Patient/x`, and an
   Observation with fullUrl `http://source.example/fhir/Observation/y` and `subject.reference` `Patient/x`.
3. The server creates the Patient under a new id and returns 200.
4. The Observation is stored with `subject` `Patient/x`. `GET Observation?subject=Patient/x` returns it for the unrelated
   patient.

The cause is in `BundleReferencePreProcessor`: only `urn:uuid:` fullUrls enter the map, and `RewriteReferences` changes only
JSON properties named `reference`. An unresolved UUID is refused in a `Reference` but not in a `uri` or a narrative.

## Why these are violations

FHIR R4, [transaction processing rules](https://hl7.org/fhir/R4/http.html#trules):

- "When the server assigns a new id to any resource in the bundle which has a POST method [...] it SHALL also update any
  references to that resource in the same bundle".
- "Servers SHALL replace all matching links in the bundle, whether they are found in the resource ids, resource
  references, elements of type uri, url, oid, uuid, and <a href="" & <img src="" in the narrative. Elements of type
  canonical are not replaced."
- "The outcome of processing the transaction SHALL NOT depend on the order of the resources in the transaction."

[Resolving references in Bundles](https://hl7.org/fhir/R4/bundle.html#references) says that a `[type]/[id]` reference is
resolved within the bundle against the root of its own entry's fullUrl.

`docs/site/docs/server/fhir/bundles.md` promises only `urn:uuid` resolution. The other spellings are therefore gaps against
FHIR, not broken repository promises. R4 is less explicit when `ifNoneExist` matches an existing resource, because no new id
is assigned; the same findings occur for a plain `POST`, so none depends on that case.

Two refusals are permitted, and the check only confirms that nothing was stored: a UUID link to a conditional update, which
the repository documents, and a `urn:` in `Attachment.url`, because R4 `url` values are accessed directly.

## The bound

402 transactions of one target Patient and one Observation that links to it, each in both entry orders:

- **Spelling:** the four in the table above.
- **Target:** `POST`; `POST` with `ifNoneExist` matching nothing, or one resource. For `urn:uuid:` also `PUT` by id, and
  conditional `PUT` matching nothing, or one resource.
- **Referrer:** `POST` and `PUT`; for `subject` also FHIRPath `PATCH`.
- **Place:** `subject`, a reference in a contained resource, and an extension `valueReference`. Except for relative links,
  also an extension `valueUri` and `valueAttachment.url`, a narrative `<a href>`, and `valueCanonical`, which must not change.

Then 24 transactions of three created Observations that link in a cycle: 4 spellings in all 6 orders.

For `subject`, the check also searches by the resolved reference, so a stale index is a violation. The returned resource
must equal the stored one. The verifier is the only writer in its database. It compares `dbo.Resource` identities
and versions before and after each refusal, including history and tombstones, even if a write has no search index.

**Not covered:** other FHIR versions, batches, versioned references, `<img src>`, `oid` and `uuid` elements, more than three
entries, `PUT` targets with a fullUrl that is not a UUID, concurrent requests, other storage providers, and conditional
references such as `Patient?identifier=...` in a resource body.

## Which code it covers

Paths are under `src/Application/Ignixa.Application/Features/`.

| Code | Role |
|---|---|
| `Bundle/BundleReferencePreProcessor.cs` | Maps fullUrls to ids and rewrites links. |
| `Bundle/ReferenceResolutionContext.cs` | Holds the map. |
| `Bundle/BundleProcessor.cs`, `ProcessAtomicTransactionAsync` | Runs entries in verb order and collects ids that differ from the planned ones. |
| `Bundle/DeferredWriteCoordinator.cs`, `ResolveReferenceAliases`, `Reextract`, `CompleteResponse` | Puts the final ids in stored JSON, search indexes and the response. |
| `Bundle/BundleEntryExecutor.cs`, `Bundle/TransactionRequestValidator.cs`, `Bundle/Serialization/BundleParserState.cs` | Give each entry its fullUrl, id and admission. |
| `ConditionalOperations/ConditionalCreate/`, `ConditionalOperations/ConditionalUpdate/` | Choose the target's id. |

Last confirmed against `c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0`. To see whether the code has changed since:

```shell
git diff --stat c1f9b6b5bf6aab0c48091caa9c4b3765cf08ecb0 -- src/Application/Ignixa.Application/Features/{Bundle,ConditionalOperations}
```

Move this commit forward only after you have run the check at the new commit and confirmed that this file describes it.

## Read a failure

Each group prints a count and one example: the transaction, what was sent, what was stored, and the actual target.

| Kind | Meaning |
|---|---|
| `Unresolved` | The link was stored as submitted. |
| `OtherResource` | The same, and it names a different resource that was already here. |
| `WrongTarget` | The link was changed, but to the wrong id. |
| `NotIndexed` | The stored link is right, but searching by it does not return exactly the stored Observation. |
| `ResponseDiffers` | The response shows a different link from the stored one. |
| `TargetMisreported` | The target entry does not identify this transaction's Patient. |
| `TargetChanged` | A conditional POST matched a Patient but did not preserve its version. |
| `ReferrerMisreported` | The referrer entry does not identify this transaction's Observation, including in a cycle. |
| `CanonicalChanged` | A canonical was rewritten. |
| `Rejected` | The server refused a transaction that it has no permission to refuse. |
| `PartialWrite` | The server refused the transaction but stored part of it. |

For a direct PUT or PATCH, the request URL identifies the resource. A POST or conditional PUT must supply a location
or a resource with an id. The direct URL, location, embedded resource and read-back must agree wherever supplied.
Locations may name the local server with or without `/tenant/1/`, never another server or tenant.
When a conditional POST or PUT matches a seeded Patient, the target must be that Patient. A conditional POST
must also leave its version unchanged.

To decide whether it is a real bug, post the example with `curl` to a local server and read back the referrer. If the stored
link is right, the mistake is in `verifier/Checker.cs`. If the server now refuses something on purpose, and the
documentation says so, change `MayReject` in `verifier/Case.cs`. Do not add a line to `known-findings.txt` to make a change
pass; add one only for a finding that its owner has accepted.

To extend the bound, add a value to the arrays in `verifier/Case.cs` and handle it in `verifier/Submission.cs`.

## Show that it can fail and pass

```shell
dotnet run .github/skills/transaction-fullurl-references/mutate.cs
```

This runs the check on a scratch copy of the tree, once per patch.

| Patch | Change | Required result |
|---|---|---|
| `mutations/keep-planned-id` | Conditional creates do not correct the planned id. | `NEW uuid subject WrongTarget` |
| `mutations/keep-old-index` | Search indexes are not rebuilt after that correction. | `NEW uuid subject NotIndexed` |
| `mutations/resolve-earlier-entries-only` | A UUID link to a later entry is left alone. | `NEW uuid cycle Unresolved` |
| `diagnostics/resolve-every-fullurl` | Every link in the bound is resolved. | `PASS` (not yet observed) |

The diagnostic is not a proposed fix: it finds links by property name, not by element type.

## Not yet confirmed

Docker stopped during the pass that wrote this skill, so these runs are missing:

- **`diagnostics/resolve-every-fullurl` in its final form.** It compiles, but has not run. An earlier version removed every
  finding except 16 UUID links from `uri` and narrative to conditional updates, and had 12 `Attachment.url` links refused
  because it wrote them as relative. The final version addresses both. Until it passes, the check has not been seen to
  exit 0.

The three mutations ran before the `Checker.cs` change, and each gave its required result. Delete this section once `mutate.cs`
exits 0.
