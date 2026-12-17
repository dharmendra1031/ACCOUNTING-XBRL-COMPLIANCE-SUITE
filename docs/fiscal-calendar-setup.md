# Fiscal Year and Accounting Period Master

Development scope for SCR-023. The user-owned working SRS (15 Dec 2026 revision) specifies period setup, no overlap, company scope, independent approval for closing/reopening, and a reason and audit record. D-10 company/branch policy and D-06 maker-checker policy are still open. This implementation uses the existing company-level development directory and tenant-admin JWT boundary. It does not authorize production accounting.

Run the existing --init-directory command against an isolated development database after building the API. It creates the new FiscalYears, FiscalPeriods and FiscalPeriodRequests tables without replacing directory data. Give the runtime database principal only the required SELECT/INSERT/UPDATE grants for these tables in addition to the existing directory permissions. Fiscal writes serialize on the owning company row; distinct periods cannot overlap, periods must fit their year, year edits cannot exclude periods, and expected version protects edits. IDs and versions are decimal strings. Calendar dates are inclusive SQL date values. Gaps are permitted during configuration; no automatic period generation or posting policy is inferred.

Use /periods with the existing same-origin API and short-lived tenant-admin JWT. Lock/reopen requests also require a stable signed sub claim for actor identity. Tokens remain in page memory. Select a company, create a year, then create periods. The first editor field displays the actual numeric ID after save; before save no reserved ID or cross-tenant MAX estimate is exposed. KWD comes from the existing Kuwait directory configuration. The visual baseline is docs/design/KEIFAC-Accounting-Demo.html (SCR-023), not a verified Figma export.

Endpoints under /api/v1/companies/{companyId}:
- GET, POST /fiscal-years and PUT /fiscal-years/{id}
- GET, POST /fiscal-periods and PUT /fiscal-periods/{id}
- POST /fiscal-periods/{id}/requests with action Lock, Reopen or Withdraw, reason and current version. A request records actor, reason, timestamp and version; withdrawal by the same actor retains history. The pending request protects the period against calendar edits. No request changes financial state.

Date writes accept code, startDate, endDate and version on edit (plus fiscalYearId for periods). Public/forged requests remain denied; foreign company and guessed branch targets cannot access the calendar. No delete endpoint: retain identifiers and history. No company activation, automatic close, approval execution, posting engine, statement snapshot, exchange-rate policy, timezone policy or tax rules are activated. Those require the full corresponding workflow and approvals. There is no closed-period data produced by this module, so reopening can only be requested after a future authorized close. Company-specific grants within a tenant and production identity remain pending. This schema is development-only.

CI tests use a disposable SQL Server instance and Chromium. See tests/api/directory_test.py. The approved SRS and main branch are unchanged.
