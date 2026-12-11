# Company profile, stage 1 implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans. Steps use checkbox (`- [ ]`) syntax.

**Goal:** Record dated company settings, yearly figures, locations and key dates, with a settings screen, and make the profile the source of VAT status.

**Architecture:** Append-only tables in `gl` (entries are withdrawn, never edited); the allowed settings and values live in C# and are sent to the screen, which renders from them. Report headers read VAT status as at the report's end date.

**Tech Stack:** ASP.NET Core, Npgsql, PostgreSQL, React, React Aria, openapi-typescript.

**Spec:** `docs/superpowers/specs/2026-12-11-company-profile-design.md` (stage 1 of "Order of work"). Exclusions, catalogue and chart templates are later stages.

## Global Constraints

- Unknown is stored as unknown, never as "no".
- Only administrators with a recent second factor write; members of the company and administrators read.
- Entries are never edited or deleted. A wrong value or date is withdrawn with a reason.
- Every change is audited (`gl.trg_audit_row`).
- Existing companies keep the same report header after migration.
- Saving a profile changes no account or journal.
- No emojis. No co-author lines in commits.

## Review Focus

- A date typed in the wrong year (1800, 9999): refused with a message.
- A negative or over-large amount (assets, sales): refused; net taxable income may be negative.
- The same form sent twice: one entry.
- Withdrawing an entry twice, or one belonging to another company: refused.
- A free-text value that is blank or very long: refused.

## Task 1: Migration and API

**Files:** Create `db/migrations/0019_company_profile.sql`, `src/Ledg.Api/Profile.cs` (definitions and values), `src/Ledg.Api/ProfileEndpoints.cs`, `tests/Ledg.Api.Tests/ProfileTests.cs`. Modify `Program.cs`, `Contracts.cs`, `OpenApi.cs`, `ConfigEndpoints.cs`, `ReportEndpoints.cs`, `ReportTests.cs`, `docs/openapi.json`.

**Interfaces produced:** under `api/entities/{entityId}`:

- `GET /profile?on=date` returns `CompanyProfile(DateOnly On, SettingDefinition[] Definitions, ProfileEntry[] Entries, FigureEntry[] Figures, Location[] Locations, DateOnly? RegisteredOn, DateOnly? OperationsBeganOn, DateOnly? ClosedOn, string[] Warnings)`
- `POST /profile/entries`, `POST /profile/entries/{id}/withdraw`
- `POST /profile/figures`, `POST /profile/figures/{id}/withdraw`
- `POST /profile/locations`, `PUT /profile/locations/{id}`
- `PUT /profile/dates` (all three; null clears)

`ProfileEntry` carries `InForce` (the one in force on `On`). `Entity.vatRegistered` and its settings field are removed.

- [ ] Write failing tests P1 to P11: effective date selection; same-date tie; withdrawal restores the earlier value and a second withdrawal is refused; a later entry survives correcting an earlier one; invalid setting, value, date and amount refused; non-administrator write and outsider read refused; repeated key creates one entry; migration copies `vat_registered` true to `vat` and false to `non_vat`; report header follows the status at the report's end date; VAT threshold warning; locations and dates round trip.
- [ ] Implement until they pass; regenerate `docs/openapi.json` with `LEDG_UPDATE_OPENAPI=1`.
- [ ] Run the whole backend suite; commit.

## Task 2: Settings screen

**Files:** Create `src/web/src/pages/settings/Profile.tsx`; modify `Settings.tsx`, the route table, `Companies.tsx`, `e2e` stand-ins.

- [ ] Load the frontend skills named in memory and `docs/delivery/S7_DESIGN.md`.
- [ ] A "Company profile" tab for the chosen company: settings by group with current value and since when; change and history with withdraw; yearly figures; locations; key dates; warnings. Slide-in pane for edits, existing controls only.
- [ ] Remove the VAT field from `Companies.tsx`.
- [ ] Browser test for saving a setting and withdrawing it, including the accessibility scan; `npm run build`, `npm test`, `npm run e2e`; commit.
