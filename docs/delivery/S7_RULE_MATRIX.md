# S7 web client: rules and tests

The design is in [S7_DESIGN.md](S7_DESIGN.md). This matrix grows with each stage.

## Stage 1: server changes

Tests: `tests/Ledg.Api.Tests/ClientApiTests.cs`, `OpenApiTests.cs`, `ContractCheck.cs`.

### Calls added or changed (under `/api/entities/{entityId}`)
| Call | Role | MFA | Notes |
|---|---|---|---|
| `GET /journals?status&from&to&q&page&pageSize` | any member or administrator | no | drafts first, then newest accounting date; `pageSize` 1 to 500, default 100 |
| `GET /journals/{id}` | any member or administrator | no | lines are `debit` and `credit`, the names a save takes |
| `GET /reports/trial-balance` | any member or administrator | no | adds `accountType` per row and `totalsByType` |

### Rules
| Id | Rule | Cases covered |
|---|---|---|
| W1 | A read draft can be saved back unchanged | foreign currency with rate; rounding line; lines identical after the save |
| W2 | Journals are listed and filtered | order; status; date range; description text; journal number; `%` and `_` are plain text; paging and total |
| W3 | The list is guarded | unknown status; page 0; page too large; from after to; other company refused; another company's drafts never shown |
| W4 | Totals by account type | all five types present, zero when unused; closing balances, debit positive |
| W5 | A discarded draft leaves the list | discard, then list |
| W6 | The API describes itself | every operation has a response; `docs/openapi.json` matches |
| W7 | The description is off unless `LEDG_OPENAPI=true` | switched off gives 404 |
| Contract | Every successful JSON answer in every API test matches the description | names, types, null only where allowed |

### The description
`docs/openapi.json` is what the web client is generated from. After an API change, run test W6 with
`LEDG_UPDATE_OPENAPI=1` and commit the file. A new endpoint needs an entry in `src/Ledg.Api/OpenApi.cs`.

### Choices
- The Overview needs no endpoint of its own: periods, the journal list and the trial balance give what it shows.
- Search matches description, source id or an exact journal number. Not amounts or account names.

## Stage 2: frame, themes, sign-in

Tests: `src/web/src/**/*.test.ts` (`npm test`), `src/web/e2e/stage2.spec.ts` (`npm run e2e`, after `npm run build`),
`tests/Ledg.Api.Tests/WebAppTests.cs`. The browser tests stand in the identity project and the API.

| Id | Rule | Cases covered |
|---|---|---|
| S2-1 | A return address is a page of this app | other sites, protocol-relative, backslash, control characters, the sign-in page itself |
| S2-2 | A code is asked only of people who can post | administrator, approver, preparer, viewer; with and without an authenticator; already verified |
| S2-3 | The header shows the open period | containing today; latest begun; next ahead; closed skipped; none |
| S2-4 | Dates read `10 Dec 2026` | no time-zone shift |
| S2-5 | Colour pairs have enough contrast | light and dark: text 4.5:1, field borders and focus rings 3:1 |
| S2-6, S2-7 | `/config.json` is public and never holds a secret key | publishable, secret and service-role keys |
| S2-8, S2-9 | App addresses open the app; pages are restricted by policy | deep links; unknown API and file addresses 404; headers |
| S2-10 | Sign-in returns to the page asked for | query string kept; Settings hidden from non-administrators |
| S2-11 | A failed sign-in does not say which field was wrong | |
| S2-12 | The code step keeps the return address | wrong code; code typed with a space |
| S2-13 | First sign-in of a posting user sets up an authenticator | QR code and typed key |
| S2-14 | A login Ledg.io does not know is told what to send the administrator | check again, sign out |
| S2-15 | Sign-in and frame at 1440, 1280, 768 and 375, light and dark | no serious automated findings; no sideways scroll |
| S2-16 | The frame works by keyboard | skip link; current page marked; focus moves to the new screen |

Checked by the owner on 2026-12-10 against the real identity project: sign-in, authenticator setup and reaching the app.
Not yet checked: a screen reader.
The dialog that asks for a code again before a protected action comes with the first such action (stage 3).

## Stage 3: company, fiscal years, accounts, users and roles

Tests: `tests/Ledg.Api.Tests/SetupApiTests.cs`, `src/web/src/lib/accounts.test.ts`, `src/web/e2e/stage3.spec.ts`
(browser tests stand in the identity project and the API).

| Id | Rule | Cases covered |
|---|---|---|
| S3-1 | The account list gives the description, so an edit does not erase it | |
| S3-2 | An administrator with an old code is told to give it again | users, members, account create; others only refused |
| S3-3 | Accounts list under their parents | missing parent; search by code or name |
| S3-4 | A parent has the same type and is not the account or one under it | |
| S3-5 | The next fiscal year follows the last | none yet; mid-year end |
| S3-6, S3-7 | A protected action asks for the code in place | same body and key resent; cancel saves nothing and keeps the form |
| S3-8 | An edit keeps parent and description; a refusal shows in the panel | Escape returns focus |
| S3-9 | An import is checked before it is saved | bad lines listed |
| S3-10 | Users are added by ID; roles save as ticked | an email is refused as an ID |
| S3-11 | Setup screens at 1440, 768 and 375, light and dark | no serious automated findings; no sideways scroll |
| S3-12 | The pane opens and closes with movement, and without it when less motion is asked for | settles with no styles left |
| S3-13 | Company settings save with no TIN or address | blank sent as null |
| S3-14 | Trying again recovers after companies could not be loaded | |
| S3-15 | A role or user change that never arrives is reported | checkbox enabled again |
| S3-16 | On a narrow screen nothing behind the pane can be reached | released on close |
| S3-17 | Switching company closes the open form | accounts import, fiscal year |
| S3-18 | Signing out while the code is asked leaves nothing waiting | |
| S3-19 | A CSV file that is not UTF-8 is refused before sending | |
| S3-20 | Companies that failed to load are not reported as none | retry on each screen |
| S3-21 | Another login in the browser replaces the one shown | |
| S3-22 | A user ID is saved in lower case | |
| S3-23 | The pane stays open while saving | Cancel disabled, Escape ignored |
| S3-24 | A list that fails to refresh stays on screen | |
| S3-25 | A blank TIN or address clears it; unsent stays | server |
| S2-17 | The page is revalidated on each load | server |

Not yet checked: these screens against the real server and identity project; a screen reader.

## Stage 4: journals, entry, posting, reversal, correction

Tests: `src/web/src/lib/journal.test.ts` and `src/web/e2e/stage4.spec.ts` (API and identity project stubbed).

| Rule | What must hold | Notes |
|---|---|---|
| S4-1 | A date is accepted as 12/10/2026, 10 Dec or 2026-12-10; an impossible date is refused | unit |
| S4-2 | Amounts allow thousands separators and 4 decimals; negatives and text are refused | unit |
| S4-3 | Totals are exact and translate foreign lines as the server does | unit |
| S4-4 | Empty lines are not sent; each wrong line is named beside it | unit |
| S4-5 | Pasted rows fill lines; bad rows are kept and marked; ordinary text pastes normally | unit |
| S4-10 | Entry and saving work without a mouse; only Enter adds a line | |
| S4-11 | Marked rows stop the save | |
| S4-12 | Unsaved work is kept in the browser and offered back | |
| S4-13 | Posting confirms the company and posts the version read | |
| S4-14 | Faults from the check are listed and nothing is posted | |
| S4-15 | Reversing and correcting ask first and use the date given | |
| S4-16 | A viewer reads and is offered no actions | |
| S4-17 | The totals bar sits where the person chose | |
| S4-18 | Light and dark: no serious accessibility findings, no sideways page scroll | |
| S4-19 | Faults stay on screen when Check saves the draft first | |

Not yet checked: these screens against the real server and identity project; a screen reader.
Not tested: switching company with unsaved work asks first; the code dialog naming the action and company; the closing-tab warning; the 7-day expiry of local copies.

## Stage 5: overview, period close, reports, documents

Tests: `src/web/e2e/stage5.spec.ts` (API, identity project and storage stubbed).

| Rule | What must hold | Notes |
|---|---|---|
| S5-1 | The overview shows drafts, recent postings, whether the trial balance balances, and totals in natural sign | |
| S5-2 | Drafts in a period are shown before a close is offered | |
| S5-3 | Close confirms the company and offers the digest; reopen needs a reason and a key | |
| S5-4 | Only an approver is offered close and reopen | |
| S5-5 | Trial balance drills to the ledger, ledger to the journal | |
| S5-6 | Exports are fetched signed in and saved as files | trial balance CSV only |
| S5-7 | Verify names what is intact and what is not | |
| S5-8 | A document is declared with its hash, uploaded, then completed | |
| S5-9 | A failed upload says so and the entry can be removed | |
| S5-10 | Light and dark: no serious accessibility findings, no sideways page scroll | |
| S5-11 | Removing a document saves unsaved edits first | |
| S5-12 | A refused document on a new journal lands on the saved draft | |

Not yet checked: these screens against the real server, identity project and storage; a screen reader.
Not tested: document download and drop; HTML and PDF export; the book exports; changes since close with a recorded close.


## Panel redesign

| Rule | What must hold | Test |
|---|---|---|
| R-1 | A period's revenue, expenses and net come from its revenue and expense accounts only; loss and empty included | `src/lib/figures.test.ts` |
| R-2 | Amounts add without drifting | `src/lib/figures.test.ts` |
| R-3 | The chart shows up to six periods ending at the open one, oldest first | `src/lib/figures.test.ts` |
| R-4 | Journals group as drafts, last 7 days, earlier this month, then by month | `src/lib/figures.test.ts` |
| R-5 | Days left in a period never go below zero | `src/lib/figures.test.ts` |
| S7-1 | The drafts count is read again after a posting that stays on the same page | `e2e/stage4.spec.ts` |
