# Enterprise Secure Proxy Web API

Configuration-driven, secure-by-default, fail-closed proxy. C# / .NET 8, ASP.NET Core minimal API, EF Core 8, SQL Server.

* `POST /api/proxy/execute` – the only proxy endpoint.
* `PUT  /api/admin/operations/{key}` – change an operation (enable/disable, size limit) with optimistic concurrency (409 on stale token). Requires `X-Admin-Key`.

## Prerequisites
* .NET 8 SDK, Visual Studio 2022 (17.8+) or `dotnet` CLI
* SQL Server (LocalDB, Express or full). Default connection string uses LocalDB – change `ConnectionStrings:ProxyDb` in `src/SecureProxy.Api/appsettings.json` if needed.
* `dotnet tool install --global dotnet-ef` (to apply the migration; needed for step 3)

## Setup
```powershell
# 1. restore + build
dotnet build SecureProxy.sln

# 2. secrets (never committed). Admin key + a 256-bit AES key for the demo encryption profile
cd src/SecureProxy.Api
dotnet user-secrets set "Admin:ApiKey" "<long random string>"
dotnet user-secrets set "ProxyKeys:DemoKey" "<base64 of 32 random bytes>"   # e.g. openssl rand -base64 32, or in PowerShell: [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
cd ../..

# 3. schema: the InitialCreate migration is committed in Data/Migrations; apply it
#    (an idempotent T-SQL script of the same schema is in db/schema.sql)
dotnet ef database update --project src/SecureProxy.Api

# 4. run (Development environment seeds demo operations customer.get and note.create)
dotnet run --project src/SecureProxy.Api
```
In Development the app also applies migrations and seeds demo data on start. Use `https://localhost:7100` (or `http://localhost:5100`) from `launchSettings.json`.

## Try it
```bash
curl -k -X POST https://localhost:7100/api/proxy/execute \
  -H "Content-Type: application/json" \
  -d '{"clientId":"customer.get","json":{"urlId":"1"}}'
```
Response header `X-Proxy-Source` is `upstream` when the body/status come from the destination, `proxy` when the proxy itself generated the answer (`{"error":{"code","message","correlationId"}}`).

### Request contract
```json
{ "clientId": "customer.get", "json": { "urlId": "1", "expand": "details" } }
```
For operations with `EncryptionRequired`, replace `json` with `encryptedPayload` (`nonce` 12 bytes, `ciphertext`, `tag` 16 bytes, all base64; AES-256-GCM; associated data = the `clientId` bytes in UTF-8). The decrypted plaintext is the same JSON object that would otherwise be in `json`.
Any other property in the envelope (`url`, `method`, `path`, `headers`, ...) is rejected.

## Tests
```powershell
dotnet test SecureProxy.sln
```
Tests use `WebApplicationFactory`, an in-memory SQLite database and a recording fake upstream (`RecordingHandler`). For **every** rejection test they assert the fake upstream received **zero** requests – the status code alone is never treated as proof.

## Documents
* `DESIGN-NOTES.md` – architecture, security/reliability decisions, audit policy, trade-offs
* `DEFECT-REPORT.md` – defects / ambiguities found
* `AI-USAGE.md` – AI usage declaration
