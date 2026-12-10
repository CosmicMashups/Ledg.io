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
