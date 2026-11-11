using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SecureProxy.Api.Audit;
using SecureProxy.Api.Common;
using SecureProxy.Api.Config;
using SecureProxy.Api.Contracts;
using SecureProxy.Api.Domain;
using SecureProxy.Api.Security;

namespace SecureProxy.Api.Services;

public sealed class ProxyExecutor(
    IOperationConfigProvider configs,
    IKeySource keys,
    IHttpClientFactory httpFactory,
    IAuditSink audit,
    TimeProvider time,
    ILogger<ProxyExecutor> logger)
{
    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static readonly Regex ClientIdPattern =
        new(@"^[A-Za-z0-9._-]{1,100}\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private sealed class Trace
    {
        public string OperationKey = "(unparsed)";
        public int? DestinationId;
        public bool Forwarded;
        public int? UpstreamStatus;
        public string Outcome = "Rejected";
        public string Reason = "";
    }

    public async Task<ProxyResult> ExecuteAsync(ProxyCall call, CancellationToken callerCt)
    {
        var started = time.GetUtcNow().UtcDateTime;
        var sw = Stopwatch.StartNew();
        var trace = new Trace();
        var cid = call.CorrelationId;
        ProxyResult result;

        try
        {
            result = await RunAsync(call, trace, callerCt);
        }
        catch (ProxyRejectException ex)
        {
            trace.Outcome = ex.Outcome; trace.Reason = ex.Code;
            result = Fail(ex.Status, ex.Code, ex.Message, cid);
        }
        catch (ConfigUnavailableException ex)
        {
            logger.LogError(ex, "Configuration store unavailable. Correlation={CorrelationId}", cid);
            trace.Outcome = "ProxyFailure"; trace.Reason = "ConfigUnavailable";
            result = Fail(503, "ServiceUnavailable", "The service is temporarily unavailable.", cid);
        }
        catch (OperationCanceledException) when (callerCt.IsCancellationRequested)
        {
            trace.Outcome = "CallerCancelled"; trace.Reason = "ClientCancelled";
            result = Fail(499, "ClientCancelled", "The request was cancelled by the caller.", cid);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled proxy failure. Correlation={CorrelationId}", cid);
            trace.Outcome = "ProxyFailure"; trace.Reason = "InternalError";
            result = Fail(500, "InternalError", "An unexpected error occurred.", cid);
        }

        sw.Stop();
        audit.TryEnqueue(new RequestLog
        {
            CorrelationId = cid,
            OperationKey = trace.OperationKey,
            DestinationId = trace.DestinationId,
            StartedAtUtc = started,
            CompletedAtUtc = time.GetUtcNow().UtcDateTime,
            DurationMs = (int)sw.ElapsedMilliseconds,
            Forwarded = trace.Forwarded,
            UpstreamStatusCode = trace.UpstreamStatus,
            ProxyStatusCode = result.StatusCode,
            Outcome = trace.Outcome,
            Reason = trace.Reason
        });

        logger.LogInformation("Proxy {OperationKey} {Outcome} {Reason} proxyStatus={ProxyStatus} upstreamStatus={UpstreamStatus} forwarded={Forwarded} durationMs={DurationMs} correlation={CorrelationId}",
            trace.OperationKey, trace.Outcome, trace.Reason, result.StatusCode, trace.UpstreamStatus, trace.Forwarded, sw.ElapsedMilliseconds, cid);

        return result;
    }

    private async Task<ProxyResult> RunAsync(ProxyCall call, Trace trace, CancellationToken callerCt)
    {
        // ---------- 1. Envelope ----------
        if (call.BodyTooLarge) throw new ProxyRejectException(413, "RequestTooLarge", "The request body is too large.");
        if (!IsJson(call.ContentType)) throw new ProxyRejectException(415, "UnsupportedMediaType", "Content-Type must be application/json.");

        ProxyRequest? req;
        try { req = JsonSerializer.Deserialize<ProxyRequest>(call.Body, Strict); }
        catch (JsonException) { throw Reject.Invalid("The request body is not a valid request envelope."); }
        if (req?.ClientId is null || !ClientIdPattern.IsMatch(req.ClientId))
            throw Reject.Invalid("'clientId' is missing or malformed.");
        trace.OperationKey = req.ClientId;

        // ---------- 2. Trusted configuration ----------
        var op = await configs.GetAsync(req.ClientId, callerCt)
                 ?? throw new ProxyRejectException(404, "UnknownOperation", "The requested operation does not exist.");
        trace.DestinationId = op.DestinationId;

        if (!op.IsActive) throw new ProxyRejectException(403, "OperationDisabled", "The requested operation is disabled.");
        if (!op.DestinationActive) throw new ProxyRejectException(503, "DestinationUnavailable", "The destination for this operation is unavailable.");
        if (!MethodPolicy.Allowed.Contains(op.Method)) throw Reject.Misconfigured();
        if (call.Body.Length > op.MaxRequestBytes) throw new ProxyRejectException(413, "RequestTooLarge", "The request body is too large for this operation.");

        // ---------- 3. Payload (plain or AES-GCM) ----------
        JsonElement payload;
        if (op.EncryptionRequired)
        {
            if (req.Json is not null || req.EncryptedPayload is null) throw Reject.Invalid("This operation requires an encrypted payload.");
            if (op.KeyReference is null || !op.EncryptionProfileActive) throw Reject.Misconfigured();

            byte[] key;
            try { key = keys.GetKey(op.KeyReference); }
            catch (KeyUnavailableException) { throw Reject.Misconfigured(); }

            byte[] plain;
            try { plain = AesGcmPayload.Decrypt(key, req.EncryptedPayload, op.Key); }
            catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
            {
                throw new ProxyRejectException(400, "InvalidEncryptedPayload", "The encrypted payload is invalid.");
            }
            finally { CryptographicOperations.ZeroMemory(key); }

            try
            {
                using var doc = JsonDocument.Parse(plain);
                payload = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                throw new ProxyRejectException(400, "InvalidEncryptedPayload", "The encrypted payload is invalid.");
            }
        }
        else
        {
            if (req.EncryptedPayload is not null) throw Reject.Invalid("This operation does not accept an encrypted payload.");
            if (req.Json is null) throw Reject.Invalid("'json' is required.");
            payload = req.Json.Value;
        }

        // ---------- 4. Validation + URL/headers from trusted config ----------
        var parameters = ParameterValidator.Validate(op, payload);
        var uri = UpstreamUriBuilder.Build(op, parameters);
        var headers = HeaderPolicy.Select(op, call.Headers);

        // ===== Every check passed. Only now is an upstream request even constructed. =====
        using var msg = new HttpRequestMessage(new HttpMethod(op.Method), uri);
        msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        foreach (var h in headers) msg.Headers.TryAddWithoutValidation(h.Key, h.Value);
        msg.Headers.TryAddWithoutValidation("X-Correlation-Id", call.CorrelationId);
        if (MethodPolicy.HasBody(op.Method))
        {
            msg.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(parameters.Body));
            msg.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        }

        // ---------- 5. Send: destination timeout + caller cancellation ----------
        using var timeoutCts = new CancellationTokenSource(Math.Clamp(op.TimeoutMs, 100, 300_000));   // guard against 0/negative config
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(callerCt, timeoutCts.Token);
        var client = httpFactory.CreateClient("upstream");
        trace.Forwarded = true;

        try
        {
            using var resp = await client.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            trace.UpstreamStatus = (int)resp.StatusCode;

            if (resp.Content.Headers.ContentLength > op.MaxResponseBytes)
                throw new ProxyRejectException(502, "UpstreamResponseTooLarge", "The upstream response is too large.", "ProxyFailure");

            var bytes = await ReadBoundedAsync(resp.Content, op.MaxResponseBytes, linked.Token);
            trace.Outcome = (int)resp.StatusCode >= 400 ? "UpstreamError" : "Success";
            trace.Reason = trace.Outcome == "Success" ? "" : "UpstreamStatus" + (int)resp.StatusCode;

            // The upstream status is preserved and marked as coming from upstream.
            return new ProxyResult((int)resp.StatusCode, "upstream", bytes, resp.Content.Headers.ContentType?.ToString(), null);
        }
        catch (OperationCanceledException) when (!callerCt.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            throw new ProxyRejectException(504, "UpstreamTimeout", "The upstream service did not respond in time.", "Timeout");
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("Upstream connection failure. Destination={DestinationId} ErrorType={ErrorType}",
                op.DestinationId, ex.InnerException?.GetType().Name ?? ex.GetType().Name);
            throw new ProxyRejectException(502, "UpstreamUnreachable", "The upstream service could not be reached.", "ProxyFailure");
        }
        catch (InvalidDataException)
        {
            // corrupt gzip/deflate body from the upstream (AutomaticDecompression): the upstream's fault, so 502 not 500
            throw new ProxyRejectException(502, "UpstreamInvalidResponse", "The upstream response could not be read.", "ProxyFailure");
        }
        catch (IOException)
        {
            // connection dropped while the response body was being read
            throw new ProxyRejectException(502, "UpstreamUnreachable", "The upstream connection was interrupted.", "ProxyFailure");
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, int max, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int n;
        while ((n = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (ms.Length + n > max)
                throw new ProxyRejectException(502, "UpstreamResponseTooLarge", "The upstream response is too large.", "ProxyFailure");
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    private static bool IsJson(string? contentType) =>
        contentType is not null &&
        MediaTypeHeaderValue.TryParse(contentType, out var mt) &&
        string.Equals(mt.MediaType, "application/json", StringComparison.OrdinalIgnoreCase);

    private static ProxyResult Fail(int status, string code, string message, string cid) =>
        new(status, "proxy", null, null, new ProxyError(code, message, cid));
}
