# S4 posting API: rules, retries and open points

Migration 0014, `JournalEndpoints.cs`, `LedgerEndpoints.cs`. Tests: `tests/Ledg.Api.Tests/PostingTests.cs`.

## Endpoints (under `/api/entities/{entityId}`)
| Call | Role | MFA | Retry |
|---|---|---|---|
| `POST /journals` | preparer, approver | no | `Idempotency-Key` required |
| `PUT /journals/{id}` (carries `version`) | preparer, approver | no | repeat gets 409 `stale_version` |
| `GET /journals/{id}`, `GET .../preflight` | any member or administrator | no | read only |
| `DELETE /journals/{id}` | preparer, approver | no | repeat gets 404 |
| `POST /journals/{id}/post?version=` | approver | yes | repeat returns the same number |
| `POST /journals/{id}/reverse?date=` | approver | yes | one reversal per journal |
| `POST /journals/{id}/correct?date=` | approver | yes | `Idempotency-Key` required |
| `POST /periods/{id}/close` | approver | yes | repeat is harmless; returns the digest |
| `POST /periods/{id}/reopen` | approver | yes | `Idempotency-Key` required |
| `GET /verify` | any member or administrator | no | read only |
| `PUT /settings` (`makerChecker`) | administrator | yes | repeat is harmless |

## Rule matrix
| Rule | Enforced in | Test |
|---|---|---|
| Drafts may be incomplete; posting needs 2+ balanced lines | posting triggers | P1, P3 |
| Only the version that was read can be edited or posted (`version` optional on post) | `gl.save_draft`, `gl.post_journal(uuid,int)` | P2 |
| Posted journals, lines and references cannot change | triggers | P2, DB tests |
| Drafts only in an open period of the leading ledger | `gl.save_draft`, insert trigger | P3 |
| Amounts and rates are refused, never silently rounded | API | P3 |
| A foreign-currency line needs a rate; it is never booked 1 for 1 | API | V1 |
| Incomplete source key, repeated reference, over-long text and a zero translation are a 400 | API | V2 |
| The digest of an empty ledger can be sent back to verify | API | V3 |
| Preflight is open to whoever may read the draft | API | V4 |
| Drafting, correction and account changes run together without deadlock | lock order | V7 |
| Duplicate source key refused (`sourceSystem`, `sourceId`, `eventType`) | unique index | P3, E5 |
| 100 identical creates make one journal | `iam.idempotency_key` | E5 |
| Preflight reports every posting fault and writes nothing | `gl.preflight_journal` (mirrors the triggers: change both) | E2, P5 |
| Correction is atomic, linked, and leaves the original unchanged | `gl.correct_journal` | E3 |
| Maker-checker: neither the creator nor any editor posts; off by default | trigger | E4 |
| Authorship comes from the transaction actor, not the caller | trigger | E4 |
| The hash covers authorship, correction link and references | `gl.journal_hash` | E1 |
| Close returns and logs the chain heads; verify checks them | API | E1 |
| Posting and closing together leave no draft in a closed period | row locks | P4 |
| Create, edit, discard, post, correct, close and reopen are audited | functions | P1, DB tests |

Errors: 409 with `title` = `unbalanced`, `period_not_open`, `no_period`, `drafts_in_period`, `account_not_postable`,
`duplicate_source`, `duplicate`, `already_reversed`, `stale_version`, `invalid_reference`, `rule_violation`,
`ledger_rule`; 403 `maker_checker`, `mfa_required`. Limits: 1,000 lines, 100 references, description 1,000 characters,
other text 200.

## References
`references: [{system, id, label}]` on a draft. Many per journal, no effect on duplicate control, readable with no
source connected, frozen at posting. A correction copies them; the source key stays with the original.

## Open (decisions for the owner or CPA)
- Reversal and correction are one-person actions even with maker-checker on (they add no new content; the
  corrector cannot post the replacement draft).
- References cannot be added after posting.
- The number series is always `GJ`; the API does not accept one. Numbers are assigned by the database.
- A period can be closed while an earlier one is open.
- Preparer and approver can be the same person unless the entity turns maker-checker on.
- Rounding translated amounts to 2 places is a placeholder.

## Known limits
- `GET` returns lines as `txnDebit`/`funcDebit`, while input uses `debit`/`credit`: a client cannot send a read
  draft straight back. Decide with the S7 client.
- Discarding a draft does not check its version.
- The application role can still insert a draft directly (existing tests rely on it), which skips the
  `create_draft` audit row. The API never does. Revoking the grant is possible.
- The digest is kept only where the caller and the host log keep it. A write-once copy is S8.
- Preflight and the posting triggers are two statements of the same rules.
- Refused requests are not audited. No rate limiting. No journal list or search (S5).
