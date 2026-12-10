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
