# S6 documents: rules, coverage and open points

Migration 0017, `DocumentEndpoints.cs`, `DocumentStore.cs`. Tests: `DocumentTests.cs` (X1-X12, X15), `DocumentStoreTests.cs` (X13, X14).

The tests use a stand-in store. On 2026-12-11 the restore drill also ran upload, signed upload, signed download and the refusal of public access against real Supabase Storage; the browser upload on a real project is still not run.
Run the remaining checks under "Before real use" for each deployment.

## Flow
1. `POST /journals/{id}/attachments` declares `fileName`, `contentType`, `size`, `sha256` and returns an `id`.
2. `POST /attachments/{id}/upload-url` returns a signed URL; the client sends the file to it with one `PUT`.
3. `POST /attachments/{id}/complete`: the API reads the stored file, checks size and SHA-256, then records it as attached.
4. `GET /journals/{id}` lists `attachments`; `GET /attachments/{id}/download` returns a URL valid for 60 seconds.

## Endpoints (under `/api/entities/{entityId}`)
| Call | Role | MFA | Retry |
|---|---|---|---|
| `POST /journals/{id}/attachments` | preparer, approver | no | `Idempotency-Key` required |
| `POST /attachments/{id}/upload-url` | preparer, approver | no | writes nothing |
| `POST /attachments/{id}/complete` | preparer, approver | no | repeat returns `attached` |
| `GET /attachments/{id}/download` | any member or administrator | no | read only |
| `DELETE /attachments/{id}` | preparer, approver | no | repeat gets 404 |
| `GET /verify?content=true` | any member or administrator | no | read only |

Errors: 409 `not_uploaded`, `size_mismatch`, `hash_mismatch`, `already_attached`, `duplicate` (same file twice on one
journal), `ledger_rule` (file limit; removal from a posted journal); 503 `storage_unavailable`.

## Rule matrix
| Rule | Enforced in | Test |
|---|---|---|
| Documents attach to drafts and to posted journals, open or closed period (owner, 2026-12-10) | `gl.complete_attachment` | X4 |
| A posted journal never loses or changes an attached document | trigger `attachment_guard` | X4, X8, X11 |
| A file that differs from its declared size or hash is refused and removed from storage | API | X2 |
| Only the server writes document records | grants, functions | X11 |
| Attaching to or removing from a draft raises its version | functions | X4 |
| Removal that starts during posting waits and is refused | journal row lock; the version update backs it up | X8 |
| Discarding a draft removes its documents, each audited, and then their files | `gl.discard_draft`, API | X4 |
| The hash, size, name, type and path are in the audit chain; verify compares rows with it | `gl.verify_attachments` | X10, X12 |
| `verify?content=true` re-reads every file | API | X10 |
| Upload and download are decided by Ledg roles only | API | X5, X6 |
| PLACEHOLDER limits: 20 MB (`LEDG_MAX_DOCUMENT_BYTES`), 50 per journal, 8 file types | API, `gl.add_attachment` | X3 |
| Storage failure changes nothing | API | X9, X13 |
| Storage is not called inside a database transaction | API | read only |

## Coverage by type of case
| Type | Tests | Not covered, and when |
|---|---|---|
| Normal path | X1, X4 | No real upload over a signed URL |
| Invalid input | X3 | The declared content type is not compared with the file's bytes |
| Boundaries | X3 (name, size, file count), X2 (one byte off) | A 20 MB file was not transferred |
| State and lifecycle | X4 (draft, posted, closed, discarded, repeat) | Reversal and correction do not copy documents; not tested |
| Time and ordering | X4 (late attachment), X2 (complete before upload) | Signed URL expiry: real service only |
| Money, units, currency | N/A: no amounts | |
| Uniqueness and relations | X3 (duplicate), X6 | |
| Authentication and authorisation | X5 | No MFA needed by design. Expired tokens are covered by A1, not per endpoint |
| Isolation | X6 | |
| Caller-settable fields | X1 (path), X11 | |
| Retries and idempotency | X7, X4 | |
| Concurrency | X7, X8 | |
| Failure and atomicity | X9 | Lost connection mid-read; a failed file removal leaves an unreachable file (logged); nothing cleans these up |
| Errors | X2, X3, X9 | |
| Audit and tamper evidence | X4, X10, X12 | |
| Database privileges | X11 | |
| Migration and upgrade | M1-M4 (0017 applies over posted journals) | |
| Performance and capacity | | Not measured. `content=true` reads every file in one request |
| Recovery | S8: O7 and the restore drill copy and restore the files | Real Supabase Storage |
| Real integrations and delivery | Image builds | Real Supabase Storage, CI, staging |
| User interface | N/A until S7 | |

## Safeguards checked to fail
Broken one at a time, each turned a test red: hash compare, size compare (X2), guard trigger, version bump (X4, X8,
X11), row and missing-record checks in verify (X10), file limit (X3), writer role check, download check (X5), entity
filter (X6). Removing the journal lock alone did not: the version update blocks the same way.

## Found in the re-check, fixed
- A signing answer that was not the expected JSON caused a 500 (X13).
- Test harness, older than S6: the cross-process lock stayed on a pooled connection, so database tests timed out once
  the API tests ran past 30 seconds.

## Before real use (owner)
Set `LEDG_STORAGE_URL`, `LEDG_STORAGE_SERVICE_KEY` and `LEDG_STORAGE_BUCKET` (default `ledg-documents`). Then check:
1. The bucket is private, with no storage policies for `anon` or `authenticated`. The API does not check this.
2. Set the bucket's file size limit and allowed types to match Ledg's: the signed upload URL does not enforce them.
3. Upload, complete and download one file; confirm the response shapes `SupabaseDocumentStore` expects.
4. A second upload to the same URL is refused (no overwrite).
5. A download URL with `&download=` removed does not show HTML or SVG content in the browser.

## Open
- A correction's replacement draft does not carry the original's documents (it links to the original).
- Under maker-checker, attaching does not count as preparing the journal.
- An approver who posts without `version` posts whatever documents are attached at that moment.
- A declared file that is never uploaded stays as `pending`, counts toward the 50, and can be deleted.
- A file uploaded after its record was deleted stays in the bucket. S8 did not build a clean-up.
- An upload that never finished can be removed from a draft or a posted journal (S6-10, X15).
- `content=true` is open to any member; it may need a limit or a worker.

## Checks 4 and 5 on real Storage (2026-12-11, staging)
A second upload to the same signed link was refused, with and without `x-upsert`, and the first content stayed. Uploads
as `text/html` and `image/svg+xml` were refused by the bucket's type list. HTML uploaded as `text/plain` and opened
without `&download=` came back as `text/plain` with `nosniff`, so a browser shows it as text. Also fixed: a download
that could not be requested showed nothing (S6-11).
