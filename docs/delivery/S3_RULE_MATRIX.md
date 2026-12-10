# S3 readiness: organisation, chart of accounts, periods (2026-12-10)

Scope: legal entity with leading ledger; chart of accounts with CSV import; fiscal years and monthly periods; reopening a period; the minimum user and role management needed to make a new entity usable.

## Decisions (PLACEHOLDER, to be confirmed by the owner and CPA)
- Configuration (entities, accounts, fiscal years, users, roles) needs the deployment administrator with a recent second factor. Reopening needs the approver role, a second factor and a reason.
- An administrator may grant roles, including to themselves. Every grant is audited.
- A fiscal year is 12 calendar months starting on the first of a month.
- Only accounts without child accounts can be posted to. A child has its parent's type.

## Rule matrix
| Rule | Ways it could be broken | Enforced in | Test |
|---|---|---|---|
| Entity has exactly one leading ledger | create, partial failure | `gl.create_entity`; unique index | C1 |
| Only an administrator configures | each configuration endpoint; preparer/approver; no MFA | API | C2 |
| Account type is set and consistent with its parent | create, import, re-parent | constraint, trigger | C3 |
| Account code unique ignoring case, not blank | create, import, concurrent create | index, constraint | C3 |
| Type, contra and code cannot change once used | app update, owner update | column grants, trigger | C4 |
| Hierarchy has no cycle and stays in one entity | create, re-parent, import | composite FK, trigger | C3 |
| Posting only to active leaf accounts (reversals exempt) | draft made before a child was added or account deactivated | posting trigger | C4 |
| Import is all or nothing | bad row, duplicate, unknown parent, preview | one transaction | C5 |
| Fiscal year: 12 months, once, no overlap | repeat, other start date, mid-month, concurrent | `gl.create_fiscal_year`; exclusion constraint | C6 |
| A missing request field is never read as `false` or a default | account change, disable, fiscal year | API (400) | C8 |
| The fiscal year label matches its dates | any label | `gl.create_fiscal_year` | C8 |
| Reopening is reasoned and audited | open period, blank reason, preparer | `gl.reopen_period`; API | C6 |
| Configuration and role changes are audited with the actor | every insert, update, delete, any path | row triggers | C7 |
| The application cannot make administrators | insert or update of `is_admin` | column grants | A5 |
| A new entity is usable end to end | | | C1 |

Added by the re-check before S4 (migration 0012):

| Rule | Ways it could be broken | Enforced in | Test |
|---|---|---|---|
| An update never reads a missing `parentId` or `description` as "clear it" | partial PUT body | API (400) | C9 |
| An active account never sits under an inactive one | deactivate, reactivate, create, re-parent | account trigger | C10 |
| Fiscal years form one unbroken calendar | skipped year, shifted start | deferred period trigger | C11 |
| Import errors name the physical line | blank lines | parser | C12 |
| The administrator can review role grants | | `GET /entities/{id}/members` | C13 |
| `create-admin` leaves the administrator usable | disabled account | upsert | C14 |
| A date out of range is a 400 | extreme year | API | C15 |
| Posting and configuration changes run together safely | 30 posts, 30 changes | locks, audit chain | C16 |
| Posting and adding a child account cannot pass each other | concurrent transactions | row locks in both triggers | C17 |

Atomicity and retries (migration 0013). Every write is one transaction through `Db.Write`; isolation is READ COMMITTED with explicit row locks.

| Rule | Ways it could be broken | Enforced in | Test |
|---|---|---|---|
| A keyed request takes effect once and a repeat gets the first answer | lost response, concurrent duplicates | `iam.idempotency_key`, same transaction | R1, R2 |
| A key cannot stand for two different requests | reuse | request hash (422) | R3 |
| A refused request leaves nothing behind, including its key | rule or data error | rollback on any status of 400 or above | R4 |
| Creating an entity and reopening a period require a key | client retry without one | API (400) | R5 |
| A late retry does not repeat a reopen or a reversal | period closed again meanwhile | stored answer | R6 |
| One reversal per journal | concurrent requests without keys | unique index | R7 |

Without a key: post, close and role grants repeat harmlessly; account, user and fiscal-year creation are refused by unique rules; a repeated discard or role removal returns 404. Stored keys are not yet purged.

## Deferred (recorded, not forgotten)
Control accounts (FR-GL-005/006: a restriction based on caller-set fields would be bypassable until subledgers exist), account effective dates and dimensions, COA templates, soft close, close checklist, year-end close, branches, tax identifiers (need protection design first), configurable number series.
