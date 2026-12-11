# Dated company profile: design

Status: PROPOSED, awaiting owner approval, 2026-12-11 (revised after a review the same day). Elaborates FR-CAL-002 (`docs/product/PLAN.md` 4.6.3). Legal facts, filing rules and chart templates are VALIDATION_REQUIRED (CPA or tax practitioner, D10); the figures quoted here come from secondary sources.

## Intent

Companies differ in what they must file and how they keep books. The system should be tailored by each company's settings, and a change of status (for example becoming VAT-registered mid-year) must not alter earlier periods.

## Goals

- Record what kind of business a company is, with the date each state took effect.
- Decide from that which catalogue filings apply to a period, and in which version.
- Suggest a starter chart of accounts.

## Non-goals

- A rule editor for users.
- Calculating the yearly figures from the ledger. The user enters them.
- Statement layouts per reporting framework. The framework is recorded only.
- Hiding inventory, fixed asset or foreign currency screens: those modules do not exist yet. The flags are recorded and used for filings only.
- Due dates, deadline extensions, the calendar and reminders (FR-CAL-003 onward, FR-NTF). This design records the facts they need.

## Anti-goals

- A required filing disappears silently because a setting is blank or wrong.
- A settings change rewrites a posted journal, an account in use or an earlier period.

## Approaches

| Approach | Gains | Costs |
|---|---|---|
| 1. Dated profile with filing rules as data (chosen by the owner) | History is correct; a new filing is mostly data | More to build and test; VAT status moves |
| 2. Fixed fields, rules in code | Quickest | No history; each rule change needs code |
| 3. User-editable rules builder | Most flexible | Much more work; a wrong rule can hide a filing |

## Profile contents

Every value may be unknown. Unknown is stored as unknown, never as "no".

### Dated settings

| Group | Values |
|---|---|
| Legal form | sole proprietor, partnership, corporation, one-person corporation, cooperative, non-stock non-profit, foreign branch |
| Public status | publicly listed, other public-interest entity, SEC reporting group A, B or C |
| BIR classes and designations | taxpayer class by gross sales as the BIR assigned it (micro, small, medium, large), designated Large Taxpayer, Top Withholding Agent |
| Business tax | VAT, percentage tax, neither, or not VAT-registered with the type not stated |
| Income tax | corporate regular, corporate exempt or special, individual graduated with itemised deductions, graduated with optional standard deduction, 8 percent |
| Withholding | withholds on compensation, expanded, final, fringe benefits |
| Filing | eFPS or eBIRForms, BIR district office, eFPS filing group |
| Employer | has employees; employer numbers for SSS, PhilHealth, Pag-IBIG (some due dates depend on them) |
| People and data | employee count; whether sensitive personal information of 1,000 or more individuals is processed |
| Reporting framework | full PFRS, PFRS for SMEs (medium), PFRS for small entities, income tax basis (micro) |
| Industry and incentives | industry; PEZA, BOI, BMBE (reported: exempt from income tax but still files) |
| Books and invoicing | manual, loose-leaf, computerized; uses software that can issue e-invoices; sells online (not micro: e-invoicing coverage, FR-TAX-029) |
| Features | inventory, fixed assets, foreign currency |
| Locations | head office and branches, each with its city or municipality, opening and closing date |

### Once per company

Date of registration, date business operations began (minimum corporate income tax starts from it), and date of closure. No filing is produced for a period wholly before registration or after closure.

### Per fiscal year

Total assets, total liabilities, carrying amount of land used for office, plant and equipment (excluded from the 20 percent income tax test and, reportedly, the BMBE ceiling), gross sales, net taxable income, and whether the figures are final.

Fiscal year end is not stored again: it comes from the accounting periods. TIN, address and names stay on the company. Controls (maker-checker) and reminder settings keep their own places.

The SEC and BIR both use "micro", "small", "medium" and "large" with different measures. Screens and rules always name which one is meant.

## Behaviour

**Dated settings.** Each setting is its own entry: setting, effective date, value, who saved it, when, and a note. The value on a date is the entry with the latest effective date on or before it, among entries not withdrawn; for the same date, the latest saved. Entries are never edited or deleted. A wrong value or a wrong date is fixed by withdrawing the entry, with a reason, and saving the right one. Because each setting is separate, correcting an old entry does not leave stale copies in later ones. Changes are audited like other configuration. Administrators edit them, as they edit company settings today.

**Yearly figures** are kept the same way, keyed by fiscal year instead of effective date. Each rule states which year it reads: the year being filed, or the one before. Until the needed year's figures are final, the result is "needs information", with the previous year's result shown as a hint.

**Applicability.** Each catalogue filing carries conditions, and may carry versions (for example audited statements, or unaudited statements with a sworn statement; or one income tax form against another). The result is one of:

- applies, naming the version;
- applies, version unknown (the missing setting is named);
- needs information (the missing setting is named);
- does not apply: the conditions are known to be unmet for the whole period.

Conditions met on any day of a period count for that period. Nothing unknown is ever dropped from the list.

**Size thresholds.** Each lives in the catalogue with its agency, measure, amount, "either" or "both", the fiscal years it covers, source and verification state. Reported examples to verify:

- SEC: corporations with total assets or total liabilities of 3 million pesos or less may file unaudited statements with a sworn statement; listed, public-interest and group A to C entities may not. The wording does not settle whether one figure above 3 million requires an audit. Until verified, the system assumes it does.
- SEC framework classes: micro to 3 million, small to 100 million, medium to 350 million in assets or 250 million in liabilities, large above. The framework is suggested from these and confirmed by a person.
- BIR audit: gross sales above 3 million.
- VAT: registration above 3 million of gross sales. The system warns when recorded sales pass it and the company is not VAT; it never changes the setting itself.
- Corporate income tax at 20 percent: net taxable income at most 5 million and total assets without land at most 100 million (FR-TAX-024).
- BIR classes: micro below 3 million, small below 20 million, medium below 1 billion, large from 1 billion. The assigned class is recorded, not computed.
- Privacy registration: 250 or more employees, or sensitive information of 1,000 or more individuals, or risky processing; others file an exemption declaration.

**Local filings** are produced per location.

**Manual changes.** An administrator can add a filing, including one not in the catalogue, or exclude one with a reason (FR-CAL-002). An exclusion has a first period and an optional last period. Exclusions are audited and stay visible.

**Catalogue.** A versioned file in the repository, taken from `docs/product/FILING_CATALOGUE.md`, shipped with the application. Users do not edit it. Each filing shows whether it is verified (FR-CAL-004). A changed rule or threshold therefore needs a release to each deployment. Official deadline extensions cannot wait for that: FR-CAL-005 requires them to be entered at run time, and the calendar work must provide it.

**Chart templates.** One CSV per business kind, loaded through the existing account import, offered only when the chart is empty, previewed before saving. Marked as unapproved until a CPA signs off.

**Certificate of Registration.** The profile screen asks the user to fill tax values from the company's BIR Certificate of Registration. No upload or reading of the document in this work.

## What changes in existing code

- A new migration adds the dated setting, yearly figure, location and exclusion tables, and copies each non-blank `vat_registered` into a VAT entry dated 1900-01-01 (true gives VAT; false gives "not VAT-registered, type not stated", so report headers stay the same and percentage tax is still unknown).
- The profile becomes the only source of VAT status. The old column stays unused, since migrations are forward-only.
- The settings API and the Companies screen stop writing `vatRegistered` there.
- Report headers (`ReportEndpoints.cs`) use the status in force on the report's end date. A later correction changes the header of a reprinted report, not its figures.

## Order of work

1. Dated settings, yearly figures, screen, and the VAT status move.
2. Catalogue file, applicability and versions, and the list of filings that apply, with manual add and exclude.
3. Chart templates.

Calendar and reminders follow, using the stage 2 list. Where this sits against S9 and the client's go-live is not decided (DEC-037).

## Testing

- A company that changes from non-VAT to VAT on 1 July: the first quarter report header says non-VAT, the third says VAT; VAT filings appear from the third quarter.
- An entry saved with the wrong date is withdrawn and re-entered: results follow the new date, and both remain in history.
- Correcting an old value does not change a later entry of the same setting.
- A blank value gives "needs information" or "version unknown", never an empty list.
- A figure exactly at a threshold, and one peso above it, give the results the rule states.
- A corporation under the audit threshold still gets a financial statements filing, in the unaudited version; a listed one gets the audited version.
- A sole proprietor on the 8 percent option gets no percentage tax return.
- Nothing is produced for periods before registration or after closure.
- A new threshold for later fiscal years leaves earlier years' results unchanged.
- A non-administrator cannot save; a user without access to a company cannot read its profile.
- Existing companies keep the same report header after migration.
- Saving a profile changes no account or journal.

## Not yet researched

Cooperatives, non-stock non-profits, foreign branches, DOLE headcount triggers, and the rules for electing the optional standard deduction or the 8 percent option.

## Left to the builder

Table and column layout, the format of the conditions, screen layout (following `docs/delivery/S7_DESIGN.md`).
