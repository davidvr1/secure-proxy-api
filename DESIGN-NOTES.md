# Design Notes

## 1. Architecture and request flow
`Endpoint` (bounded body read, correlation id) → `ProxyExecutor` → `IOperationConfigProvider` (cached immutable snapshot) → validators → `UpstreamUriBuilder` → `IHttpClientFactory` client → bounded response read → audit.

`ProxyExecutor.RunAsync` order. **Nothing reaches the network before step 8.**
1. Body size (global cap) and `Content-Type: application/json`
2. Strict envelope parse (`UnmappedMemberHandling.Disallow`); `clientId` pattern `^[A-Za-z0-9._-]{1,100}$`
3. Operation lookup by exact (ordinal) key – unknown → 404
4. Operation enabled, destination enabled, HTTP method in `{GET,POST,PUT,PATCH,DELETE}` (config error → 500, fail closed)
5. Per-operation `MaxRequestBytes`
6. Plain `json` or AES-256-GCM decrypt (key from `IKeySource`)
7. Parameter validation (types, ranges, lengths, regex with timeout, location, unknowns rejected, `urlId` mandatory)
8. URI built from trusted config + validated values; origin and base-path re-checked; allow-listed headers selected → only now an `HttpRequestMessage` is created.

## 2. Interpretations of ambiguous requirements (to be confirmed)
* **`json` must contain `urlId`**: `json` is an object of caller parameters; `urlId` is a mandatory key. If an operation has a rule named `urlId` it is validated by that rule (and can be a path/query/body parameter); otherwise it must match `^[A-Za-z0-9_-]{1,64}$` and is not forwarded. It is *not* a destination selector, because the caller must never choose the destination.
* **Encryption**: the assessment mentions AES-GCM tag validation but does not define the wire format. Chosen: `encryptedPayload{nonce,ciphertext,tag}` base64, 256-bit key, 96-bit nonce, 128-bit tag, **associated data = operation key**, so a valid ciphertext cannot be replayed against another operation.

## 3. Security decisions
| Threat | Mitigation |
|---|---|
| Caller picks URL / method / path | Envelope is a closed schema; URL, method and path template come only from the database |
| SSRF via parameters | Path values restricted to `[A-Za-z0-9._~-]`, `.`/`..` rejected (`/ \ %` can't pass), values `EscapeDataString`-ed, final URI must have the destination's origin and stay under its base path |
| SSRF via redirects | `AllowAutoRedirect = false`; 3xx is returned, never followed |
| Header injection / credential leak | Per-operation allow-list; Authorization, Cookie, Host, hop-by-hop, X-Forwarded-* can never be forwarded even if configured; CR/LF/control chars rejected |
| Parameter smuggling | Unknown parameters rejected unless the operation opts in; unknown values go to the body only for body methods |
| ReDoS | Every regex has a 100 ms timeout |
| Key exposure | Only a `KeyReference` is stored; keys come from configuration/secret manager and are zeroed after use; keys/payloads never logged |
| Info leakage | Errors are `{code,message,correlationId}` with fixed messages; connection errors never echo hostnames |
| Data in transit | Only https destinations are accepted; a configured http destination fails closed (500) |
| Fail open | Config unreadable & not cached → 503; bad method/template/key → 500; admin API disabled if no admin key |
| Case-insensitive collation | Operation keys are re-compared with ordinal equality after the query |

## 4. Reliability
* **Timeouts / cancellation**: the destination's `TimeoutMs` and the request's `RequestAborted` are linked. Caller cancellation → audit `CallerCancelled` (499, nobody receives it); timeout → 504 `UpstreamTimeout`. `HttpClient.Timeout` is infinite so the two cases stay distinguishable.
* **HttpClient lifecycle**: named client via `IHttpClientFactory`, `SocketsHttpHandler` with `PooledConnectionLifetime` 5 min.
* **Size limits**: Kestrel `MaxRequestBodySize` + explicit bounded read (global cap) + per-operation `MaxRequestBytes`. Kestrel's limit is set 16 KB **above** the proxy's global cap, so the proxy's own bounded read always trips first on a chunked body and answers a clean 413 that is audited (if Kestrel's limit were equal, Kestrel could throw first and the answer would be 500 with no audit; a `BadHttpRequestException` 413 is also mapped to the same 413 as a safety net). Responses are read through a counting loop with a hard cap (`Content-Length` pre-check, decompressed bytes counted). *Trade-off*: the response is buffered up to the cap (default 5 MB) so a clean 502 can be returned if the cap is exceeded; true streaming would have committed the status code before the overflow was known.
* **Retries / idempotency**: the proxy performs **no automatic retries**. Safe to retry (by the *caller*): connection failures where the request was never sent, and idempotent methods (GET/PUT/DELETE) on timeouts. POST/PATCH must not be retried blindly. Where the upstream supports it, add `Idempotency-Key` to the operation's header allow-list; the caller-supplied key is forwarded unchanged and the upstream deduplicates.
* **Configuration cache**: immutable snapshots in `IMemoryCache`, 30 s TTL, negative results are not cached. The instance that handles an admin update invalidates immediately; other instances converge within the TTL (**eventual consistency, max staleness = TTL**). Known gap: no cache stampede protection on a cold key (acceptable with the rate limiter; could add per-key `Lazy`).
* **Concurrency**: `Operation` and `Destination` carry an app-managed `Guid ConcurrencyToken` (EF `IsConcurrencyToken`). The admin endpoint sets the *original* value from the caller's token; a stale token → `DbUpdateConcurrencyException` → **409**. A Guid was chosen over `rowversion` so the same model runs under SQLite in tests; with SQL Server it is a one-line change to `byte[]` + `IsRowVersion()`.
* **In-flight requests when an operation/destination is disabled**: a request holds an immutable snapshot, so requests already past step 8 finish normally; new requests are rejected as soon as the cache entry is invalidated/expired.
* **Resilience**: implemented – per-IP fixed-window rate limit and a global concurrency limit (429). Not implemented, by design – circuit breaker: it would be added per destination, counting only connection failures/timeouts/5xx, returning 503 while open, and must **never** be combined with retries for non-idempotent operations.

## 5. Audit and observability
* Structured logging (`ILogger` message templates) with correlation id (`X-Correlation-Id` if it matches `^[A-Za-z0-9-]{8,64}$`, otherwise generated; echoed in responses and in the `X-Correlation-Id` sent upstream).
* **Audit policy**: *every* attempt – success, rejection (including rate-limit 429, operation key `(rate-limited)`), upstream error, timeout, cancellation – produces a `RequestLog` row (metadata only: correlation id, operation key, destination id, timestamps, duration, forwarded flag, upstream status, proxy status, outcome, reason). No payloads, headers, keys or credentials.
* **If SQL Server is unavailable**: audit persistence is **buffered, best-effort**. Records go to a bounded in-memory channel (10 000) and a background writer retries 3× with back-off; on overflow/exhaustion records are dropped, counted (`Dropped`) and logged as metadata-only error lines. Consequence: availability of the proxy does not depend on the audit DB, but a crash during an outage can lose buffered records. If the business required *guaranteed* audit, the alternative is a write-ahead outbox (local durable queue) or fail-closed (reject forwarding when the audit store is down) – at a clear availability cost. (Config reads also need SQL; with a cold cache the proxy fails closed with 503. Observed in a manual run with an unreachable server: 503 after about 5 seconds, the SQL connection timeout; malformed requests are still answered with 400 because they never need the database.) During a 429 flood the audit buffer can fill; extra records are dropped and logged, which is consistent with the best-effort policy.

## 6. Configuration history
`ConfigurationChange` rows (entity type, key, UTC time, actor, human-readable summary of old→new values) are written in the **same transaction** as the change, so a conflicting (rolled-back) update leaves no history. Secrets are never part of the summary. Currently implemented for operation updates through the admin endpoint; destination changes would follow the same pattern.

## 7. Known limitations
* No caller authentication on `/api/proxy/execute` (the `clientId` is an operation key, not a credential). A real deployment needs an API key, mTLS or JWT mapped to the operations each client may call.
* The global concurrency limit is shared by all callers; one caller can fill it while an upstream is slow. Fix: per-IP or per-operation partitions.
* AES-GCM payloads can be replayed against the same operation (AAD binds only the operation). Fix: timestamp in the plaintext plus a short validity window.
* Request-body read failures (client abort, malformed chunked body) happen before the executor and are not audited.
* The destination base URL is trusted configuration; no deny-list for loopback or private ranges.
* See DEFECT-REPORT sections D2 and E for the full list.
* Per-IP rate limiting sees the proxy's own address when the API runs behind a reverse proxy, unless forwarded-headers handling is configured.
* No cache-stampede protection on a cold key.
* Automated tests run on SQLite with the config cache disabled; the cache path, SQL Server collation and `rowversion` are not covered by automated tests.
* Destination authentication profiles / permitted ports are not implemented (origin equality already pins scheme+host+port).
* Admin API uses a shared secret header – a real deployment should use proper authN/Z.
* Only the operation update path is exposed through the admin API; other configuration is managed in the database.
* Responses are buffered up to the cap (see section 4).

## 8. Planned: caller authentication (not implemented)
The assignment text does not ask for caller authentication, and a real identity provider cannot be part of a setup that must run on a clean machine, so this is a design only. It is the biggest gap listed in section 7.
1. **Token validation.** OAuth 2.0 client-credentials (service to service) with JWT bearer tokens from an identity provider, validated with `AddAuthentication().AddJwtBearer(...)` (issuer, audience, signature, expiry).
2. **Authorization per operation.** Each token carries scopes or claims such as `proxy:customer.get`. After the envelope is parsed and before the operation is executed (step 2 of the pipeline), a policy checks that the requested `clientId` is among the operations the token allows. A failure returns 401 or 403 and the destination receives nothing.
3. **Audit.** A new `CallerId` column in `RequestLog` holds the client identifier taken from the token (never the token itself).
4. **Rate limiting** per authenticated client instead of per IP, which also removes the need for forwarded-headers handling when the API runs behind a reverse proxy.
5. **Replay.** The token's `jti` and expiry, together with a timestamp inside the encrypted payload, would also narrow the replay gap described in section 7.
Tests would need an authentication stub in `ProxyFactory`, and every rejection test would keep asserting that the fake destination received zero requests. In an enterprise setup an API gateway or mutual TLS in front of the proxy is a common alternative or addition.
