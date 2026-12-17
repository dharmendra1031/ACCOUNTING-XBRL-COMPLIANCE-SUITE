# Manual journal draft and double-entry validation

Development scope for working SRS 4.3, GL-01/02/05, C-08 and E-SCR-005 (working document read 17 December 2026; modified 15 December 2026). The existing saved SCR-005 design and journal workspace supply the visual reference. No edits to the working SRS or main branch.

Run the existing --init-directory command after building the API against the development SQL database. It creates JournalDrafts, JournalDraftLines and JournalDraftAudit. Runtime permissions include SELECT/INSERT/UPDATE on drafts, SELECT/INSERT/DELETE on draft lines (replacement inside a transaction), and SELECT/INSERT on audit. No posted journal table or posting endpoint is created. Draft line deletion is only part of an atomic replacement; audit retains the previous snapshot.

Use /journals and the existing same-origin development admin token (signed sub required for writes). Choose an authorized company, a valid open period, optional branch, date and voucher category. Enter two or more active ledger lines, exactly one positive side per line. Amounts are decimal strings with at most 16 integer digits and three decimal places. Blank, negative, exponent notation, excess precision, group accounts and unmatched totals are rejected. Client totals use BigInt fils, server uses decimal, SQL uses DECIMAL(19,3) line and DECIMAL(22,3) total. Up to 500 lines. Journal, Opening, Adjustment, Accrual, Prepayment and Depreciation are labels for manual drafts only. Reversal and Closing require linked authorized workflows and are not available.

Endpoints beneath /api/v1/companies/{companyId}:
- GET /journals lists draft headers.
- POST /journals creates draft, with requestId (UUID retry key, not the entity ID), voucherType, periodId, nullable branchId, postingDate, memo and lines [{accountId,debit,credit,memo}].
- GET /journals/{id} returns header and lines; PUT same path edits using current version.
- GET /journals/{id}/audit returns atomic before/after history with signed actor and UTC timestamp.

IDs and versions are decimal strings. All mutations synchronize on the same company row as calendar/account edits. A create retry with same normalized payload and requestId returns the current draft under the original ID, even if edited later; changed payload conflicts. The browser retains a create retry key until editor changes context, then generates a fresh key. On loss of browser state, refresh the draft list to reconcile before creating again. This is draft request deduplication, not economic-event posting idempotency. No automatic posting, issued voucher serial, approval, ledger balance update, opening balance activation, tax/FX, source event policy, direct-control-account posting rules, reversal or closing. No deletion endpoint. Draft master/period eligibility is rechecked on every edit; future submission/posting must revalidate current authorization, master data and period under the same transaction. Draft lists are development-scale, unpaginated. Production identity and granular grants still pending.

Test in disposable SQL Server using tests/api/directory_test.py and real Chromium. The test includes 500-line maximum precision, duplicate concurrent saves, modified-payload conflicts, scoped access, balanced exact fils, stale edits and atomic rejection.
