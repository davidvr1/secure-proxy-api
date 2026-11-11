# Defect Report

The code was first written with AI help without a .NET SDK, so it was not built until 11/11/2026. Sections B and C are therefore split by *how* each issue was found. Nothing here was invented: every entry says how it was found and what covers it.

## A. Defects / ambiguities found in the assessment text
| # | Finding | How it was handled |
|---|---|---|
| 1 | The request example contains `"json": ???` - the shape of `json` is undefined | Treated as a JSON object of parameters; see DESIGN-NOTES section 2 |
| 2 | "Json must contain the urlId key" does not say what `urlId` means | Mandatory key, never a destination selector; see DESIGN-NOTES section 2 |
| 3 | Tests require "Invalid AES-GCM authentication tags", but the encrypted wire format is not defined | Defined `encryptedPayload{nonce,ciphertext,tag}` + AAD = operation key |
| 4 | Deliverables mention a "complete *modified* solution" and "defects discovered and fixed", but no base solution was supplied | Built from scratch; sections B and C list the issues found |
| 5 | Section numbering jumps from 9 to 13 | Assumed no content is missing |
| 6 | "take into circumstances data protection and more..." is open-ended | No payloads/secrets in logs or errors, encrypted-payload support, key references only, https-only destinations |

## B. Defects found by reviewing the code before the first build (fixed)
| # | Symptom | Cause | Fix | Covered by |
|---|---|---|---|---|
| 1 | A destination timeout of 0 or negative cancels every request at once | The configured value was used unchecked | Timeout clamped to 100 ms - 5 min | Code review only, no dedicated test |
| 2 | Connection dropped while reading the response body returned 500 | Only `HttpRequestException` was mapped to 502 | `IOException` is mapped to 502 `UpstreamUnreachable` | Code review only, no dedicated test |
| 3 | Visual Studio started the API in Production: no demo data, no user-secrets | No launch profile | Added `Properties/launchSettings.json` (Development) | Manual run (profile `https`) |
| 4 | A destination with a plain `http://` base URL was accepted | Only the scheme being http(s) was checked | Only `https` is accepted; otherwise fail closed | Existing URI-builder tests |

## C. Defects found while building and running (11/11/2026)
| # | Symptom | Cause | Fix | Covered by |
|---|---|---|---|---|
| 1 | `dotnet build` failed: `CS0103 'JsonUnmappedMemberHandling' does not exist` in `ProxyExecutor.cs` | Missing `using System.Text.Json.Serialization;` | Added the using. Build is now 0 errors, 0 warnings | The build itself; the strict-envelope tests (e.g. extra `url` property is rejected) |
| 2 | A chunked request body above the size limit could produce 500 instead of 413, with no audit record | Kestrel's `MaxRequestBodySize` was equal to the proxy limit, so Kestrel could throw before the proxy's own bounded read. **Predicted in review; I did not reproduce the 500 before fixing it.** | Kestrel limit = proxy limit + 16 KB margin; `BadHttpRequestException` (413) is also caught and mapped to the normal 413 + audit | Test `Chunked_body_over_the_global_limit_gets_413_is_audited_and_never_forwarded` (proves the proxy answers 413, audits it and forwards nothing). The Kestrel margin itself is **not** covered by an automated test (the test server has no Kestrel). I checked it by hand with `curl`: 1.2 MB chunked and 1.2 MB with Content-Length both returned 413 |
| 3 | Requests rejected by the rate limiter (429) left no audit record | `OnRejected` was not configured | `OnRejected` writes a metadata-only audit record (`Outcome=Rejected`, `Reason=RateLimited`) | Test `Rate_limited_request_gets_429_is_audited_and_never_forwarded` |

## D. Manual verification run (11/11/2026, API in Development, LocalDB)
All of the following behaved as designed: `customer.get` with `urlId=1` returned 200 from the upstream; `urlId=../x`, an extra `url` property, a missing `urlId` and an unknown parameter returned 400; an unknown operation 404; GET on `/api/proxy/execute` 405; `note.create` with a valid AES-GCM payload 201; a corrupted tag, a ciphertext bound to a different operation, and plain `json` on an encrypted operation all returned 400; the admin endpoint returned 401 without a key and 409 with a stale token; disabling `customer.get` through the admin endpoint made the next call return 403, and enabling it again restored 200; audit and configuration-history rows were written without payloads or secrets.

Observations (not defects):
* **SQL Server down.** Stopping LocalDB does not prove anything, because LocalDB restarts itself on the first connection. I used a second API instance pointed at an unreachable server instead: a request that needs configuration returned 503 `ServiceUnavailable`, and a malformed request still returned 400 without needing the database. The 503 took about 5 seconds (the SQL connection timeout), which is a known cost of failing closed.
* The upstream used in this run was the public demo API from the seeder (`jsonplaceholder.typicode.com`).

## D2. Review by three read-only AI agents (11/11/2026)
After the manual run I asked three separate AI agents (correctness, security, requirements traceability) to review the code without changing it. I checked their findings myself before acting. Fixed (items 1-3 from the agents, item 4 from the live QA run):
| # | Symptom | Cause | Fix | Covered by |
|---|---|---|---|---|
| 1 | `clientId` "customer.get
" got 404 instead of 400, and the newline went into the audit row and the log | The regex used `# Defect Report

The code was first written with AI help without a .NET SDK, so it was not built until 11/11/2026. Sections B and C are therefore split by *how* each issue was found. Nothing here was invented: every entry says how it was found and what covers it.

## A. Defects / ambiguities found in the assessment text
| # | Finding | How it was handled |
|---|---|---|
| 1 | The request example contains `"json": ???` - the shape of `json` is undefined | Treated as a JSON object of parameters; see DESIGN-NOTES section 2 |
| 2 | "Json must contain the urlId key" does not say what `urlId` means | Mandatory key, never a destination selector; see DESIGN-NOTES section 2 |
| 3 | Tests require "Invalid AES-GCM authentication tags", but the encrypted wire format is not defined | Defined `encryptedPayload{nonce,ciphertext,tag}` + AAD = operation key |
| 4 | Deliverables mention a "complete *modified* solution" and "defects discovered and fixed", but no base solution was supplied | Built from scratch; sections B and C list the issues found |
| 5 | Section numbering jumps from 9 to 13 | Assumed no content is missing |
| 6 | "take into circumstances data protection and more..." is open-ended | No payloads/secrets in logs or errors, encrypted-payload support, key references only, https-only destinations |

## B. Defects found by reviewing the code before the first build (fixed)
| # | Symptom | Cause | Fix | Covered by |
|---|---|---|---|---|
| 1 | A destination timeout of 0 or negative cancels every request at once | The configured value was used unchecked | Timeout clamped to 100 ms - 5 min | Code review only, no dedicated test |
| 2 | Connection dropped while reading the response body returned 500 | Only `HttpRequestException` was mapped to 502 | `IOException` is mapped to 502 `UpstreamUnreachable` | Code review only, no dedicated test |
| 3 | Visual Studio started the API in Production: no demo data, no user-secrets | No launch profile | Added `Properties/launchSettings.json` (Development) | Manual run (profile `https`) |
| 4 | A destination with a plain `http://` base URL was accepted | Only the scheme being http(s) was checked | Only `https` is accepted; otherwise fail closed | Existing URI-builder tests |

## C. Defects found while building and running (11/11/2026)
| # | Symptom | Cause | Fix | Covered by |
|---|---|---|---|---|
| 1 | `dotnet build` failed: `CS0103 'JsonUnmappedMemberHandling' does not exist` in `ProxyExecutor.cs` | Missing `using System.Text.Json.Serialization;` | Added the using. Build is now 0 errors, 0 warnings | The build itself; the strict-envelope tests (e.g. extra `url` property is rejected) |
| 2 | A chunked request body above the size limit could produce 500 instead of 413, with no audit record | Kestrel's `MaxRequestBodySize` was equal to the proxy limit, so Kestrel could throw before the proxy's own bounded read. **Predicted in review; I did not reproduce the 500 before fixing it.** | Kestrel limit = proxy limit + 16 KB margin; `BadHttpRequestException` (413) is also caught and mapped to the normal 413 + audit | Test `Chunked_body_over_the_global_limit_gets_413_is_audited_and_never_forwarded` (proves the proxy answers 413, audits it and forwards nothing). The Kestrel margin itself is **not** covered by an automated test (the test server has no Kestrel). I checked it by hand with `curl`: 1.2 MB chunked and 1.2 MB with Content-Length both returned 413 |
| 3 | Requests rejected by the rate limiter (429) left no audit record | `OnRejected` was not configured | `OnRejected` writes a metadata-only audit record (`Outcome=Rejected`, `Reason=RateLimited`) | Test `Rate_limited_request_gets_429_is_audited_and_never_forwarded` |

## D. Manual verification run (11/11/2026, API in Development, LocalDB)
All of the following behaved as designed: `customer.get` with `urlId=1` returned 200 from the upstream; `urlId=../x`, an extra `url` property, a missing `urlId` and an unknown parameter returned 400; an unknown operation 404; GET on `/api/proxy/execute` 405; `note.create` with a valid AES-GCM payload 201; a corrupted tag, a ciphertext bound to a different operation, and plain `json` on an encrypted operation all returned 400; the admin endpoint returned 401 without a key and 409 with a stale token; disabling `customer.get` through the admin endpoint made the next call return 403, and enabling it again restored 200; audit and configuration-history rows were written without payloads or secrets.

Observations (not defects):
* **SQL Server down.** Stopping LocalDB does not prove anything, because LocalDB restarts itself on the first connection. I used a second API instance pointed at an unreachable server instead: a request that needs configuration returned 503 `ServiceUnavailable`, and a malformed request still returned 400 without needing the database. The 503 took about 5 seconds (the SQL connection timeout), which is a known cost of failing closed.
* The upstream used in this run was the public demo API from the seeder (`jsonplaceholder.typicode.com`).

, which also matches before a final newline | `\z` instead of `# Defect Report

The code was first written with AI help without a .NET SDK, so it was not built until 11/11/2026. Sections B and C are therefore split by *how* each issue was found. Nothing here was invented: every entry says how it was found and what covers it.

## A. Defects / ambiguities found in the assessment text
| # | Finding | How it was handled |
|---|---|---|
| 1 | The request example contains `"json": ???` - the shape of `json` is undefined | Treated as a JSON object of parameters; see DESIGN-NOTES section 2 |
| 2 | "Json must contain the urlId key" does not say what `urlId` means | Mandatory key, never a destination selector; see DESIGN-NOTES section 2 |
| 3 | Tests require "Invalid AES-GCM authentication tags", but the encrypted wire format is not defined | Defined `encryptedPayload{nonce,ciphertext,tag}` + AAD = operation key |
| 4 | Deliverables mention a "complete *modified* solution" and "defects discovered and fixed", but no base solution was supplied | Built from scratch; sections B and C list the issues found |
| 5 | Section numbering jumps from 9 to 13 | Assumed no content is missing |
| 6 | "take into circumstances data protection and more..." is open-ended | No payloads/secrets in logs or errors, encrypted-payload support, key references only, https-only destinations |

## B. Defects found by reviewing the code before the first build (fixed)
| # | Symptom | Cause | Fix | Covered by |
|---|---|---|---|---|
| 1 | A destination timeout of 0 or negative cancels every request at once | The configured value was used unchecked | Timeout clamped to 100 ms - 5 min | Code review only, no dedicated test |
| 2 | Connection dropped while reading the response body returned 500 | Only `HttpRequestException` was mapped to 502 | `IOException` is mapped to 502 `UpstreamUnreachable` | Code review only, no dedicated test |
| 3 | Visual Studio started the API in Production: no demo data, no user-secrets | No launch profile | Added `Properties/launchSettings.json` (Development) | Manual run (profile `https`) |
| 4 | A destination with a plain `http://` base URL was accepted | Only the scheme being http(s) was checked | Only `https` is accepted; otherwise fail closed | Existing URI-builder tests |

## C. Defects found while building and running (11/11/2026)
| # | Symptom | Cause | Fix | Covered by |
|---|---|---|---|---|
| 1 | `dotnet build` failed: `CS0103 'JsonUnmappedMemberHandling' does not exist` in `ProxyExecutor.cs` | Missing `using System.Text.Json.Serialization;` | Added the using. Build is now 0 errors, 0 warnings | The build itself; the strict-envelope tests (e.g. extra `url` property is rejected) |
| 2 | A chunked request body above the size limit could produce 500 instead of 413, with no audit record | Kestrel's `MaxRequestBodySize` was equal to the proxy limit, so Kestrel could throw before the proxy's own bounded read. **Predicted in review; I did not reproduce the 500 before fixing it.** | Kestrel limit = proxy limit + 16 KB margin; `BadHttpRequestException` (413) is also caught and mapped to the normal 413 + audit | Test `Chunked_body_over_the_global_limit_gets_413_is_audited_and_never_forwarded` (proves the proxy answers 413, audits it and forwards nothing). The Kestrel margin itself is **not** covered by an automated test (the test server has no Kestrel). I checked it by hand with `curl`: 1.2 MB chunked and 1.2 MB with Content-Length both returned 413 |
| 3 | Requests rejected by the rate limiter (429) left no audit record | `OnRejected` was not configured | `OnRejected` writes a metadata-only audit record (`Outcome=Rejected`, `Reason=RateLimited`) | Test `Rate_limited_request_gets_429_is_audited_and_never_forwarded` |

## D. Manual verification run (11/11/2026, API in Development, LocalDB)
All of the following behaved as designed: `customer.get` with `urlId=1` returned 200 from the upstream; `urlId=../x`, an extra `url` property, a missing `urlId` and an unknown parameter returned 400; an unknown operation 404; GET on `/api/proxy/execute` 405; `note.create` with a valid AES-GCM payload 201; a corrupted tag, a ciphertext bound to a different operation, and plain `json` on an encrypted operation all returned 400; the admin endpoint returned 401 without a key and 409 with a stale token; disabling `customer.get` through the admin endpoint made the next call return 403, and enabling it again restored 200; audit and configuration-history rows were written without payloads or secrets.

Observations (not defects):
* **SQL Server down.** Stopping LocalDB does not prove anything, because LocalDB restarts itself on the first connection. I used a second API instance pointed at an unreachable server instead: a request that needs configuration returned 503 `ServiceUnavailable`, and a malformed request still returned 400 without needing the database. The 503 took about 5 seconds (the SQL connection timeout), which is a known cost of failing closed.
* The upstream used in this run was the public demo API from the seeder (`jsonplaceholder.typicode.com`).

 in the clientId, correlation-id and parameter regexes | `ClientId_with_a_trailing_or_embedded_newline_...` (failed before the fix: expected 400, got 404) |
| 2 | The admin key comparison leaked the key length | `FixedTimeEquals` returns early when the lengths differ | Both sides are hashed with SHA-256 first | No dedicated test (the existing admin tests still pass) |
| 3 | A corrupt gzip/deflate body from the upstream would give 500 instead of 502 | `InvalidDataException` was not mapped | Mapped to 502 `UpstreamInvalidResponse` | Not covered by an automated test: the test upstream bypasses the decompression handler. Reported by an agent, I did not reproduce it |

| 4 | PUT on the admin endpoint with malformed JSON: 500 `InternalError` in Development (found by the live QA run); in other environments a 400 with an empty body, not the standard error shape | Binding errors only throw in Development by default, and the exception handler turned every exception into 500 | `RouteHandlerOptions.ThrowOnBadRequest = true` in all environments, and the exception handler keeps the 4xx status of a `BadHttpRequestException` with the standard `InvalidRequest` body | `Admin_request_with_malformed_json_gets_400_not_500` (failed before the fix: empty body), plus a manual check on the real server |

Reported and checked, but NOT fixed (known limitations, also in DESIGN-NOTES section 7):
* No caller authentication on `/api/proxy/execute`: any caller who can reach the API can use every non-encrypted operation. Out of scope for the assignment text; a real deployment needs an API key, mTLS or JWT mapped to allowed operations.
* The global concurrency limit (100) is shared by all callers, so one caller can fill it while an upstream is slow. A per-IP or per-operation partition would fix it.
* An AES-GCM payload can be replayed against the same operation (the AAD only stops replay across operations). A timestamp inside the plaintext plus a short window would fix it.
* Failures while reading the request body (client drops the connection, malformed chunked body) happen before the executor, so they are not audited and a non-413 `BadHttpRequestException` can end as 500.
* After an admin change a request that was loading the old row at that moment can put the old snapshot back in the cache for up to the TTL (narrow race).
* A rule for a header in the never-forward list that is marked Required is silently skipped, not rejected.
* The per-operation size limit is measured on the whole envelope, so for encrypted operations (base64) it is stricter than the plaintext size.
* The destination base URL is trusted: a loopback or private address would be accepted if someone put it in the database.
* A missing destination row cannot happen (required foreign key, restricted delete), so there is no dedicated handling or test.
Claimed by an agent and rejected after checking: audit retries reusing entities (the ids are Guids set in the constructor, so there is no identity-insert problem).

## D3. Live QA run (11/11/2026, real server, Development, LocalDB)
59 black-box checks against the running API (envelope, parameters, encrypted operation, methods, admin endpoint, response headers, size limit). 58 passed on the first run; the one failure is defect D2-4 above (now fixed and re-checked by hand). The run included the known limitation that the same encrypted payload can be replayed (it returned 201 twice). The rate limiter is covered by an automated test only, not by the live run. A PUT without a JSON content type on the admin endpoint returns 415 with an empty body (framework answer, not our error shape).

## E. Open points (not fixed)
* Per-IP rate limit needs forwarded-headers handling behind a reverse proxy (otherwise all callers share one IP).
* No cache-stampede protection on a cold key.
* Tests run on SQLite with the config cache off; SQL Server specifics (key case-sensitivity, concurrency token as `rowversion`) are not covered by automated tests. The manual run above used SQL Server LocalDB, which covers the basic path only.
* The timeout test uses 200 ms and may be flaky on a slow machine.
* A flood of 429 responses also produces audit records; if the audit buffer is full they are dropped and logged (best-effort policy).
