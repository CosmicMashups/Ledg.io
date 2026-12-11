# Product

<!-- impeccable:product-schema 1 -->

Written from `docs/delivery/S7_DESIGN.md`, which stays the authority.

## Platform

web

## Users
Accountants, bookkeepers and accounting staff. Mostly at a laptop or desktop, in long keyboard-driven sessions.
Tablet is usable. Phones must not break but are not a target for entry.

## Product Purpose
Ledg.io is an accounting system: chart of accounts, journal entry, posting and reversal, period close,
trial balance, general ledger and supporting documents.

## Operating Context
Work happens per company and per accounting period. People copy rows from Excel, correct posted entries by
reversal, and print or export reports.

## Capabilities and Constraints
- Online only. English only.
- The server enforces every accounting rule; the client enforces none.
- Posting, reversing, closing, reopening and settings need a second factor.
- Posted journals are never edited.
- Sign-in is through Supabase. The owner creates each login.

## Brand Commitments
Name: Ledg.io: Accounting System. Logo: an L over a double rule with a brass dot (`src/web/public/icon.svg`). The agreed look is recorded in `S7_DESIGN.md`.

## Accessibility
WCAG 2.2 AA. Targets 44px on touch and at least 24px with a mouse.
