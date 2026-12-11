# Ledg.io system description (for CAS registration)

**Status: draft by the developers, not reviewed by a tax practitioner.** It describes what the software does. It does
not state that the software meets any BIR requirement, and it has not been checked against the current rules for
registering a computerised accounting system (decision D10, DEC-007). A practitioner must confirm the required content
and form before it is submitted.

## 1. System

| Item | Value |
|---|---|
| Name | Ledg.io |
| Scope of this release | general ledger only: chart of accounts, fiscal periods, manual journals, posting, reversal, correction, period close, reports, document attachments |
| Not included | receivables, payables, invoicing or receipting, bank, tax computation, fixed assets, inventory, payroll |
| Architecture | web application (browser client, ASP.NET Core server) over PostgreSQL; Supabase for sign-in and file storage |
| Deployment | one separate database, storage bucket and backup vault per customer organisation |
| Hosting location | to be recorded per deployment |
| Version in use | to be recorded: image tag and last applied migration |

## 2. Users and access

- Sign-in with email and password at the identity provider; posting, reversing, closing, reopening and settings also
  need a recent one-time code.
- Roles per company: preparer, approver, viewer; a deployment administrator manages users and settings.
- Optional maker-checker per company: the person who prepared an entry cannot post it.
- Permissions are checked by the server; ledger rules are enforced by the database.

## 3. Processing controls

- An entry posts only if debits equal credits and its period is open.
- Posted entries cannot be edited or deleted; a mistake is corrected by a reversal, optionally with a replacement.
- Entries receive a sequential number per ledger, series and fiscal year at posting.
- A period with drafts cannot be closed. Reopening needs a reason and is recorded.
- Retried requests do not create duplicates.

## 4. Audit trail and integrity

- Every change is recorded with its actor and time in an append-only audit log.
- Posted entries and audit events are each linked in a SHA-256 hash chain. Attached documents' SHA-256 hashes are in
  the audit chain.
- Chain digests are stored outside the database at each period close and each night, so later removal or alteration
  can be detected.
- Account names and codes are not part of the entry hash; changes to them are audit events.

## 5. Books and reports

General journal, general ledger, trial balance and audit trail, each as CSV, printable web page and PDF, with the
company's name, address and TIN. Each report states the journal sequence it was taken at and can be reproduced. The
exact columns and layout await a practitioner's review (`docs/delivery/S5_RULE_MATRIX.md`).

## 6. Backup, recovery and data portability

Nightly encrypted off-site database dump and document copy, a documented and drilled restore, and a full export with
checksums that reloads into an empty instance (`docs/operations/RESTORE_RUNBOOK.md`).

## 7. To be supplied before submission

- Taxpayer name, TIN, branch codes and registered address.
- Retention period for books and backups (not decided).
- Numbering series, rounding and chart of accounts template as approved by the accountant (currently placeholders).
- Process flow diagrams, sample printouts and sworn statements, as the practitioner specifies.
- Names of the people responsible for the system and its backups.
