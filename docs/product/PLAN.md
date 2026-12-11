# Ledg.io Accounting System — Product & Engineering Plan

**Document type:** Product requirements, functional specification, non-functional requirements, architecture baseline, and delivery plan  
**Status:** Initial planning baseline — not an implementation-ready accounting policy  
**Version:** 0.3 (G0 decisions applied, see `DECISIONS_G0.md`; compliance calendar and reminders added 2026-12-11)  
**Prepared:** 2026-12-09  
**Product:** Ledg.io Accounting System

---

## Document control

### Requirement status vocabulary

Every requirement and decision must carry one of these statuses:

- **CONFIRMED** — explicitly established as a product decision or supported by an existing source.
- **PROPOSED** — recommended product or engineering behavior that requires approval.
- **TBD** — a decision or detail is still missing.
- **VALIDATION_REQUIRED** — requires confirmation by a qualified CPA, tax practitioner, lawyer, security specialist, or other relevant authority.
- **OUT_OF_SCOPE** — intentionally excluded from the current release.

Priority vocabulary:

- **P0 — Foundational:** required before dependable accounting transactions can be processed.
- **P1 — Initial product:** expected in the first production-capable release.
- **P2 — Expansion:** valuable capability after the core ledger is stable.
- **P3 — Later:** advanced or specialized capability.

Requirement IDs are stable references for Jira issues, test cases, design documents, and change requests. Do not renumber IDs when requirements are added or revised.

**Status default (v0.2):** a requirement with no explicit status is **PROPOSED**. `RECOMMENDED` is also a valid status (as in `ARCHITECTURE.md`). Validation dependency (CPA / TAX / LEGAL / SECURITY / PLATFORM / POC) is tracked separately from status.

**Priority redefinition (v0.2, applied to new IDs; existing tags to be re-baselined per `reviews/pre-implementation/RECOMMENDED_DOCUMENT_CHANGES.md` RC-P-002):** P0 = ledger-integrity gate; P1 = required for first customer go-live; P2 = next release; P3 = later.

**Terminology (v0.2):** *deployment* = one customer's isolated infrastructure; *organization* = group inside a deployment; *legal entity* = the accounting and security boundary. The word "tenant" is used only for the operator's fleet of deployments.

**New requirement IDs:** proposed additions use the `-X<nnn>` convention and are listed in `reviews/pre-implementation/MISSING_REQUIREMENTS.md`; they are PROPOSED until approved.

### Source and evidence rules

This plan distinguishes:
1. **Existing-system facts** — behavior documented in `EXPENSIO_INTEGRATION.md`, `HRIS_INTEGRATION.md`, and the Expens.io schema reference.
2. **Product decisions** — decisions established for Ledg.io.
3. **Proposals** — recommended future behavior, not a claim that it already exists.
4. **Professional validation items** — accounting, tax, regulatory, and legal conclusions that must be reviewed before production use.

The Expens.io integration document is a synthesized description and explicitly warns that its schema details need verification against production migrations/live schema. Its candidate accounting events and integration options are proposals, not existing ledger postings. HRIS documentation was last verified on 2026-12-09 against specified SQL migrations and payroll code; it documents current payroll lifecycle behavior but does not define approved accounting treatment.

The schema dump is derived from migrations and is not a substitute for a current production schema inspection. Before implementation, verify relevant tables, constraints, triggers, RLS policies, grants, and migration state against the live source systems.

---

# 1. Product overview

## 1.1 Product vision

Build a dependable, extensible, multi-entity accounting system that can operate independently or integrate with operational systems such as Expens.io, HRIS, and third-party ERP platforms.

The accounting system is the authoritative system for:
- Chart of accounts and accounting dimensions.
- Accounting policies and posting rules.
- Journal entries and general ledger.
- Accounting periods, close controls, and adjustments.
- Financial statements and accounting reports.
- Financial accounting audit trail and reconciliation.

Operational applications may originate transactions and provide evidence, but they do not directly alter the general ledger. Every transaction—manual, native, imported, or integrated—must pass through the same accounting validation and posting engine.

## 1.2 Product objectives

- **OBJ-001:** Provide a complete double-entry accounting foundation.
- **OBJ-002:** Support Philippine businesses initially, with an architecture that can expand internationally.
- **OBJ-003:** Support applicable Philippine Financial Reporting Standards (PFRS) frameworks through controlled, versioned accounting policies.
- **OBJ-004:** Support multiple legal entities, branches, departments, cost centers, projects, and reporting dimensions.
- **OBJ-005:** Operate as a standalone accounting application without requiring Expens.io or HRIS.
- **OBJ-006:** Integrate with Expens.io, HRIS, and generic external ERP/operational systems.
- **OBJ-007:** Provide reliable financial statements, subledger controls, reconciliations, and audit evidence.
- **OBJ-008:** Enforce accounting integrity, authorization, segregation of duties, and traceability.
- **OBJ-009:** Provide industry-neutral accounting capabilities with optional industry extensions.
- **OBJ-010:** Make financial data portable, exportable, and auditable without depending on a proprietary operational application.

## 1.3 Target users

| User | Primary responsibilities |
|---|---|
| System owner / tenant administrator | Provisioning, tenant configuration, user access, integrations |
| Organization administrator | Organization and legal-entity setup, fiscal configuration |
| Chief financial officer / finance director | Financial oversight, reporting, controls, approvals |
| Controller | Accounting policy, close, reconciliations, review |
| Chief accountant | COA, journals, subledgers, statements, adjustments |
| Accountant / bookkeeper | Transaction entry, allocations, reconciliations |
| Accounts payable officer | Supplier bills, payment preparation, AP aging |
| Accounts receivable officer | Customer billing, receipts, collections, AR aging |
| Treasury / cashier | Cash, bank, payment, receipt, bank reconciliation |
| Tax practitioner | Tax codes, tax reconciliations, return preparation |
| Payroll accountant | Payroll journal review, payroll liability and remittance reconciliation |
| Auditor | Read-only inspection, evidence, audit trails, reports |
| Department / project manager | Dimension-level budget and cost visibility |
| External CPA / reviewer | Controlled review and financial statement support |

## 1.4 Product principles

1. **Ledger authority:** only the accounting engine posts to the general ledger.
2. **Double-entry integrity:** every posted journal balances in the entity's functional currency.
3. **Immutability after posting:** posted records are corrected through reversal, adjustment, or controlled correction workflows—not silent mutation.
4. **Evidence-first accounting:** accounting records retain traceable source documents and source references.
5. **One posting engine:** native, imported, and integrated transactions use the same validation and posting pipeline.
6. **Financial accounting and tax accounting are separate:** tax treatments must not silently overwrite financial reporting treatment.
7. **Entity isolation:** a branch is not a legal entity; legal-entity accounting and consolidation boundaries must be explicit.
8. **Configurable, not arbitrary:** customers may configure approved policies and workflows, but cannot bypass accounting invariants.
9. **Least privilege:** users and integrations receive only the data and actions they need.
10. **Explainable outputs:** reports and balances must be traceable to journal lines and source evidence.

## 1.5 Scope

### In scope

- General ledger and accounting configuration.
- Accounts payable and receivable.
- Cash, bank, receipts, payments, and reconciliation.
- Fixed assets and depreciation.
- Tax accounting and Philippine compliance support.
- Financial statements and management reporting.
- Budgets and cost accounting.
- Payroll accounting integration.
- Inventory accounting interfaces and controls.
- Intercompany accounting and consolidation.
- Document management and audit controls.
- Multi-currency and multi-entity support.
- Integration framework and generic import/export.
- Industry extensions.

### Not a commitment for the first release

- Replacing the full HRIS/payroll operational application.
- Replacing Expens.io procurement, inventory operations, or project execution.
- Acting as a bank, payment processor, or statutory filing intermediary.
- Automatically guaranteeing legal or tax compliance without updated rules and professional review.
- Supporting every international jurisdiction at launch.
- Automatically generating accounting conclusions from unverified AI output.

---

# 2. Product and accounting foundations

## 2.1 Accounting model

The system shall use double-entry bookkeeping.

Accounting equation:

**Assets = Liabilities + Equity**

Normal balance behavior:
- Assets and expenses generally increase by debit.
- Liabilities, equity, and revenue generally increase by credit.

The system must not rely on users memorizing normal balances to enforce integrity. It must validate debit/credit equality and apply account configuration and posting rules.

### Core accounting concepts

- **Chart of accounts (COA):** structured list of ledger accounts.
- **Journal entry:** balanced set of debit and credit lines recording an accounting event.
- **General ledger (GL):** authoritative posted account activity.
- **Subledger:** detailed operational accounting records supporting control accounts, such as AP, AR, and fixed assets.
- **Trial balance:** account balances at a point in time.
- **Accounting period:** period to which accounting activity is assigned.
- **Functional currency:** currency of the primary economic environment of an entity.
- **Presentation currency:** currency used to present financial statements.
- **Dimension:** analytical classification such as branch, department, project, or cost center.
- **Reversal:** new accounting entry that offsets a previously posted entry.
- **Adjustment:** additional journal entry that corrects or supplements prior accounting.

## 2.2 Accounting framework support

- **ACC-001 (P0, CONFIRMED):** The initial accounting framework target is PFRS.
- **ACC-002 (P1, PROPOSED):** Support configurable framework profiles for PFRS, PFRS for SMEs, and PFRS for Small Entities where applicable.
- **ACC-003 (P0, VALIDATION_REQUIRED):** Determine the applicable framework for each legal entity based on current eligibility and regulatory requirements; do not infer eligibility solely from company size or user selection.
- **ACC-004 (P1, PROPOSED):** Store accounting policy versions and effective dates.
- **ACC-005 (P1, PROPOSED):** Keep financial reporting rules separate from tax rules and tax computations.
- **ACC-006 (P1, PROPOSED):** Provide a policy register documenting accounting elections, estimates, methods, and approvals.
- **ACC-007 (P1, VALIDATION_REQUIRED):** CPA approval is required for production accounting policies, recognition rules, estimates, and statement presentation.

The application must not hardcode standards text, rates, thresholds, or filing rules as permanent constants. Framework-specific logic must be versioned and maintained.

## 2.3 Accounting workflow

The normal accounting cycle is:

1. Receive a source document or operational event.
2. Validate the source, entity, date, currency, and required evidence.
3. Classify the transaction and determine accounting treatment.
4. Create a draft journal or subledger transaction.
5. Apply approvals and controls.
6. Validate posting rules and period availability.
7. Post atomically to the ledger.
8. Reconcile subledger/control accounts and external balances.
9. Review trial balance and adjustments.
10. Prepare financial statements.
11. Close the period and preserve evidence.

---

# 3. Organizational and tenant model

## 3.1 Hierarchy

**Dedicated customer deployment → organization/group → legal entities → branches / departments / cost centers / projects / locations / other dimensions → accounting books and periods as configured.**

A deployment is isolated for one customer. An organization may contain multiple legal entities. A branch is an operating location or internal unit and is not automatically a separate legal entity.

## 3.2 Requirements

- **ORG-001 (P0, CONFIRMED):** Support a dedicated deployment per customer.
- **ORG-002 (P0, CONFIRMED):** Support multiple legal entities within an organization.
- **ORG-003 (P0, CONFIRMED):** Support branches without treating every branch as a legal entity.
- **ORG-004 (P0, PROPOSED):** Support departments, cost centers, projects, locations, and configurable analytical dimensions.
- **ORG-005 (P0, PROPOSED):** Each legal entity shall have its own legal identity, tax registrations, functional currency, fiscal calendar, COA configuration, accounting policies, and statutory reporting configuration.
- **ORG-006 (P1, PROPOSED):** Support shared master data where appropriate while preserving entity-specific attributes and ownership.
- **ORG-007 (P1, PROPOSED):** Support intercompany relationships between legal entities.
- **ORG-008 (P1, PROPOSED):** Enforce entity-level data access and posting restrictions.
- **ORG-009 (P1, PROPOSED):** Support group-level reporting without merging the underlying entity ledgers.
- **ORG-010 (P1, PROPOSED):** Record organization and legal-entity configuration history.

## 3.3 Entity configuration

Each legal entity should have:
- Registered legal name and business/trade names.
- Registration identifiers and jurisdiction.
- Registered and operating addresses.
- Tax identification and registration information with restricted access.
- Functional currency and permitted transaction currencies.
- Fiscal year and period calendar.
- Applicable accounting framework and policy version.
- Tax profile and tax registration settings.
- COA template and account mappings.
- Branch and dimension configuration.
- Approval policies and authorization limits.
- Document numbering policies.
- Reporting and statement configuration.

Sensitive identifiers must be encrypted or otherwise protected, masked in normal UI views, and available only to authorized roles.

---

# 4. Functional requirements

## 4.1 General ledger and accounting core

### 4.1.1 Chart of accounts

- **FR-GL-001 (P0):** Create, edit, deactivate, and view ledger accounts subject to usage and period controls.
- **FR-GL-002 (P0):** Support account code, name, description, account type, normal balance, parent account, status, and effective dates.
- **FR-GL-003 (P0):** Support hierarchical COA presentation while preserving unique account identity.
- **FR-GL-004 (P0):** Support account classifications for assets, liabilities, equity, revenue, expenses, and contra accounts.
- **FR-GL-005 (P0):** Support control-account flags and restrictions for AP, AR, inventory, fixed assets, tax, payroll, and other subledgers.
- **FR-GL-006 (P0):** Prevent direct manual postings to control accounts when detailed subledger control is enabled, except through authorized adjustment workflows.
- **FR-GL-007 (P1):** Support COA templates and controlled copying between entities.
- **FR-GL-008 (P1):** Support account mapping across entities for consolidation.
- **FR-GL-009 (P1):** Preserve account history and prevent deletion where transactions reference an account.
- **FR-GL-010 (P1):** Support account-level dimension requirements and posting restrictions.

### 4.1.2 Journal entries

- **FR-GL-011 (P0):** Create manual, recurring, adjusting, reversing, opening, and system-generated journal entries.
- **FR-GL-012 (P0):** Require journal header details: entity, journal type, accounting date, document date, currency, reference, description, source, and status.
- **FR-GL-013 (P0):** Require journal lines to identify account, debit/credit amount, description, and applicable dimensions.
- **FR-GL-014 (P0):** Validate that total debits equal total credits in functional currency before posting, and that each transaction-currency group balances in its own currency (except FX revaluation journals). Translation residuals post to a designated rounding line (FR-GL-X004).
- **FR-GL-015 (P0):** Reject zero-value or invalid lines according to configurable policy.
- **FR-GL-016 (P0):** Validate account status, entity access, date, period, currency, tax code, dimensions, and required supporting documents.
- **FR-GL-017 (P0):** Support draft, pending approval, approved, posted, rejected, and reversed states as applicable.
- **FR-GL-018 (P0):** Posted journal entries shall be immutable; corrections shall use reversals or new adjustment entries.
- **FR-GL-019 (P0):** Record posting user, posting timestamp, approval history, source identity, and audit metadata.
- **FR-GL-020 (P0):** Posting shall be atomic: either all ledger effects commit or none do.
- **FR-GL-021 (P1):** Support journal templates and saved line patterns.
- **FR-GL-022 (P1):** Support bulk journal import with preview, validation, error reporting, and commit.
- **FR-GL-023 (P1):** Support scheduled and recurring journals with generation preview and duplicate prevention.
- **FR-GL-024 (P1):** Support automatic reversal on a specified future date.
- **FR-GL-025 (P1):** Support attachments and evidence references at header and line level.
- **FR-GL-026 (P1):** Support journal inquiry by account, source, date, user, dimension, reference, and status.

### 4.1.3 Ledger, balances, and trial balance

- **FR-GL-027 (P0):** Generate account activity from posted journal lines.
- **FR-GL-028 (P0):** Generate opening, period movement, debit, credit, and closing balances.
- **FR-GL-029 (P0):** Generate trial balance by entity and accounting period.
- **FR-GL-030 (P0):** Provide drill-down from trial balance to account activity, journal entry, source transaction, and evidence.
- **FR-GL-031 (P0):** Ensure reports exclude unposted entries unless the report explicitly identifies them as drafts or forecasts.
- **FR-GL-032 (P1):** Support comparative trial balances and period-to-date/year-to-date views.
- **FR-GL-033 (P1):** Support dimension-filtered ledger and trial balance.
- **FR-GL-034 (P1):** Support balance snapshots or materialized projections only as rebuildable performance optimizations; the posted journal ledger remains authoritative.
- **FR-GL-035 (P1):** Provide control totals to detect imbalance or corruption.

### 4.1.4 Accounting periods and close

- **FR-GL-036 (P0):** Configure fiscal years and accounting periods per legal entity.
- **FR-GL-037 (P0):** Support open, soft-close, and closed period states.
- **FR-GL-038 (P0):** Prevent posting to closed periods except through a privileged, audited reopening or adjustment policy.
- **FR-GL-039 (P0):** Provide a period close checklist with completion status, owner, reviewer, and evidence.
- **FR-GL-040 (P0):** Identify unposted journals, unreconciled control accounts, pending approvals, incomplete bank reconciliations, and other close blockers.
- **FR-GL-041 (P0, v0.2):** Support controlled period reopening with reason, authorization, and audit record.
- **FR-GL-042 (P0, v0.2):** Support year-end closing and opening balance carryforward.
- **FR-GL-043 (P1):** Preserve prior-period reports and close snapshots.
- **FR-GL-044 (P1):** Support adjustment periods if required by the approved accounting policy.

### 4.1.5 Dimensions and allocations

- **FR-GL-045 (P1):** Support branch, department, cost center, project, location, and configurable dimensions.
- **FR-GL-046 (P1):** Configure mandatory dimensions by account, journal type, or transaction source.
- **FR-GL-047 (P1):** Support allocation templates for shared costs.
- **FR-GL-048 (P1):** Support allocation bases such as fixed percentage, headcount, floor area, usage, or manually supplied drivers.
- **FR-GL-049 (P1):** Validate that allocation totals reconcile to the source amount.
- **FR-GL-050 (P1):** Preserve allocation calculation inputs and generated journal references.

## 4.2 Accounts payable

### 4.2.1 Supplier master and bills

- **FR-AP-001 (P1):** Maintain supplier records, contacts, addresses, tax identifiers, payment terms, currency, and status.
- **FR-AP-002 (P1):** Support supplier bills, credit notes, debit notes, advances, and other approved AP documents.
- **FR-AP-003 (P1):** Capture supplier invoice number/date, due date, entity, line descriptions, quantities, unit costs, tax treatment, and attachments.
- **FR-AP-004 (P1):** Detect potential duplicate bills using supplier, invoice number, date, amount, and other configurable signals.
- **FR-AP-005 (P1):** Support bill approval, rejection, dispute, hold, and posting workflows.
- **FR-AP-006 (P1):** Support bill line coding to GL accounts and dimensions.
- **FR-AP-007 (P1):** Support purchase order and receipt matching as an optional integrated workflow.
- **FR-AP-008 (P1):** Support partial bills, partial receipts, and matching tolerances.
- **FR-AP-009 (P1):** Generate AP subledger entries and reconcile supplier balances to AP control accounts.
- **FR-AP-010 (P1):** Support supplier statements and reconciliation.

### 4.2.2 Payments and aging

- **FR-AP-011 (P1):** Record payment proposals, payment approvals, payment batches, payment methods, and payment references.
- **FR-AP-012 (P1):** Support partial payments and allocation across multiple supplier bills.
- **FR-AP-013 (P1):** Support supplier advances and application against future bills.
- **FR-AP-014 (P1):** Support payment cancellation, void, and reversal workflows.
- **FR-AP-015 (P1):** Generate AP aging by supplier, due date, currency, entity, and period.
- **FR-AP-016 (P1):** Support payment scheduling and cash requirement reports.
- **FR-AP-017 (P1):** Distinguish payment initiation, approval, bank release, settlement, and accounting recognition states.
- **FR-AP-018 (P1):** Support withholding tax calculations and certificate tracking subject to validated tax rules.

## 4.3 Accounts receivable

### 4.3.1 Customer and invoicing

- **FR-AR-001 (P1):** Maintain customer master records, addresses, tax identifiers, payment terms, credit limits, and status.
- **FR-AR-002 (P1):** Create customer invoices, debit notes, credit notes, advances, and adjustments.
- **FR-AR-003 (P1):** Capture invoice dates, due dates, line descriptions, quantity, unit price, discounts, tax codes, currency, and supporting evidence.
- **FR-AR-004 (P1):** Support approval, posting, issuance, cancellation, and credit-control workflows.
- **FR-AR-005 (P1):** Support partial invoicing, progress billing, and milestone billing where enabled.
- **FR-AR-006 (P1):** Support customer deposits and advances.
- **FR-AR-007 (P1):** Support invoice-level and line-level revenue account/dimension mapping.
- **FR-AR-008 (P1):** Preserve the distinction between invoice issuance and revenue recognition where the applicable accounting policy requires it.

### 4.3.2 Collections and aging

- **FR-AR-009 (P1):** Record receipts by cash, bank, cheque, electronic transfer, or configured method.
- **FR-AR-010 (P1):** Allocate receipts to one or more invoices.
- **FR-AR-011 (P1):** Support unapplied receipts, overpayments, refunds, and write-offs.
- **FR-AR-012 (P1):** Support withholding tax credits on customer collections where applicable.
- **FR-AR-013 (P1):** Generate AR aging and collection reports.
- **FR-AR-014 (P1):** Reconcile customer subledger balances to AR control accounts.
- **FR-AR-015 (P1):** Support collection follow-ups and dispute tracking.

## 4.4 Cash, bank, and treasury

- **FR-CB-001 (P1):** Maintain cash accounts, bank accounts, account currency, bank identifiers, and opening balances.
- **FR-CB-002 (P1):** Record cash receipts, disbursements, transfers, deposits, withdrawals, and bank charges.
- **FR-CB-003 (P1):** Support petty cash funds, replenishments, liquidations, and custodian accountability.
- **FR-CB-004 (P1):** Import bank statements through supported formats with mapping and validation.
- **FR-CB-005 (P1):** Match bank statement lines to ledger transactions using configurable rules and manual review.
- **FR-CB-006 (P1):** Support partial matches, grouped matches, bank fees, interest, and timing differences.
- **FR-CB-007 (P1):** Generate bank reconciliation statements and unresolved-item reports.
- **FR-CB-008 (P1):** Prevent duplicate bank statement imports and duplicate transaction matching.
- **FR-CB-009 (P1):** Support cash position and forecast reports.
- **FR-CB-010 (P1):** Enforce maker-checker approval for sensitive payment and bank-account changes.

## 4.5 Fixed assets

- **FR-FA-001 (P1):** Maintain a fixed asset register with asset ID, description, category, location, custodian, acquisition date, in-service date, cost, residual value, useful life, and status.
- **FR-FA-002 (P1):** Support acquisition, capitalization, construction-in-progress transfer, and asset componentization where required.
- **FR-FA-003 (P1):** Support configurable depreciation methods and conventions subject to accounting policy.
- **FR-FA-004 (P1):** Calculate and generate depreciation journals by period.
- **FR-FA-005 (P1):** Support impairment, revaluation, transfer, retirement, and disposal workflows where applicable.
- **FR-FA-006 (P1):** Maintain book value and depreciation history.
- **FR-FA-007 (P1):** Support separate book and tax depreciation schedules.
- **FR-FA-008 (P1):** Reconcile fixed asset register totals to GL control accounts.
- **FR-FA-009 (P2):** Support asset tagging, barcode/QR identification, and physical verification.

## 4.6 Tax accounting and Philippine compliance

Tax functionality must be treated as a versioned compliance product, not a static collection of hardcoded rates.

### 4.6.1 Tax engine

- **FR-TAX-001 (P1):** Maintain tax codes, tax types, tax rates, effective dates, jurisdiction, and applicability rules.
- **FR-TAX-002 (P1):** Support VAT, percentage tax, withholding tax, income tax, and other configured taxes relevant to supported taxpayers.
- **FR-TAX-003 (P1):** Support input/output tax classification and tax-account mapping.
- **FR-TAX-004 (P1):** Support tax-inclusive and tax-exclusive transaction pricing.
- **FR-TAX-005 (P1):** Maintain tax computation details and source values used to calculate tax.
- **FR-TAX-006 (P1):** Support tax adjustments, exemptions, zero-rated and other special treatments only where eligibility and rules are validated.
- **FR-TAX-007 (P1):** Maintain separate tax books or tax adjustment layers where book and tax treatment differ.
- **FR-TAX-008 (P1):** Reconcile tax subledgers to GL tax control accounts.
- **FR-TAX-009 (P1):** Preserve tax rule version and effective date used for every calculation.
- **FR-TAX-010 (P1):** Prevent unapproved or expired tax rule configurations from silently being used for new periods.

### 4.6.2 Philippine tax and regulatory support

- **FR-TAX-011 (P1):** Maintain taxpayer profile and registration settings required for applicable BIR reporting.
- **FR-TAX-012 (P1):** Provide configurable preparation support for applicable VAT, percentage tax, withholding, and income tax returns.
- **FR-TAX-013 (P1):** Support withholding tax payable/receivable ledgers and certificate tracking, including relevant BIR forms such as 2307 and 2306 where applicable.
- **FR-TAX-014 (P1):** Support tax remittance scheduling, payment recording, and reconciliation.
- **FR-TAX-015 (P1):** Provide a compliance calendar with filing/payment obligations, owners, due dates, status, and evidence.
- **FR-TAX-016 (P1):** Support tax data exports and workpapers for accountant review.
- **FR-TAX-017 (P1):** Maintain versioned forms, mappings, filing rules, and deadlines.
- **FR-TAX-018 (P1, VALIDATION_REQUIRED):** Confirm applicability and implementation details for BIR forms and schedules against current official rules before release.
- **FR-TAX-019 (P1, VALIDATION_REQUIRED):** Confirm relevant SEC, local government, and other statutory reporting requirements for each supported entity type.
- **FR-TAX-020 (P1):** Do not represent a generated return as filed unless filing confirmation is explicitly captured.
Added 2026-12-11 from research (all VALIDATION_REQUIRED). Basis: S = secondary sources; L = enacted text of the statute read on lawphil.net, later amendments and BIR rules not checked.

- **FR-TAX-021 (P1):** Recognise output VAT on sales of goods and of services on the accrual basis at invoicing, not collection (RA 11976 as reported, S). One "invoice" replaces the sales invoice and official receipt (S).
- **FR-TAX-022 (P1):** Support deducting output VAT on receivables left uncollected after the agreed period, and adding it back on recovery. Conditions: VAT already paid and not claimed as a bad debt (RA 11976 sec. 19, L).
- **FR-TAX-023 (P1):** Support input VAT conditions and the treatment of input VAT tied to exempt sales (S).
- **FR-TAX-024 (P1):** Hold corporate income tax rules as dated data: 20 percent where net taxable income is at most 5 million pesos and total assets, excluding the land used for office, plant and equipment, are at most 100 million, otherwise 25 percent (RA 11534 sec. 6, L); minimum corporate income tax of 2 percent of gross income from the fourth taxable year after operations began (L); loss carry-over; registered-enterprise regimes (S).
- **FR-TAX-025 (P1):** Hold withholding rates and codes as dated data, including Top Withholding Agent rates (RR 24-2025: 1 percent goods, 2 percent services, 0.5 percent in listed cases, S).
- **FR-TAX-026 (P1):** Customer invoices show creditable withholding tax as a separate line (RR 6-2026, reported effective 2026-10-16, S).
- **FR-TAX-027 (P0, applies now):** Keep books, records and supporting documents at least 5 years from the filing deadline, or from filing if late, and longer while an audit, protest or claim is open (RA 11976 as reported, S). Nothing is purged before then. Other laws may require longer.
- **FR-TAX-028 (P1):** Apply the reduced penalty rules for micro and small taxpayers only as recorded rules, never as a reason to relax a reminder (S).
- **FR-TAX-029 (P1, decision DEC-039):** Electronic invoicing and sales reporting to the BIR system. First-wave taxpayers (large taxpayers, non-micro e-commerce sellers, and users of computerized accounting or invoicing software able to issue e-invoices) are reported to have until 2026-12-31 to issue e-invoices (RR 11-2025, RR 26-2025, S). Not verified against the regulations.
- **FR-TAX-030 (P1):** Record the registration status of the computerized accounting system itself (books registration, any BIR acknowledgement or permit). Requirements not yet researched.
- **FR-TAX-031 (P0, VALIDATION_REQUIRED; owner, 2026-12-11):** Exported spreadsheets and PDFs must follow the official format the government mandates for each report or form. Identify the governing issuance and layout per export, and have a tax practitioner accept it before real books go in.

Potential BIR coverage to assess includes 1601-C, 0619-E/F, 1601-EQ/FQ, 1604-CF/E, 2316, 2307, 2306, 2550Q, 2551Q, 1702Q, 1702-RT/EX/MX, 1701Q, 1701, 1701A, and 0605. This is a planning inventory only; current applicability, form names, versions, due dates, rates, and filing methods require official-source and CPA validation.

Other bodies and obligations to assess include SEC, relevant LGUs, SSS, PhilHealth, Pag-IBIG, and applicable professional/accounting regulatory requirements. The product must not assume every entity is subject to every obligation.

The working list of filings is `FILING_CATALOGUE.md`.

### 4.6.3 Compliance calendar and filing reminders

Added 2026-12-11 at the owner's request. These elaborate FR-TAX-015 and do not depend on the tax engine. Offsets and other defaults are PROPOSED.

**Calendar**

- **FR-CAL-001 (P1):** Maintain a versioned catalogue of government filings and payments for all agencies (not only BIR): agency, form, applicability rule, frequency (monthly, quarterly, annual, per event), due-date rule, filing channel, source issuance and verification date.
- **FR-CAL-002 (P1):** Maintain a compliance profile per legal entity (entity type, tax registration, fiscal year end, employer status and numbers, locations, industry, registrations) and derive from it which filings apply. A user with permission can add, or exclude with a recorded reason, any filing, including one not in the catalogue.
- **FR-CAL-003 (P1):** Generate each obligation per period with its due date, owner, backup, status (upcoming, in preparation, filed, paid, not applicable, overdue) and evidence. Filing and payment are separate steps where both exist. Per-event filings are created from a recorded event.
- **FR-CAL-004 (P1, VALIDATION_REQUIRED):** A due-date rule is used only after verification against the agency's issuance. Unverified filings appear visibly marked as unverified and are never shown as complete coverage.
- **FR-CAL-005 (P1):** Due dates follow the filing's own rule for weekends, holidays, filer group, employer number or name, and fiscal year end. An official extension can be entered, with its source, and moves open obligations and their reminders.
- **FR-CAL-006 (P1):** A change to the catalogue or profile does not alter filed obligations; changes to open ones are recorded and the owner is told.

**Reminders**

- **FR-NTF-001 (P1):** Send reminders for every open obligation at configurable offsets before the due date and on the day. Default: 30, 14, 7, 3 and 1 days before, and the day itself.
- **FR-NTF-002 (P1):** Offsets, repeat frequency, send time (Asia/Manila), channels and recipients are configurable per legal entity with an override per filing. A single offset or any set of offsets is allowed. When an obligation is created inside an offset, one reminder is sent at once instead of the missed ones.
- **FR-NTF-003 (P1):** After the due date, repeat daily until completed or marked not applicable, and escalate to the backup after a configurable number of days.
- **FR-NTF-004 (P1):** Channels at launch: in-app and email. Messages carry no amounts, taxpayer numbers or employee data; they link to the signed-in page.
- **FR-NTF-005 (P1):** Reminders stop only when completion evidence (confirmation or receipt reference, date, who) or a not-applicable reason is recorded. Generating a form does not stop them (FR-TAX-020).
- **FR-NTF-006 (P1):** Each reminder (obligation, offset, channel, recipient) is sent at most once even when the job reruns or runs twice. Missed runs are caught up. Failed sends are retried, visible and alerted; delivery history is kept.
- **FR-NTF-007 (P1):** Turning off reminders for a filing requires permission and a reason, is audited, and remains visible on the calendar.

**Acceptance criteria**

- Given offsets of 7 and 1 days and the day itself, and a due date, exactly three reminders are sent per recipient and channel, on those dates, even if the job runs twice each day.
- Given an obligation marked filed with evidence, no later reminder is sent.
- Given an extension is entered, unsent reminders follow the new date and sent ones remain in history.
- Given a non-VAT entity with no employees, no VAT or employer filings are generated.
- Given a user without access to an entity, they receive none of its reminders and cannot see its calendar.

## 4.7 Payroll accounting

The accounting system is not required to replace HRIS payroll calculation. It must consume approved payroll data and create accounting records under validated policy.

- **FR-PAY-001 (P1):** Support native payroll journal entry input for standalone customers without HRIS.
- **FR-PAY-002 (P1):** Provide an HRIS payroll integration adapter.
- **FR-PAY-003 (P1):** Import payroll run headers, employee-level summarized figures, deduction classifications, and source references subject to least-privilege data access.
- **FR-PAY-004 (P1):** Treat HRIS `hris_payroll_runs` and `hris_payroll_items` as the documented authoritative payroll source once a run is posted.
- **FR-PAY-005 (P1):** Do not treat HRIS `released` status as proof of bank payment. It currently changes payroll status and creates payslip notifications; payment evidence must come from a separate confirmed disbursement event or bank reconciliation.
- **FR-PAY-006 (P1):** Detect `posted`, `released`, and `voided` transitions and preserve source status/timestamps.
- **FR-PAY-007 (P1):** Prevent duplicate payroll journals using a stable key based on source system, run UUID, and event type. The accounting policy version is stored as data and is **not** part of the uniqueness key; a policy change is applied by supersession (reverse and repost). (v0.2, review PR-022)
- **FR-PAY-008 (P1):** Support reversal of accounting entries when a posted HRIS run is voided, subject to accounting-period controls.
- **FR-PAY-009 (P1):** Preserve employee-level details only where necessary; support summarized journal posting to reduce sensitive data exposure.
- **FR-PAY-010 (P1, VALIDATION_REQUIRED):** Approve the mapping of gross pay, employer contributions, employee deductions, statutory liabilities, net pay payable, loans, cash advances, and other recoveries with a CPA.
- **FR-PAY-011 (P1):** Distinguish a cash advance release (cash-out event) from the subsequent payroll deduction/recovery.
- **FR-PAY-012 (P1):** Support reconciliation of payroll totals to payroll liabilities, disbursements, and statutory remittances.
- **FR-PAY-013 (P1):** Do not expose government identifiers or unnecessary employee personal data to the accounting integration.

Important HRIS source facts:
- Payroll calculations are performed in the browser and snapshotted into the database.
- Once posted, the payroll run and items are the documented system of record.
- `posted` performs payroll validations and stamps related overtime/deduction records.
- `released` creates payslip notifications.
- `voided` reverses HRIS-side payroll effects and is restricted to the newest period first.
- HRIS does not itself post to an accounting ledger.
- The documented first-half run has no statutory/tax amounts; the second-half run carries the month's statutory/tax amounts. Accounting accrual timing therefore requires explicit policy design.

The candidate payroll journal mapping in the HRIS integration document is not an approved policy. It must be reviewed before posting logic is implemented.

## 4.8 Inventory accounting

- **FR-INV-001 (P1):** Support inventory valuation and GL integration for standalone inventory transactions or external inventory systems.
- **FR-INV-002 (P1):** Support inventory asset, cost of sales/consumption, adjustments, write-offs, and variance accounts.
- **FR-INV-003 (P1):** Support configurable costing methods as allowed by the selected accounting framework and policy.
- **FR-INV-004 (P1):** Support inventory receipt, issue, transfer, return, count, and adjustment accounting events.
- **FR-INV-005 (P1):** Reconcile inventory subledger quantities/values to GL balances.
- **FR-INV-006 (P1):** Support goods received not invoiced (GRNI) or equivalent accrual workflows where required by the approved policy.
- **FR-INV-007 (P1):** Preserve source links to operational inventory documents.
- **FR-INV-008 (P2):** Support lot, serial, expiry, and warehouse-level valuation where relevant.

The accounting system need not reproduce Expens.io warehouse operations. It must accept appropriately classified inventory accounting events and validate their financial effect.

## 4.9 Budgets and cost accounting

- **FR-BUD-001 (P1):** Create budgets by entity, period, account, department, branch, cost center, project, and other dimensions.
- **FR-BUD-002 (P1):** Support annual, quarterly, monthly, and custom budget periods.
- **FR-BUD-003 (P1):** Support budget versions, revisions, approval, and locking.
- **FR-BUD-004 (P1):** Compare actual, budget, committed, and forecast values where source data supports each measure.
- **FR-BUD-005 (P1):** Support budget variance reports and drill-down.
- **FR-BUD-006 (P1):** Support configurable spending thresholds and approval warnings.
- **FR-BUD-007 (P2):** Support rolling forecasts and scenario comparisons.

## 4.10 Intercompany and consolidation

- **FR-CON-001 (P2):** Maintain intercompany trading relationships and due-to/due-from mappings.
- **FR-CON-002 (P2):** Generate paired intercompany transactions or matching references where configured.
- **FR-CON-003 (P2):** Reconcile intercompany balances by counterparty and period.
- **FR-CON-004 (P2):** Support elimination journals for consolidation.
- **FR-CON-005 (P2):** Support consolidation COA mapping and reporting currency translation.
- **FR-CON-006 (P2):** Preserve each legal entity's standalone ledger.
- **FR-CON-007 (P2):** Record consolidation adjustments separately from entity-level journals.
- **FR-CON-008 (P2):** Support consolidated and entity-only statements with clear scope labels.

## 4.11 Multi-currency

- **FR-FX-001 (P1):** Support transaction currencies distinct from the entity's functional currency.
- **FR-FX-002 (P1):** Maintain exchange rates with source, date, rate type, and effective period.
- **FR-FX-003 (P0, v0.2 — storage and validation; PHP-only rate=1 behaviour is the minimum):** Store original currency amount, functional currency amount, and applied exchange rate.
- **FR-FX-004 (P1):** Support realized and unrealized foreign exchange gain/loss calculations under approved policy.
- **FR-FX-005 (P1):** Support period-end remeasurement and reversal/settlement workflows.
- **FR-FX-006 (P2):** Support presentation currency translation and consolidation.
- **FR-FX-007 (P0, v0.2):** Use decimal-safe arithmetic and defined rounding policies.
- **FR-FX-008 (P0, v0.2):** Preserve historical rates used for posted transactions.

Expens.io's documented currency enum includes PHP, USD, EUR, JPY, SGD, CNY, and AUD, but its derived schema did not show an FX rate table. Actual currency usage and operational rate sources must be verified before integration mapping.

## 4.12 Financial statements and reporting

- **FR-RPT-001 (P1):** Generate statement of financial position.
- **FR-RPT-002 (P1):** Generate statement of profit or loss and other comprehensive income, as applicable to the reporting framework.
- **FR-RPT-003 (P1):** Generate statement of changes in equity.
- **FR-RPT-004 (P1):** Generate statement of cash flows.
- **FR-RPT-005 (P2, v0.2):** Generate notes and supporting schedules as a later configurable reporting capability.
- **FR-RPT-006 (P1):** Support comparative periods and prior-year comparisons.
- **FR-RPT-007 (P1):** Support monthly, quarterly, annual, and custom reporting ranges.
- **FR-RPT-008 (P1):** Support entity, branch, department, project, cost center, and other dimension filters.
- **FR-RPT-009 (P1):** Provide drill-down from report line to accounts, journal lines, source transaction, and evidence.
- **FR-RPT-010 (P1):** Support export to PDF, XLSX, and CSV where appropriate.
- **FR-RPT-011 (P1):** Record report parameters and generation timestamp for reproducibility.
- **FR-RPT-012 (P1):** Support management reports such as gross margin, expense analysis, budget variance, working capital, and cash position.
- **FR-RPT-013 (P2):** Support configurable report layouts and management reporting packs.
- **FR-RPT-014 (P2):** Support consolidated statements and elimination disclosures.

## 4.13 Documents and evidence

- **FR-DOC-001 (P1):** Attach invoices, receipts, contracts, statements, approvals, tax certificates, and other evidence to accounting records.
- **FR-DOC-002 (P1):** Maintain file metadata, uploader, timestamp, entity, related record, and access classification.
- **FR-DOC-003 (P1):** Support file preview and controlled download.
- **FR-DOC-004 (P1):** Support document categories, tags, search, and retention policies.
- **FR-DOC-005 (P1):** Prevent unauthorized access to confidential attachments.
- **FR-DOC-006 (P2):** Support OCR-assisted extraction with user confirmation and provenance.
- **FR-DOC-007 (P2):** Support duplicate-document detection.
- **FR-DOC-008 (P1):** Preserve document evidence referenced by posted journals and audit records for the applicable retention period.

## 4.14 Approvals and internal controls

- **FR-CTL-001 (P0):** Provide configurable approval workflows for journals, bills, payments, master-data changes, period reopening, and sensitive configuration.
- **FR-CTL-002 (P0):** Support sequential and parallel approval steps.
- **FR-CTL-003 (P0):** Support approval thresholds by amount, entity, account, document type, and dimension.
- **FR-CTL-004 (P0):** Enforce maker-checker separation for configurable sensitive actions.
- **FR-CTL-005 (P0):** Prevent users from approving their own transactions where policy prohibits it.
- **FR-CTL-006 (P0):** Record approver identity, decision, timestamp, comments, and workflow version.
- **FR-CTL-007 (P0):** Support delegation and out-of-office reassignment with audit history.
- **FR-CTL-008 (P1):** Support exception approvals with explicit reason and elevated authorization.
- **FR-CTL-009 (P0):** Enforce permissions server-side; UI visibility is not a security boundary.
- **FR-CTL-010 (P1):** Provide audit-only roles that cannot modify transactions.
- **FR-CTL-011 (P1):** Provide configurable transaction and master-data change monitoring.

## 4.15 Integration management

### General integration requirements

- **FR-INT-001 (P0):** Provide an integration registry with source system, tenant/entity scope, credentials reference, status, configuration, and owner.
- **FR-INT-002 (P0):** Support versioned API contracts.
- **FR-INT-003 (P0):** Support secure inbound APIs and controlled outbound delivery.
- **FR-INT-004 (P0):** Support file-based import/export as a fallback.
- **FR-INT-005 (P0):** Use stable external UUIDs or immutable source identifiers; do not rely on human-readable document numbers as permanent keys.
- **FR-INT-006 (P0):** Maintain source-to-accounting mappings for entities, suppliers, customers, projects, cost centers, categories, currencies, tax codes, and accounts.
- **FR-INT-007 (P0):** Use idempotency keys to prevent duplicate accounting effects.
- **FR-INT-008 (P0):** Store source event identity, source version, payload snapshot or immutable reference, receipt time, processing result, and error information.
- **FR-INT-009 (P0):** Support retry with backoff and dead-letter/error review.
- **FR-INT-010 (P0):** Provide integration reconciliation and unmatched-event reports.
- **FR-INT-011 (P0):** Support event replay only through an idempotent, audited workflow.
- **FR-INT-012 (P0):** Support tombstones, cancellation, deletion, and reversal events.
- **FR-INT-013 (P1):** Support configurable polling schedules and/or event push.
- **FR-INT-014 (P1):** Provide integration health, last successful sync, lag, failed event count, and alerting.
- **FR-INT-015 (P1):** Support sandbox/test connections separate from production.
- **FR-INT-016 (P1):** An integration identity is scoped to explicit legal entities and source systems; access outside that scope is rejected and audited. (v0.2, review PR-006)
- **FR-INT-017 (P1):** Support data minimization and field allowlists for each integration.

### Expens.io adapter

- **FR-INT-EXP-001 (P1):** Integrate with Expens.io without requiring Expens.io for standalone accounting use.
- **FR-INT-EXP-002 (P1):** Consume only approved, documented source events and fields through a deliberate integration boundary.
- **FR-INT-EXP-003 (P1):** Support procurement, PO, receipt, payment, expense, client invoice, and collection events as separately scoped event families.
- **FR-INT-EXP-004 (P1):** Map Expens.io expense categories to accounting GL accounts through an entity-specific mapping table.
- **FR-INT-EXP-005 (P1):** Map Expens.io projects/cost centers to accounting dimensions using stable identifiers.
- **FR-INT-EXP-006 (P1):** Preserve source UUIDs; PO/document numbers may be reused after cancellation and must not be treated as permanent unique keys.
- **FR-INT-EXP-007 (P1):** Reconcile PO approval, receipt, expense creation, and payment events to avoid duplicate recognition.
- **FR-INT-EXP-008 (P1):** Treat candidate accounting mappings as unapproved until CPA-approved.
- **FR-INT-EXP-009 (P1):** Handle `deleted_at`, cancelled states, and immutable auto-generated expense correction patterns explicitly.
- **FR-INT-EXP-010 (P1):** Validate the meaning of `payment_requests.expense_id` where a payment request can cover multiple lines.
- **FR-INT-EXP-011 (P1):** Validate whether client invoice collections are recorded outside the documented `amount_paid` field before designing collection import.
- **FR-INT-EXP-012 (P1):** Reconcile VAT calculations across PO pricing, payment requests, and expense creation; select an authoritative policy and avoid double-counting.
- **FR-INT-EXP-013 (P1):** Support source-side edits and closed-period conflicts through adjustment/reversal workflows, not silent mutation.
- **FR-INT-EXP-014 (P1):** Verify live production schema, RLS, grants, triggers, timestamps, and migrations before implementation.

Existing Expens.io boundary facts:
- It is a Supabase-backed operational/procurement/project-cost system, not a general ledger.
- It has no chart of accounts, journal, or double-entry layer.
- It currently has no documented accounting outbox, external API, webhooks, or integration keys.
- Existing notification queues and Edge Functions provide a possible implementation pattern, but not an accounting integration.
- Human-oriented Excel/PDF exports are not stable machine contracts.
- PO approval currently creates expense rows from ordered quantities before receipt/payment; receipt posting updates inventory and received quantities, and the automatic receipt-to-expense trigger was dropped.
- Expense creation has multiple idempotent paths.
- The accounting event proposals in the integration document require validation.

### HRIS adapter

- **FR-INT-HRIS-001 (P1):** Integrate payroll runs from HRIS using `hris_payroll_runs.id` as the source run identifier.
- **FR-INT-HRIS-002 (P1):** Import posted payroll run totals and the minimum detail required for accounting.
- **FR-INT-HRIS-003 (P1):** Track posted, released, and voided state transitions.
- **FR-INT-HRIS-004 (P1):** Use a dedicated read-only view/RPC or an outbox/event contract with least privilege; do not expose a service-role key in browser code.
- **FR-INT-HRIS-005 (P1):** Do not write accounting data into HRIS tables.
- **FR-INT-HRIS-006 (P1):** Ledg.io uses its own database project. Integration objects placed in a source project are limited to a versioned read-only view schema and role, owned and reviewed by the source application. (v0.2, ADR-030)
- **FR-INT-HRIS-007 (P1):** Minimize employee PII; government identifiers should not be transferred unless there is a justified, approved requirement.
- **FR-INT-HRIS-008 (P1):** Distinguish payroll liability recognition, payslip release, actual payment, and statutory remittance.
- **FR-INT-HRIS-009 (P1):** Process voided runs as accounting reversals and respect the source's newest-period-first void restriction.
- **FR-INT-HRIS-010 (P1):** Reconcile payroll gross, deductions, employer contributions, net pay, and deduction recoveries to imported totals.
- **FR-INT-HRIS-011 (P1):** Confirm the ownership and schedule for SSS, PhilHealth, Pag-IBIG, and BIR remittances.
- **FR-INT-HRIS-012 (P1):** Normalize department/cost-center references before relying on HRIS department text as a financial dimension.

### Generic ERP integration

- **FR-INT-GEN-001 (P1):** Provide documented REST API contracts for external systems.
- **FR-INT-GEN-002 (P1):** Support API authentication, scoped credentials, rotation, revocation, and audit.
- **FR-INT-GEN-003 (P1):** Support import mapping and validation for generic CSV/XLSX data.
- **FR-INT-GEN-004 (P1):** Provide integration SDK/examples and sandbox documentation as a later capability.
- **FR-INT-GEN-005 (P1):** Support versioned event schemas and backward-compatible contract evolution.
- **FR-INT-GEN-006 (P1):** Provide webhooks or outbound events with delivery guarantees and retry semantics.
- **FR-INT-GEN-007 (P1):** Provide external source reconciliation by source ID, accounting status, and posting reference.

## 4.16 Search, administration, and usability

- **FR-UX-001 (P1):** Provide global search for transactions, accounts, counterparties, references, and documents subject to access rights.
- **FR-UX-002 (P1):** Provide configurable dashboards by user role.
- **FR-UX-003 (P1):** Provide clear draft, approval, posted, reversed, failed, and reconciled status indicators.
- **FR-UX-004 (P1):** Provide contextual validation messages and actionable error explanations.
- **FR-UX-005 (P1):** Preserve filters, sort order, and report parameters where appropriate.
- **FR-UX-006 (P1):** Support keyboard-accessible forms and workflows.
- **FR-UX-007 (P1):** Support responsive layouts for common desktop and tablet workflows.
- **FR-UX-008 (P1):** Provide onboarding and guided configuration for entity setup, COA, fiscal calendar, users, and opening balances.
- **FR-UX-009 (P1):** Provide import previews and clear row-level error reports.
- **FR-UX-010 (P1):** Make irreversible or high-impact actions explicit and require confirmation and authorization.

---

# 5. Industry extensions

The core accounting engine must remain industry-neutral. Industry modules add specialized source transactions, dimensions, workflows, and accounting policy support; they must not fork the ledger engine.

## 5.1 Construction

- **FR-IND-CON-001 (P2):** Support project/job costing by contract, project, phase, cost code, and cost type.
- **FR-IND-CON-002 (P2):** Support committed cost, actual cost, estimate-to-complete, and estimate-at-completion reporting.
- **FR-IND-CON-003 (P2):** Support work in progress and construction-in-progress accounting.
- **FR-IND-CON-004 (P2):** Support contract assets/liabilities and progress billing.
- **FR-IND-CON-005 (P2):** Support retention receivable/payable tracking.
- **FR-IND-CON-006 (P2):** Support subcontractor billing, advances, and retention.
- **FR-IND-CON-007 (P2):** Support revenue recognition workflows under the applicable standard and approved policy.
- **FR-IND-CON-008 (P2):** Import project costs and procurement data from Expens.io.
- **FR-IND-CON-009 (P2):** Reconcile project cost ledgers to GL.

## 5.2 Retail

- Inventory valuation, sales, returns, discounts, promotions, POS settlement, payment fees, and shrinkage accounting.
- Integration with POS and e-commerce systems.
- Sales tax/VAT mapping and settlement reconciliation.

## 5.3 Manufacturing

- Raw materials, work in progress, finished goods, production overhead, standard/actual costing, and production variances.
- Inventory movement and valuation reconciliation.
- Production order cost roll-up.

## 5.4 Professional services

- Time and expense billing, unbilled revenue, retainers, deferred revenue, project profitability, and utilization reporting.

## 5.5 Real estate

- Property-level accounting, rent receivables, tenant deposits, lease accounting, service charges, and property operating cost reporting.

## 5.6 Hospitality

- Room, food and beverage, ancillary revenue, inventory consumption, deposits, commissions, and daily revenue reconciliation.

## 5.7 Logistics

- Freight revenue/cost, fleet, fuel, maintenance, subcontracted transport, shipment-level cost allocation, and operational-system integration.

---

# 6. Non-functional requirements

The values below are **proposed initial service objectives**, not measured current performance or contractual guarantees. They must be load-tested and adjusted before production commitments.

## 6.1 Performance

- **NFR-PERF-001 (P1, PROPOSED):** Common interactive reads should complete within 2 seconds at the 95th percentile under the agreed baseline workload.
- **NFR-PERF-002 (P1, PROPOSED):** Common transaction saves and validation requests should complete within 3 seconds at the 95th percentile, excluding external dependencies.
- **NFR-PERF-003 (P1):** Long-running reports and imports shall run asynchronously with visible progress and result retrieval.
- **NFR-PERF-004 (P1):** Pagination and filtering shall be server-side for large datasets.
- **NFR-PERF-005 (P1):** Ledger reports shall use indexed queries and rebuildable projections where necessary without changing ledger authority.
- **NFR-PERF-006 (P1):** Bulk imports shall support chunking, resumability, and row-level validation.
- **NFR-PERF-007 (P1):** Performance tests shall include realistic multi-year journal volumes and concurrent users.

## 6.2 Availability and reliability

- **NFR-REL-001 (P1, PROPOSED):** Target 99.5% monthly application availability for the initial production service, excluding planned maintenance and third-party outages.
- **NFR-REL-002 (P1):** Financial posting must be atomic and safe under retries.
- **NFR-REL-003 (P1):** Background jobs shall be durable, retryable, observable, and idempotent.
- **NFR-REL-004 (P1):** Failed integration events shall remain inspectable and recoverable.
- **NFR-REL-005 (P1):** The system shall detect and alert on failed posting, imbalance, stuck jobs, and reconciliation exceptions.
- **NFR-REL-006 (P1):** No client-side network retry may create duplicate financial effects.
- **NFR-REL-007 (P1):** Application restart or worker failure shall not lose committed journal data or queued integration events.

## 6.3 Data integrity and accounting correctness

- **NFR-DATA-001 (P0):** All monetary calculations shall use fixed-precision decimal types; binary floating-point shall not be used for authoritative accounting values.
- **NFR-DATA-002 (P0):** Currency precision and rounding rules shall be explicit and currency-aware.
- **NFR-DATA-003 (P0):** Posted journals shall balance in functional currency.
- **NFR-DATA-004 (P0):** Posting and ledger effects shall occur in a single database transaction or equivalent atomic boundary.
- **NFR-DATA-005 (P0):** Posted journal lines shall not be updated or deleted through normal application operations.
- **NFR-DATA-006 (P0):** Every posted line shall be traceable to its journal header and source or documented manual origin.
- **NFR-DATA-007 (P0):** External source events shall be idempotent.
- **NFR-DATA-008 (P0):** Subledger control totals shall be reconcilable to GL control accounts.
- **NFR-DATA-009 (P1):** Referential integrity shall be enforced through database constraints where practical.
- **NFR-DATA-010 (P1):** Cached balances and reporting projections shall be rebuildable from posted source journals.
- **NFR-DATA-011 (P1):** All date/time values shall distinguish business date, accounting date, and system timestamp where relevant.
- **NFR-DATA-012 (P1):** Changes to accounting policy or mapping shall be versioned and shall not silently rewrite historical postings.

## 6.4 Security

- **NFR-SEC-001 (P0):** Enforce server-side authorization for every protected operation.
- **NFR-SEC-002 (P0):** Apply least privilege to users, service identities, and integrations.
- **NFR-SEC-003 (P0):** Never expose database service-role credentials or privileged secrets to browser clients.
- **NFR-SEC-004 (P0):** Encrypt data in transit and at rest using platform-supported controls.
- **NFR-SEC-005 (P0):** Support MFA for privileged users, subject to selected identity provider capability.
- **NFR-SEC-006 (P0):** Support role-based access control with legal-entity and dimension scope.
- **NFR-SEC-007 (P0):** Protect sensitive tax, bank, payroll, and personal information through field-level access and masking.
- **NFR-SEC-008 (P0):** Record security-relevant actions and administrative changes.
- **NFR-SEC-009 (P1):** Support credential rotation, revocation, and secret expiration policies.
- **NFR-SEC-010 (P1):** Apply rate limits and abuse controls to public and integration endpoints.
- **NFR-SEC-011 (P1):** Conduct dependency, vulnerability, and security configuration scanning.
- **NFR-SEC-012 (P1):** Perform security testing before production release and after material authorization changes.

## 6.5 Privacy and data protection

- **NFR-PRIV-001 (P0):** Collect and process only personal data required for defined accounting purposes.
- **NFR-PRIV-002 (P0):** Restrict payroll and government identifier access to authorized roles.
- **NFR-PRIV-003 (P1):** Define retention, archival, legal hold, and secure deletion policies.
- **NFR-PRIV-004 (P1):** Record access to highly sensitive data where technically feasible.
- **NFR-PRIV-005 (P1):** Document data flows to Expens.io, HRIS, and third parties.
- **NFR-PRIV-006 (P1, VALIDATION_REQUIRED):** Review privacy notices, lawful basis, data processing agreements, cross-border transfer, and retention obligations under applicable Philippine and international privacy laws.

## 6.6 Auditability and traceability

- **NFR-AUD-001 (P0):** Maintain an append-only audit trail for posting, approvals, reversals, configuration changes, and access-control changes.
- **NFR-AUD-002 (P0):** Audit records shall identify actor, action, timestamp, entity, affected record, and correlation/source reference.
- **NFR-AUD-003 (P0):** Record before/after values for material changes where appropriate and safe.
- **NFR-AUD-004 (P0):** Do not allow normal administrators to silently alter or delete financial audit history.
- **NFR-AUD-005 (P1):** Support audit export and evidence packages.
- **NFR-AUD-006 (P1):** Preserve source payload snapshots or cryptographically verifiable references for imported financial events.

## 6.7 Scalability

- **NFR-SCALE-001 (P1):** Support growth in entities, users, journals, attachments, and integrations without changing core accounting semantics.
- **NFR-SCALE-002 (P1):** Use pagination, indexing, partitioning, and archival strategies based on measured data volumes.
- **NFR-SCALE-003 (P1):** Separate background processing from interactive request paths.
- **NFR-SCALE-004 (P1):** Avoid premature microservice decomposition; preserve clear module boundaries in the initial modular monolith.

## 6.8 Maintainability and extensibility

- **NFR-MAINT-001 (P0):** Separate domain logic, application services, persistence, integration adapters, and presentation layers.
- **NFR-MAINT-002 (P0):** Centralize posting rules and accounting validation in a trusted server-side accounting engine.
- **NFR-MAINT-003 (P1):** Use versioned APIs and database migrations.
- **NFR-MAINT-004 (P1):** Maintain automated tests for accounting invariants and critical workflows.
- **NFR-MAINT-005 (P1):** Document module contracts, event schemas, accounting policies, and operational runbooks.
- **NFR-MAINT-006 (P1):** Industry extensions shall use documented extension points and must not fork the core ledger.
- **NFR-MAINT-007 (P1):** Support feature flags for controlled rollout of incomplete or tenant-specific capabilities.

## 6.9 Usability and accessibility

- **NFR-UX-001 (P1):** Use consistent terminology and explain accounting-specific errors in actionable language.
- **NFR-UX-002 (P1):** Distinguish drafts, approvals, posted records, reversals, and reconciled states visually and semantically.
- **NFR-UX-003 (P1):** Support keyboard navigation and screen-reader-compatible form labels and status messages.
- **NFR-UX-004 (P1):** Target WCAG 2.2 AA for core user workflows, subject to formal accessibility testing.
- **NFR-UX-005 (P1):** Provide confirmation for destructive or high-impact actions.
- **NFR-UX-006 (P1):** Avoid requiring users to understand database identifiers or integration internals to complete normal accounting work.

## 6.10 Backup, disaster recovery, and continuity

- **NFR-DR-001 (P0):** Define automated backup frequency and retention before production onboarding.
- **NFR-DR-002 (P0):** Test restoration, not merely backup creation.
- **NFR-DR-003 (P1, PROPOSED):** Initial target RPO no greater than 24 hours and RTO no greater than 8 hours; refine based on customer criticality and infrastructure.
- **NFR-DR-004 (P1):** Maintain documented incident response and recovery runbooks.
- **NFR-DR-005 (P1):** Ensure recovery restores ledger, audit, documents, integration inbox/outbox, and configuration consistently.
- **NFR-DR-006 (P1):** Conduct periodic recovery exercises and record outcomes.

## 6.11 Observability and operations

- **NFR-OBS-001 (P1):** Provide structured application and worker logs with correlation IDs.
- **NFR-OBS-002 (P1):** Monitor API latency, error rates, database health, job queues, integration lag, and failed postings.
- **NFR-OBS-003 (P1):** Alert on financial integrity exceptions and operational failures.
- **NFR-OBS-004 (P1):** Avoid logging secrets, full payment credentials, or unnecessary personal data.
- **NFR-OBS-005 (P1):** Provide tenant-level operational health dashboards for authorized operators.
- **NFR-OBS-006 (P1):** Maintain runbooks for common failures, replay, reconciliation, and recovery.

## 6.12 Portability and interoperability

- **NFR-PORT-001 (P1):** Support export of core accounting records in documented machine-readable formats.
- **NFR-PORT-002 (P1):** Document APIs and data contracts.
- **NFR-PORT-003 (P1):** Avoid proprietary-only storage of customer accounting data.
- **NFR-PORT-004 (P1):** Provide controlled customer data export and offboarding processes.

---

# 7. Architecture baseline

## 7.1 Architectural decisions

- **ARCH-001 (CONFIRMED):** Begin with a modular monolith rather than microservices.
- **ARCH-002 (CONFIRMED):** Use PostgreSQL as the primary relational database.
- **ARCH-003 (CONFIRMED, v0.2):** Use React + TypeScript built with Vite as a static single-page application with a typed client generated from the API's OpenAPI document. See ADR-005.
- **ARCH-004 (PROPOSED):** Keep authoritative accounting calculations, validation, approval enforcement, and posting on trusted server-side services.
- **ARCH-005 (PROPOSED):** Use versioned REST APIs for application and external integration contracts.
- **ARCH-006 (PROPOSED):** Use durable background jobs for imports, exports, report generation, event delivery, and reconciliation.
- **ARCH-007 (PROPOSED):** Use transactional outbox/inbox patterns for reliable integration.
- **ARCH-008 (PROPOSED):** Use object storage for evidence files, with metadata and access controls in PostgreSQL.
- **ARCH-009 (PROPOSED):** Use decimal/numeric database types for monetary values.
- **ARCH-010 (CONFIRMED, v0.2):** Keep customer-specific deployments isolated while using a common product codebase and migration strategy.

## 7.2 Logical modules

1. Identity and access management.
2. Tenant and organization administration.
3. Accounting configuration and policy.
4. General ledger and journal engine.
5. Subledger framework.
6. Accounts payable.
7. Accounts receivable.
8. Cash and bank.
9. Fixed assets.
10. Tax and compliance.
11. Payroll accounting.
12. Inventory accounting.
13. Budgeting and cost accounting.
14. Intercompany and consolidation.
15. Reporting and analytics.
16. Documents and evidence.
17. Workflow and approvals.
18. Integration management.
19. Audit and observability.
20. Industry extensions.

Modules may share the same database initially, but they must expose explicit service/domain boundaries and must not bypass the posting engine.

## 7.3 Posting pipeline

Proposed canonical pipeline:

1. Receive native command or external source event.
2. Authenticate actor/source and authorize entity scope.
3. Validate idempotency key and source identity.
4. Normalize source data and resolve mappings.
5. Validate accounting date and period state.
6. Resolve policy version, account mapping, tax mapping, currency, and dimensions.
7. Build draft accounting transaction or journal.
8. Run domain validations and balancing checks.
9. Apply approval requirements.
10. Post in an atomic database transaction.
11. Persist immutable journal lines and source links.
12. Write audit record and integration processing result.
13. Publish downstream event through transactional outbox.
14. Update rebuildable projections and reports asynchronously.

No integration adapter may insert directly into posted journal tables outside the trusted posting service/database boundary.

## 7.4 Core data concepts

The following are conceptual entities, not a finalized physical schema:

- TenantDeployment
- Organization
- LegalEntity
- Branch
- Department
- CostCenter
- Project
- DimensionDefinition / DimensionValue
- User / Role / Permission / AccessScope
- AccountingFramework / AccountingPolicy / PolicyVersion
- FiscalYear / AccountingPeriod
- Currency / ExchangeRate
- ChartOfAccount / Account
- Journal / JournalLine
- JournalApproval / ApprovalWorkflow
- LedgerProjection / AccountBalanceSnapshot
- Customer / Supplier
- APBill / APPayment / APAllocation
- ARInvoice / ARReceipt / ARAllocation
- CashAccount / BankAccount / BankStatement / BankStatementLine / Reconciliation
- FixedAsset / DepreciationSchedule / AssetEvent
- TaxCode / TaxRuleVersion / TaxTransaction / TaxReturnWorkpaper
- Budget / BudgetLine / BudgetVersion
- IntercompanyRelationship / IntercompanyTransaction / EliminationJournal
- SourceSystem / IntegrationConnection / ExternalIdMapping
- IntegrationInboxEvent / IntegrationOutboxEvent / SyncRun
- SourceDocument / Attachment
- AuditEvent
- CloseChecklist / CloseTask

The physical schema must be designed after domain workflows, invariants, and access patterns are validated.

## 7.5 Core data integrity rules

- Monetary values use fixed precision (`NUMERIC` or equivalent), never floating point.
- Posted journal lines are immutable.
- Journal header and lines post atomically.
- Total debits equal total credits in functional currency.
- Foreign currency amount, functional amount, exchange rate, and rounding details are preserved.
- Every posted transaction has a unique internal ID and traceable source.
- Source document numbers are not assumed to be globally unique.
- External event processing is idempotent.
- Reversal references the original journal and does not erase it.
- Period close rules are enforced server-side.
- Subledger control balances reconcile to GL.
- Cached balances can be rebuilt from posted journal lines.
- Audit history is append-only under normal application access.

## 7.6 Integration architecture

Preferred target:
- **Inbox:** captures incoming events with source identity, idempotency key, payload/reference, received timestamp, and processing status.
- **Adapter:** translates external data into canonical internal commands.
- **Mapping layer:** maps source identifiers and classifications to accounting entities.
- **Posting engine:** validates and posts accounting transactions.
- **Outbox:** records outbound events in the same transaction as the business change.
- **Dispatcher:** delivers events with retries, backoff, and dead-letter handling.
- **Reconciliation:** compares source totals/statuses with accounting imports and postings.

For Expens.io and HRIS, the initial integration boundary should favor dedicated read-only views/RPCs or an explicit outbox contract with minimal permissions. A broad service-role integration is acceptable only behind a trusted server and with narrowly controlled access; the key must never be exposed in the browser.

## 7.7 Deployment model

- Dedicated customer environment and database.
- Shared product codebase and release process.
- Tenant-specific configuration, feature flags, and integration credentials.
- Separate development, test/staging, and production environments.
- Migrations are SQL-first, forward-only, executed by the deployment pipeline as a gated step with preflight checks and verified backups (ADR-014).
- Environment-specific secrets and service identities.
- Monitoring, backups, and recovery per customer deployment.

---

# 8. Security, roles, and segregation of duties

## 8.1 Initial role model

Roles are starting templates; final permissions must be configurable and scoped.

- Deployment operator.
- Tenant administrator.
- Organization administrator.
- Legal-entity administrator.
- CFO / finance director.
- Controller.
- Chief accountant.
- Accountant.
- AP officer.
- AR officer.
- Cashier / treasury officer.
- Tax officer.
- Payroll accountant.
- Department/project manager.
- Approver.
- Auditor / read-only reviewer.
- Integration service identity.

## 8.2 Authorization requirements

- Permissions must be evaluated server-side.
- Access may be scoped by deployment, organization, legal entity, branch, dimension, and module.
- Sensitive payroll and tax fields require separate permissions.
- Integration identities must have explicit source and entity scopes.
- Users must not gain access merely because an item is visible in the UI.
- Privileged configuration changes require elevated authorization and audit.
- Access changes must take effect promptly and be logged.
- Service credentials must be revocable without changing human user credentials.

## 8.3 Segregation of duties examples

Potential incompatible duties, configurable per customer:
- Create supplier vs approve supplier.
- Create bill vs approve bill.
- Prepare payment vs release payment.
- Create journal vs approve/post journal.
- Maintain COA vs post journals.
- Create user/role vs approve privileged access.
- Prepare bank reconciliation vs approve reconciliation.
- Prepare tax return vs approve tax return.
- Reopen period vs post adjustments in that period.

A user may hold multiple roles, but the system must evaluate incompatible actions at transaction/workflow level.

---

# 9. Accounting workflows and business rules

## 9.1 Journal posting

1. User or adapter creates draft journal.
2. System resolves account, entity, dimensions, currency, tax, and period.
3. System validates balanced debit/credit totals.
4. Approval workflow is evaluated.
5. Authorized user posts.
6. Journal header and lines become immutable.
7. Ledger projections update.
8. Audit event is recorded.
9. Source record is marked processed with journal reference.

## 9.2 Supplier bill to payment

1. Create/import supplier bill.
2. Validate supplier and duplicate invoice risk.
3. Match PO/receipt if applicable.
4. Code expense/asset/inventory and tax.
5. Approve and post AP liability.
6. Prepare payment proposal.
7. Approve and release payment.
8. Record bank/cash settlement.
9. Allocate payment to bill.
10. Reconcile AP and bank.

Exact recognition timing for purchase orders, receipts, invoices, and expenses must follow the approved accounting policy. An operational PO approval is not automatically proof that an expense or payable should be recognized.

## 9.3 Customer invoice to collection

1. Create customer invoice or billing event.
2. Validate contract, customer, tax, and revenue classification.
3. Determine invoice posting and revenue recognition treatment separately.
4. Post receivable and applicable tax/revenue entries.
5. Record collection.
6. Allocate receipt to invoice.
7. Record withholding credits or deductions where applicable.
8. Reconcile customer balance and bank.

## 9.4 Bank reconciliation

1. Import statement.
2. Validate statement account, currency, and date range.
3. Identify duplicates.
4. Match statement lines to ledger transactions.
5. Record unmatched fees/interest or missing entries through approved journals.
6. Review outstanding items.
7. Approve reconciliation.
8. Lock reconciliation snapshot and preserve evidence.

## 9.5 Payroll integration

1. HRIS posts payroll run.
2. Integration reads the posted run through an approved read-only interface or event.
3. Accounting validates source identity, period, totals, and mapping.
4. Accounting prepares payroll journal according to CPA-approved policy.
5. Authorized reviewer approves and posts.
6. Subsequent release status is recorded but is not treated as payment evidence by itself.
7. Actual disbursement is recorded from a payment source or bank reconciliation.
8. Statutory liabilities are reconciled to remittances.
9. If HRIS voids the run, accounting creates a linked reversal/adjustment under period rules.

## 9.6 Expens.io procurement and expense integration

The accounting design must not blindly map operational statuses to financial recognition. The Expens.io source currently creates expense rows on PO approval from ordered quantities; receipt and payment paths may later link/no-op due to idempotent creation. This is a source-system implementation detail, not proof that the accounting treatment is correct.

Required controls:
- Stable UUID mapping.
- Distinct commitment, receipt, invoice, expense-recognition, and settlement concepts.
- Reconciliation of PO ordered vs received vs invoiced vs paid.
- No duplicate recognition across PO approval, receipt safety-net, and payment-paid paths.
- Reversal/tombstone handling for cancellation and soft deletion.
- Tax/VAT computation authority and reconciliation.
- Closed-period exception handling.
- CPA-approved posting policies.

---

# 10. Testing and quality assurance

## 10.1 Testing layers

- Unit tests for accounting calculations, rounding, tax-rule selection, and validation.
- Domain tests for journal posting, reversal, periods, and approval policies.
- Integration tests for database transactions, RLS, API contracts, and background jobs.
- Contract tests for Expens.io, HRIS, and generic ERP payloads.
- End-to-end tests for complete AP, AR, bank, close, and reporting workflows.
- Regression tests for previously corrected accounting defects.
- Performance/load tests for ledger queries, reports, and imports.
- Security tests for authorization, tenant isolation, privilege escalation, and sensitive-data exposure.
- Backup/restore and disaster-recovery tests.
- User acceptance testing with accountants and representative customers.

## 10.2 Accounting correctness test cases

At minimum:
- Journal with equal debits and credits posts successfully.
- Unbalanced journal is rejected.
- Journal in closed period is rejected or routed to authorized exception workflow.
- Duplicate external event does not create a second journal.
- Failed posting leaves no partial ledger effect.
- Posted journal cannot be edited/deleted through normal APIs.
- Reversal offsets original entry and retains both records.
- Subledger control account reconciles to detail.
- Foreign currency posting retains original and functional amounts.
- Rounding behavior is deterministic.
- Backdated event after close is handled through approved policy.
- Soft-deleted/cancelled source does not silently erase posted accounting.
- Concurrent posting requests do not duplicate effects.
- Unauthorized user cannot post or approve outside scope.

## 10.3 Acceptance criteria

A module is not complete merely because screens exist. Each feature must have:
- Approved business rules.
- Requirement IDs and acceptance criteria.
- Data model and migration.
- Server-side authorization.
- Audit behavior.
- Validation and error handling.
- Unit/integration/e2e tests appropriate to risk.
- User documentation.
- Operational logging and recovery behavior.
- Accounting review where financial treatment is involved.

---

# 11. Delivery roadmap

The phases below are a proposed dependency sequence, not fixed calendar estimates.

## Phase 0 — Discovery and accounting policy

Deliverables:
- Confirm product scope and target customer profile.
- CPA-reviewed framework and accounting policy baseline.
- Define legal entity, functional currency, fiscal year, and period behavior.
- Define source-of-truth and integration ownership.
- Validate Expens.io and HRIS source schema against current environments.
- Establish security, privacy, retention, and audit requirements.
- Approve core architecture and data model.

Exit criteria:
- Critical policy questions documented and assigned.
- Core ledger invariants approved.
- No unresolved ambiguity in who owns posting authority.

## Phase 1 — Platform foundation

Deliverables:
- Tenant/deployment and organization setup.
- Authentication, authorization, role and entity scoping.
- Audit foundation.
- COA and accounting configuration.
- Fiscal calendar and accounting periods.
- Journal engine and posting service.
- Trial balance and GL inquiry.
- Document storage foundation.
- CI/CD, migrations, logging, backup, and monitoring.

Exit criteria:
- Balanced journal posting works atomically.
- Posted journals are immutable.
- Trial balance reconciles to posted journal lines.
- Period and permission controls are tested.

## Phase 2 — Core accounting operations

Deliverables:
- AP and AR subledgers.
- Cash and bank.
- Payment/receipt allocation.
- Bank reconciliation.
- Basic financial statements.
- Period close workflow.
- Opening balance and migration tooling.

Exit criteria:
- AP/AR control accounts reconcile to subledgers.
- Cash/bank reconciliation is usable.
- Core financial statements tie to the ledger.

## Phase 3 — Compliance and supporting accounting

Deliverables:
- Tax codes and versioned tax engine.
- Philippine tax workpapers and selected return preparation.
- Fixed assets and depreciation.
- Budgets and cost accounting.
- Payroll accounting import/manual entry.
- Inventory accounting interface.
- Additional financial reports.

Exit criteria:
- Tax computations and reporting have CPA/tax practitioner validation.
- Fixed asset and payroll journals reconcile to supporting schedules.
- Compliance rules are versioned and updateable.

## Phase 4 — Expens.io and HRIS integrations

Deliverables:
- Integration registry and credentials management.
- Inbox/outbox, idempotency, retries, and reconciliation.
- Expens.io read-only event boundary or approved outbox.
- HRIS payroll read-only view/RPC or approved outbox.
- Mapping configuration.
- Reversal and closed-period handling.
- Integration monitoring and support runbooks.

Exit criteria:
- Duplicate events do not duplicate postings.
- Failed events can be safely retried.
- Payroll posted/released/voided states are correctly distinguished.
- Expens.io source events reconcile to accounting imports and postings.

## Phase 5 — Advanced reporting and multi-entity

Deliverables:
- Intercompany transactions.
- Consolidation and eliminations.
- Foreign currency remeasurement and translation.
- Advanced management reporting.
- More complete compliance packs.
- Industry-specific extension framework.

Exit criteria:
- Entity ledgers remain independently reconcilable.
- Consolidation adjustments are traceable.
- Currency translation and intercompany balances are tested.

## Phase 6 — Industry expansion and scale

Deliverables:
- Construction extension.
- Retail/manufacturing/services/real-estate/hospitality/logistics extensions as prioritized.
- Advanced workflow automation.
- API ecosystem and integration SDK.
- Performance and operational hardening.

Exit criteria:
- Extensions reuse the core accounting engine.
- Performance and recovery objectives are met under representative workloads.

---

# 12. Jira planning structure

Recommended hierarchy:

- **Initiative (if available):** Ledg.io Accounting System.
- **Epics:** major modules or delivery capabilities.
- **Stories:** user-visible behavior or domain capabilities.
- **Tasks:** engineering, design, data, infrastructure, and documentation work.
- **Subtasks:** bounded implementation steps.
- **Bugs:** defects with severity and reproducibility.
- **Spikes:** time-boxed research or validation.

Suggested initial epics:
1. Product discovery and accounting policy.
2. Tenant and organization management.
3. Identity, access control, and audit.
4. Chart of accounts and accounting configuration.
5. General ledger and journal engine.
6. Fiscal periods and closing.
7. Accounts payable.
8. Accounts receivable.
9. Cash and bank.
10. Financial reporting.
11. Tax and Philippine compliance.
12. Fixed assets.
13. Payroll accounting.
14. Inventory accounting.
15. Budgets and cost accounting.
16. Expens.io integration.
17. HRIS integration.
18. Generic ERP integration.
19. Intercompany and consolidation.
20. Industry extensions.
21. Quality engineering and security.
22. Deployment and operations.

Each Jira issue should include:
- Requirement ID(s).
- Status and priority.
- User story or engineering objective.
- Preconditions and business rules.
- Acceptance criteria.
- Dependencies.
- Test cases.
- Accounting/CPA validation flag.
- Security and audit impact.
- Relevant architecture or schema references.

Suggested workflow:
`Backlog → Ready for Development → In Progress → Code Review → Testing → Ready for Acceptance → Done`

Use separate blocked/rejected states or flags only where they improve reporting. Do not create excessive workflow states that provide no meaningful control.

---

# 13. Decision register and open questions

The following decisions must be resolved before the affected features are treated as implementation-ready.

## 13.1 Accounting and reporting

- **DEC-001 (TBD):** Confirm framework applicability logic and supported PFRS framework versions.
- **DEC-002 (VALIDATION_REQUIRED):** Approve accounting policies for revenue recognition, leases, impairment, inventory valuation, financial instruments, provisions, and other material areas within product scope.
- **DEC-003 (RESOLVED v0.2 — see DECISIONS_G0.md D8; one leading ledger per entity at launch, ledger_id in schema):** Determine whether multiple accounting books are required (for example, financial reporting and management books) and how they differ.
- **DEC-004 (TBD):** Define opening balance migration, comparative data, and historical journal import strategy.
- **DEC-005 (TBD):** Define fiscal calendar flexibility and adjustment periods.
- **DEC-006 (TBD):** Define report templates, statement formats, and disclosure scope.

## 13.2 Tax and regulatory

- **DEC-007 (VALIDATION_REQUIRED):** Confirm supported taxpayer classifications and current BIR requirements.
- **DEC-008 (VALIDATION_REQUIRED):** Confirm current tax rates, thresholds, tax treatments, forms, deadlines, and filing methods from official sources before implementation.
- **DEC-009 (TBD):** Determine whether the initial product prepares returns only or also supports electronic filing/payment integrations.
- **DEC-010 (TBD):** Define tax rule update ownership, review, approval, and deployment process.
- **DEC-011 (VALIDATION_REQUIRED):** Determine privacy, retention, and data-processing obligations for payroll, TIN, bank, and customer data.

## 13.3 Multi-entity and currency

- **DEC-037 (TBD):** Schedule FR-CAL and FR-NTF. They are P1 and can be built before the Phase 3 tax engine; the work package and its order against S8 and S9 are not decided.
- **DEC-038 (TBD):** Select the email provider for reminders, and who keeps the filing catalogue verified and how often.

- **DEC-039 (TBD, URGENT):** Confirm with a tax practitioner whether either first customer must issue electronic invoices by 2026-12-31, and whether Ledg.io will ever issue them. Ledg.io has no invoicing module, so any 2026 obligation has to be met outside it.

- **DEC-012 (RESOLVED v0.2, merged with DEC-003):** Define whether each legal entity has one or multiple accounting books.
- **DEC-013 (RESOLVED v0.2 — D9):** Multi-currency at launch (owner decision, accepted timeline risk). Supported functional-currency list still to be enumerated with customer data.
- **DEC-014 (TBD):** Select FX rate sources, rate types, and approval controls.
- **DEC-015 (TBD):** Define consolidation frequency, translation method, and elimination workflow.

## 13.4 Expens.io integration

- **DEC-016 (TBD):** Decide source-of-truth ownership for suppliers, customers, AP, AR, projects, and cost centers.
- **DEC-017 (TBD):** Select pull, outbox push, or hybrid event delivery.
- **DEC-018 (TBD):** Approve category-to-COA, project/cost-center-to-dimension, VAT, and withholding mappings.
- **DEC-019 (VALIDATION_REQUIRED):** Decide recognition timing for PO approval, receipt, supplier invoice, expense, and payment.
- **DEC-020 (TBD):** Confirm collection records beyond `client_invoices.amount_paid`.
- **DEC-021 (TBD):** Confirm `payment_requests.expense_id` semantics for multi-line requests.
- **DEC-022 (TBD):** Confirm reversal/correction behavior for immutable auto-generated expenses and soft deletes.
- **DEC-023 (TBD):** Verify production schema, RLS, timestamps, trigger behavior, and environment parity.
- **DEC-024 (TBD):** Confirm real use of non-PHP currencies and define FX handling.

## 13.5 HRIS integration

- **DEC-025 (VALIDATION_REQUIRED):** Approve payroll journal mapping and recognition timing.
- **DEC-026 (TBD):** Determine whether payroll liabilities are recognized at `posted` and what event evidences actual disbursement.
- **DEC-027 (TBD):** Confirm remittance ownership and workflow for SSS, PhilHealth, Pag-IBIG, and BIR.
- **DEC-028 (TBD):** Decide whether employee-level accounting detail is required or summarized journals are sufficient.
- **DEC-029 (TBD):** Normalize HRIS department values into stable accounting dimensions.
- **DEC-030 (TBD):** Confirm shared Supabase project boundaries, integration grants, and deployment topology.

## 13.6 Product and delivery

- **DEC-031 (RESOLVED v0.2 — D1/D3):** Two first customers in parallel: own company (Expens.io + HRIS) and an external standalone customer. Delivery is sequenced by a single developer; long timeline accepted.
- **DEC-032 (TBD):** Prioritize industry extensions after the general-purpose core.
- **DEC-033 (TBD):** Confirm user count, expected journal volume, attachment volume, and performance workload.
- **DEC-034 (PARTLY RESOLVED v0.2 — D6/D7: SPA; Vercel working choice pending ADR-015 verification):** Select hosting, identity provider, object storage, background job infrastructure, and monitoring stack.
- **DEC-035 (TBD):** Define support, backup, RPO/RTO, and service availability commitments.
- **DEC-036 (TBD):** Define data migration and customer onboarding process.

---

# 14. Risks and mitigations

| Risk | Impact | Mitigation |
|---|---|---|
| Incorrect accounting policy encoded as software behavior | Material misstatement and compliance risk | CPA-reviewed policy register, versioning, test cases |
| Operational event treated as accounting recognition without review | Premature or duplicate posting | Separate operational states from accounting recognition rules |
| Duplicate integration delivery | Duplicate journals | Idempotency keys, unique constraints, replay controls |
| Source system edits after posting | Ledger/source divergence | Immutable journals, reversals, reconciliation |
| Closed-period backdated events | Prior-period integrity issues | Period policy, suspense/exception queue, adjustment workflow |
| Tax rule becomes outdated | Incorrect tax computations | Effective-dated rules, official-source review, release governance |
| Excessive payroll PII transfer | Privacy/security exposure | Data minimization, summary-level posting, scoped read access |
| Shared database coupling | Cross-system data/security risk | Logical schemas, dedicated views/RPCs, least privilege |
| Derived schema documentation is stale | Incorrect integration assumptions | Verify production migrations, RLS, triggers, and schema |
| Overly broad first release | Delayed delivery and defects | Phase scope, prioritize ledger integrity and core workflows |
| Industry logic contaminates core | High maintenance cost | Extension boundaries and shared posting engine |
| Reporting projection drifts from ledger | Incorrect financial reports | Rebuildable projections and reconciliation controls |

---

# 15. Definition of a production-capable accounting core

The system should not be considered ready for real financial operations until all of the following are true:

1. Legal entities, fiscal calendars, and COA can be configured safely.
2. Journal entries can be created, approved, posted, queried, and reversed.
3. Posting is atomic, balanced, idempotent, and auditable.
4. Closed-period and authorization controls are enforced server-side.
5. Trial balance and GL reports reconcile to posted journal lines.
6. Subledger control accounts reconcile to their detailed records.
7. Financial statements are generated from validated ledger data and reviewed by a qualified accountant.
8. Opening balances and historical data can be migrated with reconciliation evidence.
9. Backups can be restored and recovery procedures have been tested.
10. Security and tenant/entity isolation have been tested.
11. Critical accounting workflows have automated tests and user acceptance evidence.
12. Tax and compliance functionality has been reviewed against current official requirements.
13. Integration events can be retried without duplicate financial effects.
14. Operational monitoring, support procedures, and audit evidence are available.

---

# 16. Glossary

| Term | Meaning |
|---|---|
| AP | Accounts payable |
| AR | Accounts receivable |
| COA | Chart of accounts |
| GL | General ledger |
| PFRS | Philippine Financial Reporting Standards |
| PFRS for SMEs | Philippine Financial Reporting Standards for Small and Medium-sized Entities |
| PFRS for SEs | Philippine Financial Reporting Standards for Small Entities |
| Subledger | Detailed accounting records supporting a GL control account |
| Functional currency | Currency of the entity's primary economic environment |
| Presentation currency | Currency in which financial statements are presented |
| GRNI | Goods received not invoiced |
| CWT | Creditable withholding tax |
| RLS | Row-level security |
| Idempotency | Processing the same request/event repeatedly without duplicating its effect |
| Outbox | Durable record of events to be delivered to another system |
| Inbox | Durable record of events received from another system |
| SoD | Segregation of duties |
| RPO | Recovery point objective |
| RTO | Recovery time objective |

---

# 17. Source documents and references

Project source documents used as the initial integration baseline:

- `EXPENSIO_INTEGRATION.md` — Expens.io Business integration context, existing source workflows, integration surface, candidate events, integration options, open decisions, and caveats.
- `HRIS_INTEGRATION.md` — HRIS payroll integration surface, payroll run lifecycle, item snapshot fields, deduction sources, access options, and open questions.
- `EXPENSIO_SCHEMA.md` — derived finance schema reference based on migrations; must be checked against live migrations/schema before implementation.

Additional source verification required before implementation:
- Current production Expens.io migrations, RLS policies, grants, triggers, and relevant service code.
- Current HRIS migrations, payroll code, access policies, and database grants.
- Current official BIR, SEC, SSS, PhilHealth, Pag-IBIG, and other applicable regulator publications.
- Current PFRS publications and interpretations applicable to the target entity.
- CPA-approved accounting policies and tax treatment memoranda.

---

## Final planning note

This document is the initial requirements baseline. It is intentionally comprehensive but not a substitute for detailed module specifications, approved accounting policies, a physical database design, API schemas, UI specifications, or compliance sign-off.

The next design artifacts should be produced in this order:

1. Accounting domain model and posting invariants.
2. Detailed general ledger and period-control specification.
3. Legal-entity, COA, dimension, and policy data model.
4. AP/AR/cash subledger workflows.
5. Expens.io and HRIS integration contracts and mapping matrix.
6. Philippine tax and compliance specification with CPA validation.
7. Physical database schema and API specifications.
8. Screen-level UX specifications and implementation-ready Jira backlog.
