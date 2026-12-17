# Kuwait company and branch directory

This development module is for a tenant administrator. The administrator can manage every company in their own tenant. No company-limited user role is enabled. Financial posting and the preview login remain disconnected.

1. Use a dedicated empty SQL Server development database. Set ConnectionStrings__Keifac, Auth__Issuer and Auth__SigningKey in the API process environment using a secret manager. Use a random signing secret of at least 32 bytes shared only with the trusted development token issuer. Missing configuration leaves directory routes disabled.
2. Build the .NET 10 API. Run dotnet Keifac.Api.dll --init-directory from its output folder once with schema permissions. The script creates dbo.DirectoryRecords when absent. Run the service separately with only SELECT, INSERT and UPDATE rights on that table and ASPNETCORE_URLS=http://127.0.0.1:5099 for local testing.
3. In src/Keifac.Web run npm ci and npm run dev on localhost. For hosted testing use HTTPS with a same-origin reverse proxy routing /api/v1/companies to the API.
4. In /organization expand Connect to SQL Server via API. Enter a short-lived HS256 JWT issued by the trusted development issuer with iss matching Auth__Issuer, aud keifac-directory, exp, role tenant_admin and positive integer tenant_id. Never enter the signing key. Disconnect or leave this page to clear the in-memory session. Local demo records stay separate. Switching modes discards unsaved edits.
5. GET /api/v1/companies and /api/v1/companies/{companyId}/branches accept optional q. POST to either collection with code, nameEn, nameAr and address. PUT to the collection followed by /{id} with the same fields and current revision. IDs are decimal strings. Kuwait and KWD are fixed. HTTP 409 indicates duplicate or stale data. Reconnect to refresh. Search in the UI filters the loaded list.

Run tests/api/directory_test.py only against an isolated disposable SQL instance as in CI. Production identity, token issuance, user audit history, pagination and schema upgrades remain open.
