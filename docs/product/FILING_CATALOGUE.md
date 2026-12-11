# Philippine government filing catalogue

Status: PROPOSED, first draft, 2026-12-11. VALIDATION_REQUIRED: no CPA, tax practitioner or lawyer has reviewed it (D10).

This is the input to the compliance calendar and reminders (`PLAN.md` section 4.6.3). It is not a source of truth for any due date. It is not known to be complete: what a company must file depends on its entity type, tax registration, city, industry, size and whether it has employees.

## How to read it

Evidence column:

| Code | Meaning |
|---|---|
| S | Found in a third-party source (firm calendar, blog) on 2026-12-11. Not checked against the agency's issuance |
| C | Third-party sources disagree |
| N | Not checked. From general knowledge only; treat the whole row as unconfirmed |

No row is verified against an official issuance. No due date here may be loaded into the product until it is (FR-CAL-004). "Following month" and "following year" are relative to the period covered. Dates assume a calendar fiscal year.

## BIR

| ID | Filing | Applies to | Frequency | Due (as reported) | Evidence |
|---|---|---|---|---|---|
| FIL-BIR-001 | 1601-C, tax withheld on compensation | Employers | Monthly | 10th of following month; eFPS filers differ by group | C |
| FIL-BIR-002 | 0619-E, expanded withholding remittance | Withholding agents | First two months of each quarter | 10th of following month, or staggered by group | C |
| FIL-BIR-003 | 0619-F, final withholding remittance | Withholding agents with final tax | First two months of each quarter | As 0619-E | N |
| FIL-BIR-004 | 1601-EQ with QAP | Withholding agents | Quarterly | Last day of month after quarter | S (QAP: N) |
| FIL-BIR-005 | 1601-FQ with QAP | Withholding agents with final tax | Quarterly | Last day of month after quarter | N |
| FIL-BIR-006 | 1603Q, fringe benefit tax | Employers giving fringe benefits | Quarterly | Not established | N |
| FIL-BIR-007 | 2550Q, VAT | VAT-registered | Quarterly | 25th after quarter | S |
| FIL-BIR-008 | Summary list of sales, purchases and importations (SLSP) | VAT-registered | Quarterly | With 2550Q; eFPS filers differ | S |
| FIL-BIR-009 | 2551Q, percentage tax | Percentage tax payers (not every non-VAT business: not individuals on the 8 percent option) | Quarterly | 25th after quarter | S |
| FIL-BIR-010 | 1702Q with SAWT | Corporations, partnerships | First three quarters | 60 days after quarter | S |
| FIL-BIR-011 | 1701Q with SAWT | Individuals in business | First three quarters | Not established | N |
| FIL-BIR-012 | 1702-RT, EX or MX, annual income tax | Corporations, partnerships | Annual | April 15; a 2026 extension was reported | C |
| FIL-BIR-013 | 1701 or 1701A, annual income tax | Individuals in business | Annual | April 15 | N |
| FIL-BIR-014 | Audited financial statements and annual return attachments (eAFS) | Income tax filers | Annual | After the annual return; period not established | N |
| FIL-BIR-015 | 1604-C with alphalist | Employers | Annual | January 31 | S |
| FIL-BIR-016 | 2316 to employees | Employers | Annual and on separation | January 31 | S |
| FIL-BIR-017 | 2316 duplicate copies to BIR | Employers | Annual | February 28 | S |
| FIL-BIR-018 | 1604-E with alphalist | Withholding agents | Annual | March 1 | S |
| FIL-BIR-019 | 1604-F with alphalist | Withholding agents with final tax | Annual | Not established | N |
| FIL-BIR-020 | 2307 and 2306 certificates to payees | Withholding agents | Per payment or quarterly | Not established | N |
| FIL-BIR-021 | 2000, documentary stamp tax | On taxable instruments | Per transaction | Not established | N |
| FIL-BIR-022 | Inventory list | Taxpayers with inventory | Annual | January 30 | S |
| FIL-BIR-023 | Registration of loose-leaf books | Loose-leaf users | Annual | January 15 (2026 only: extended to January 31) | S |
| FIL-BIR-024 | Registration of computerized books | Computerized accounting system users | Annual | January 30 (2026 only: extended to February 17) | S |
| FIL-BIR-025 | Registration of manual books | Manual book users | Before use | Event-based | N |
| FIL-BIR-026 | Registration updates (address, activity, closure) | All | On change | Event-based | N |
| FIL-BIR-027 | Capital gains tax and other one-time returns | On the transaction | Per transaction | Not established | N |
| FIL-BIR-028 | Invoice authority and related permits | All issuing invoices | As needed | Event-based | N |

Electronic invoicing is not a filing but has a reported compliance date of 2026-12-31 for first-wave taxpayers (S; `PLAN.md` FR-TAX-029, DEC-039). It is not yet in the tables above.

A registered BMBE is reported to be exempt from income tax but still to file; sources differ on which return (C).

The annual registration fee (0605) was removed from January 2024 (S). Form 0605 remains for other payments. Sources conflict on the monthly VAT declaration 2550M; confirm before listing it.

## SEC (corporations and partnerships)

| ID | Filing | Frequency | Due (as reported) | Evidence |
|---|---|---|---|---|
| FIL-SEC-001 | Annual financial statements: audited, or for corporations within the audit threshold unaudited with a sworn Statement of Management's Responsibility (reported: 3 million pesos, SEC MC 4-2026; listed, public-interest and group A to C entities excluded) | Annual | Date or window set by yearly circular (2026: May 29, MC 9-2026) | S |
| FIL-SEC-002 | General Information Sheet | Annual and on change | Within 30 days of the annual meeting; foreign corporations by license anniversary | S |
| FIL-SEC-003 | Appointment of officers (one-person corporation, instead of GIS) | On incorporation and change | 15 days from incorporation; 5 days from change | S |
| FIL-SEC-004 | Beneficial ownership declaration | On change; confirm | Not established | N |
| FIL-SEC-005 | Annual and periodic reports (17-A, 17-Q) | Listed and public companies | 17-A attachment within 105 days (reported) | S |

## SSS, PhilHealth, Pag-IBIG (employers)

| ID | Filing | Frequency | Due (as reported) | Evidence |
|---|---|---|---|---|
| FIL-SSS-001 | Contribution report and payment | Monthly | Sources give a name-based, number-based and end-of-month rule | C |
| FIL-SSS-002 | Loan amortization report and payment | Monthly | As contributions; confirm | N |
| FIL-SSS-003 | New hire and separation reporting | On event | Not established | N |
| FIL-PHIC-001 | Premium remittance and report | Monthly | 11th to 20th of following month by employer number | C |
| FIL-PHIC-002 | New hire and separation reporting | On event | Not established | N |
| FIL-HDMF-001 | Contribution report and payment | Monthly | Staggered by employer name; a 2026 circular was reported | C |
| FIL-HDMF-002 | Loan amortization report and payment | Monthly | As contributions; confirm | N |

## DOLE (employers)

| ID | Filing | Frequency | Due (as reported) | Evidence |
|---|---|---|---|---|
| FIL-DOLE-001 | 13th month pay compliance report | Annual | January 15 | S |
| FIL-DOLE-002 | Work accident and illness report | Monthly or per event | 20th, 30th, or within 30 days | C |
| FIL-DOLE-003 | Annual medical report | Annual | March 31 | S |
| FIL-DOLE-004 | Annual exposure data or safety report | Annual | January 30 or 31 | C |
| FIL-DOLE-005 | Annual establishment report on wages | Annual | Window set yearly (2026: May 15 to August 31) | S |

## Local government

Dates and forms vary by city and municipality, so these are configured per company location.

| ID | Filing | Frequency | Due (as reported) | Evidence |
|---|---|---|---|---|
| FIL-LGU-001 | Business (mayor's) permit renewal, with barangay clearance | Annual | About January 20; some cities extend | S |
| FIL-LGU-002 | Local business tax | Annual or quarterly | Not established | N |
| FIL-LGU-003 | Real property tax | Annual or quarterly | Not established | N |
| FIL-LGU-004 | Community tax certificate | Annual | Not established | N |

## Industry or situation specific

All are N unless marked. Include only when the company profile says so.

| ID | Filing | Applies to |
|---|---|---|
| FIL-OTH-001 | PCAB license renewal | Construction contractors |
| FIL-OTH-002 | PEZA quarterly reports (30 days after quarter) and annual incentives report (April 30) (S) | PEZA-registered |
| FIL-OTH-003 | BOI reports | BOI-registered |
| FIL-OTH-004 | Privacy commission registration and renewal, or sworn declaration of exemption | Registration: 250 or more employees, sensitive information of 1,000 or more individuals, or risky processing (S, NPC Circular 2022-04). Declaration: others processing personal data |
| FIL-OTH-005 | BSP, Insurance Commission, Cooperative Development Authority reports | Regulated entities and cooperatives |
| FIL-OTH-006 | DTI business name renewal | Sole proprietors |
| FIL-OTH-007 | Sector permits (environmental, sanitary, fire safety, FDA) | By activity |
| FIL-OTH-008 | PSA surveys | Selected establishments |

## Before use

1. A CPA or tax practitioner confirms each row's applicability, form, version, due-date rule and filing channel, and records the source issuance and date.
2. Each agency's own issuances replace every S, C and N entry.
3. Rows missing for the first two customers are added from their certificates of registration, permits and last year's filings. This is the most direct completeness check available.

## Sources used

- https://www.tripleiconsulting.com/2026-tax-calendar-for-bir-compliance-philippines/
- https://www.forvismazars.com/ph/en/insights/tax-deadlines/may-2026-bir-tax-calendar-and-deadline-reminders
- https://cloudcfo.ph/blog/bir-books-of-accounts-deadline-extension/
- https://www.bir.gov.ph/bir-forms
- https://www.grantthornton.com.ph/insights/articles-and-updates1/tax-notes/sec-mc-no-9-2026-guidelines-on-the-filing-of-afs-and-gis/
- https://kamiworkforce.com/ph/blog/philippine-hr-compliance-calendar-2026/
- https://sweldoph.com/guides/payroll-remittance-deadlines-2026
- https://www.respicio.ph/commentaries/how-to-access-and-submit-dole-work-accident-and-illness-reports-wair
- https://dole.gov.ph/php_assets/uploads/2026/05/Labor-Advisory-No.-08-26-2025-Annual-Establishment-Report-on-Wages-AERW.pdf
