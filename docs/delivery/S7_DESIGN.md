# S7 design direction (agreed 2026-12-10, for owner review)

Input to S7, alongside `S7_HANDOFF.md`. Approved by the owner on 2026-12-10. No S7 code exists.

## Scope
- The signed-in app only. No public or marketing page.
- Scope as in `S7_HANDOFF.md`: sign-in, chart of accounts, journal entry, post and reverse, period close, trial balance, general ledger inquiry, document attach, safe correction (E3).
- The `GATE: PASS` finish gate is not used: it checks company websites, not app screens.

## Users and devices
- Designed first for an accountant or bookkeeper at a laptop or desktop, in long keyboard-driven sessions.
- Tablet is usable. Phones must not break but are not a target for entry.

## Frame
- Collapsible left sidebar: Overview, Journals, Accounts, Reports, Periods, Settings. Fixed order, no sliding sub-menus, no customization. Items a role cannot use are hidden.
- Company name and open period in the same place on every screen.
- The Post confirmation names the company. Switching company with unsaved work asks first.
- No command palette in S7.

## Home and lists
- Overview: work to do first (period status, drafts, recent journals, whether the trial balance balances), then totals by account type. No trend charts.
- Journals list: needed so drafts can be found again.

## Journal entry
- Full page, one header and a table of lines with a real input in each cell (not an ARIA grid or application mode).
- Tab moves to the next field and leaves the table from the last line. Only Enter adds a line.
- Rows pasted from Excel fill lines; bad rows are marked before anything is saved.
- Account picker searches by code or name, accepts with Enter or Tab, and shows both after selection.
- The debit and credit difference stays visible. Preflight faults appear beside their lines.

## Saving drafts
- Auto-save is in the browser only. Every server draft save writes the full lines to the permanent audit log (migration 0014), so the server saves only on a user action: Save draft, preflight, attach, Post.
- Local copies are keyed by user, company and journal, hidden from other sign-ins, expire after 7 days and are deleted after a successful save.
- A restored copy shows "Not saved to the server" with Restore and Discard. A changed server version asks which to keep.
- Closing the tab with unsaved changes warns.
- Known limit: the local copy is unencrypted and exists only in that browser.

## Second factor
- When the code is too old for post, reverse, close, reopen or settings, a dialog asks for it on the spot and the action continues. It names the action and the company; cancelling changes nothing.
- A code is also requested at sign-in for people allowed to post.
- To confirm early: Supabase can verify a code during a live session. Sign-in has only run against a stand-in.

## Look: "Bound ledger"
- Cloth green `#1F3D36` for the sidebar and main buttons; text on it `#F3EFE4`; brass `#B08A3E` for the current location and column rules only, never a status.
- White work area, near-black ink `#1B1F1D`, double rule under totals.
- Success is never green: ink blue with a check icon and the word. Warning: burnt orange with a triangle icon, visibly apart from brass. Error: red with an icon and a message at the field.
- Light and dark themes both ship in S7. All colours are named tokens. Print and export stay light. Dark values are not chosen yet.
- IBM Plex Sans, bundled with the app, one family, fixed scale. Text 400, headings and totals 500 or 600, tables at least 14px, equal-width right-aligned figures.
- impeccable lists IBM Plex as an overused default; the owner chose it anyway.
- To confirm: the font has the peso sign with equal-width figures; contrast of hover, focus, status and dark colours (only text and button pairs of this palette have been measured, at 10:1 or higher).

## Stage 2 choices (owner, 2026-12-10)
- Dark theme "green-black": page `#111816`, text `#E8E6DE`, secondary text `#A3ACA6`, buttons `#2F5D50`, lines `#2A3531`, brass `#C9A24E`; sidebar stays `#1F3D36`.
- Sign-in: a ledger cover with a pasted label on one side, the form on the other; a photograph on the cover (prompt in `../design/sign-in-image-prompt.md`). The authenticator steps use the same layout.
- Logo "Ledg.io" in Fraunces; catchphrase "Every entry, accounted for." in Newsreader italic. Both appear only on sign-in and the sidebar name. Everything else is IBM Plex Sans.

## Stage 3 choices (owner, 2026-12-10)
- Adding and editing opens a pane that slides in from the right (owner, replacing the earlier panel beside the list).
  The list stays usable from 1024 px up; below that the pane covers it.
- Microinteractions use GSAP wherever they answer an action or a change (owner). All of it is in
  `src/web/src/ui/motion.ts`: short, no bounce, nothing on page load, fades only when less motion is asked for.
- Settings has three tabs: Company, Users, Roles.

## Stage 4 choices (owner, 2026-12-10)
- Totals and actions: both placements are built, chosen under Settings, Preferences (kept per computer). Default: pinned at the bottom.
- Settings is open to everyone for Preferences; Company, Users and Roles stay with the administrator.
- Foreign currency: Currency and Rate columns show on demand, and by themselves for a draft that has foreign lines.
- Journals: one list, drafts first, with status, date and search filters.

## Stage 5 choices (owner, 2026-12-10)
- Overview: two columns, work on the left, period and totals on the right; one column on narrow screens.
- Reports: tabs, each with its own address (Trial balance, General ledger, Changes since close, Books, Verify books).

## Components
- shadcn/ui on React Aria, with Tailwind, restyled to the tokens above.
- The React Aria base is recent: try the account picker and date field first, including typing and paste.

## Dates and amounts
- Shown as `10 Dec 2026`. Typing accepts `12/10/2026`, `10 Dec` and `2026-12-10`, then shows the result.
- `45,000.00`, two decimals, right-aligned, separate debit and credit columns. Negative balances in reports as `(1,250.00)`. Currency in headings and totals.
- Check that server PDF and CSV formats agree; do not change them silently.

## Server work S7 needs
- Journal list endpoint.
- OpenAPI document with typed responses.
- Reading a journal returns `debit` and `credit` as saving does; `funcDebit` and `funcCredit` stay as extra fields.
- Summary data for the Overview.
- Static file serving, a front-end build in the `Dockerfile`, and CI for the front end.

## Finished means
- In a real browser: sign in, set up accounts, create and post a journal, reverse it, close the period, view trial balance and ledger, attach a document.
- Journal entry works without a mouse; Tab never traps or adds lines.
- No serious automated accessibility findings, measured contrast in both themes, manual screen-reader pass on the journal table. Target WCAG 2.2 AA. Targets 44px on touch, at least 24px with a mouse.
- Checked at 1440, 1280 and 768 wide, light and dark; usable layout at phone width.
- Tests written first, with `S7_RULE_MATRIX.md`; all tests pass with none skipped.
- impeccable critique and audit, findings fixed or listed.

## Defaults accepted with this document (not discussed one by one)
- Reverse and correct: one confirmation naming journal, company and date; correct opens the prefilled replacement.
- Discard draft: confirmation required.
- Period close: show blocking drafts before the confirmation.
- Documents: drop or choose a file on the journal, with progress and a clear failure message.
- Interface language: English only.

## Implementation decisions (agreed 2026-12-10)
- Supabase: the project named in `.env` is Ledg's own and may be tested against.
- Setup screens, all in S7: company and settings, fiscal years and periods, accounts with CSV import, users and roles. The first administrator is still made with `create-admin`.
- Reports, all in S7: trial balance, general ledger with drill-down, every export, changes since close, verify books.
- The owner creates each login by hand in the Supabase dashboard (replaces the earlier choice of email invites). The administrator then adds the person in Ledg.io by pasting the Supabase user ID and email, and assigns roles. No invite, set-password or forgot-password pages; no SMTP service needed. Passwords are reset from the dashboard.
- Proposed: a "Change password" screen, so people can replace the password set for them.
- Authenticator setup happens in the app at first sign-in for people allowed to post.
- Delivery in stages, with a check-in after each: (1) server changes, (2) frame, themes, sign-in, (3) setup screens, (4) journal entry, posting, reversal, correction, (5) overview, period close, reports, attachments, (6) finish bar and design review.
- Git: branch `feat/s7-web-client`, one local commit per concern, no push unless asked, no co-author lines.
- Downloads approved: npm packages, IBM Plex Sans, test tools, Playwright Chromium, the OpenAPI library from NuGet.
- The client reads its Supabase URL and publishable key at run time, so one image serves every environment.

## Design skills on all frontend work (owner, 2026-12-10)
Load the named skills before frontend work in each stage, and again in a new session.

| Skill | How it is followed |
|---|---|
| impeccable (Operate mode) | Run `impeccable context` once per session; write `PRODUCT.md` from this document; read `craft-floor.md` before any interface edit; look at rendered screens; critique and audit before a stage ends |
| frontend-design | Token and layout plan before code, reviewed against the generic default; screenshot critique; plain, consistent wording |
| bencium controlled UX | Ask the owner before any new visual decision; accessibility and state rules; Phosphor icons and sonner for notices |
| design-taste-frontend | Its habits that fit an app: write all screen copy first, plan screens before building, no emojis or violet, no invented data. Its website layout rules and finish gate do not apply |
| chrome-extensions | Does not apply: no browser extension is built |
| identityserver-ui-flows | Duende-specific parts do not apply. Followed: validate return addresses after sign-in, preserve them through the authenticator step, no sensitive detail in errors |

Where skills disagree: this document first, then impeccable for app behaviour. Targets are 44px on touch and at least 24px with a mouse. No page-load animation.

At the end of each stage with screens, report which of these checks were run and their results.

## Needed from the owner
- In the Supabase dashboard (stage 2): public sign-up off, asymmetric signing keys, TOTP on, a test user.
- `LEDG_STORAGE_SERVICE_KEY` in the server's settings and a private bucket, for documents. Never pasted into chat.
- A login for each user, created in the Supabase dashboard.
- The local test database connection (`LEDG_TEST_PG`), before stage 1 tests run.
- Hosting: the slice plan names Render, `DECISIONS_G0.md` D7 still says Vercel. This document assumes Render.

## Notes
- No `BRAIN.md` or `SECOND-BRAIN.md` exists in this repository; content comes from `docs/`.
- The Chrome extension and Duende IdentityServer skills do not apply: this is a web app signing in through Supabase.
- impeccable expects a `PRODUCT.md` before building; this document can fill it.

## Panel redesign (10 Dec 2026)

Approved by the owner from the full-size mockups in `docs/design/mockups`, after comparing six sample systems.
Where this differs from the sections above, this wins: it adds a chart, a top bar with search and
New journal, grouped sidebar items, and a strip of headline figures.

Approaches considered: panels on the existing sidebar (picked), a card dashboard with several charts
(busy, little data to fill it), top navigation (rebuilds the frame).

- Frame: grey ground, white titled panels, grouped sidebar (Books, Month end, Administration) with a
  draft count, user and role at the bottom. Top bar: company, open period, journal search, New journal.
- Overview: revenue, expenses and net income of the open period against the one before, drafts waiting,
  six periods of revenue and expenses, balances, drafts, recently posted, closing steps.
- Journals: tabs with counts, filters, rows grouped (drafts, last 7 days, earlier by month), status
  badges, preparer's email. Group totals only when the whole result is on one page.
- Journal entry: breadcrumb, panels for details and lines, documents beside them.
- Reports: trial balance grouped by account type with subtotals.
- Kept against the mockup: the totals bar with its buttons stays where Preferences puts it (an earlier
  owner choice); no History panel and no preparer names, which need server work.

## Company profile screen (11 Dec 2026)

Approved by the owner from three samples (`docs/design/mockups/company-profile-*.png`): layout B, with changes.
Where this differs from the sections above, this wins.

- Settings gains a "Company profile" tab for the chosen company. Its groups are sub-tabs under it, each with its own
  address and a count of settings not set. One group shows at a time (the sample B stacked them with jump links).
- Adding and changing happen in the pane that slides in from the right, with the setting's history below the form.
- Row actions in every table are icons, not words, because the repeated words crowded the rows. Each has a name for
  screen readers that says which row, and a tooltip with the action. Targets stay 24px with a mouse, 44px on touch.
- Not chosen: a group list beside the table (names and dates wrapped with the pane open) and a guided list of
  unanswered questions (one start date for many answers).

## Loading screen (owner, 2026-12-12)
The owner asked for a loading screen with GSAP animation and interaction. This overrides "nothing on page load" and "No page-load animation" above, for this screen only.
- The mark, the name in Fraunces, and an indicator with one bar for each real step (open, sign-in, account, security). Pointing at, focusing or pressing a bar names the step and its state. No percentage: nothing measures one inside a step.
- GSAP rules the mark's double underline on a loop. The mark turns toward the pointer; pressing it replays the animation. With less motion asked for, it stays still.
- After 8 seconds a warning and a Reload button appear. If the app's script never arrives, `public/boot.js` shows a reload link after 20 seconds.
- `index.html` draws the same screen as plain HTML, because the content security policy allows no inline script.
