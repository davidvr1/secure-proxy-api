using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SecureProxy.Api.Contracts;
using SecureProxy.Api.Data;
using SecureProxy.Api.Services;

namespace SecureProxy.Tests;

public class ProxyTests
{
    private static ProxyFactory NewFactory() => new ProxyFactory().Initialize();
    private static object Customer(string urlId = "123") => new { clientId = "customer.get", json = new { urlId } };

    // ---------- forwarding ----------

    [Fact]
    public async Task Valid_configured_operation_is_forwarded()
    {
        using var f = NewFactory();
        Seed.Standard(f);
        var resp = await Http.Post(f.CreateClient(), Customer("123"), r => r.Headers.Add("X-Correlation-Id", "corr-12345678"));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("upstream", Http.Source(resp));
        var up = Assert.Single(f.Upstream.Requests);
        Assert.Equal("GET", up.Method);
        Assert.Equal("https://upstream.test/api/customers/123", up.Uri.ToString());
        Assert.Equal("corr-12345678", up.Headers["X-Correlation-Id"]);
    }

    [Fact]
    public async Task Valid_encrypted_payload_is_decrypted_and_forwarded()
    {
        using var f = NewFactory();
        Seed.Secure(f);
        var resp = await Http.Post(f.CreateClient(), Http.Encrypt("customer.secure", "{\"urlId\":\"42\",\"note\":\"hello\"}"));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var up = Assert.Single(f.Upstream.Requests);
        Assert.Equal("POST", up.Method);
        Assert.Equal("https://upstream.test/api/customers/42/notes", up.Uri.ToString());
        Assert.Equal("{\"note\":\"hello\"}", up.Body);
    }

    [Fact]
    public async Task Query_values_are_encoded()
    {
        using var f = NewFactory();
        Seed.Standard(f);
        var resp = await Http.Post(f.CreateClient(), new { clientId = "customer.get", json = new { urlId = "1", expand = "a&admin=true" } });

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("?expand=a%26admin%3Dtrue", Assert.Single(f.Upstream.Requests).Uri.Query);
    }

    // ---------- rejections: the destination must NEVER receive the request ----------

    [Fact]
    public async Task Unknown_operation_is_rejected()
    {
        using var f = NewFactory();
        Seed.Standard(f);
        var resp = await Http.Post(f.CreateClient(), new { clientId = "does.not.exist", json = new { urlId = "1" } });

        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
        Assert.Equal("UnknownOperation", await Http.ErrorCode(resp));
        Assert.Equal("proxy", Http.Source(resp));
        Assert.Empty(f.Upstream.Requests);
    }

    [Fact]
    public async Task Disabled_operation_is_rejected()
    {
        using var f = NewFactory();
        Seed.Standard(f, (_, o) => o.IsActive = false);
        var resp = await Http.Post(f.CreateClient(), Customer());

        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        Assert.Equal("OperationDisabled", await Http.ErrorCode(resp));
        Assert.Empty(f.Upstream.Requests);
    }

    [Fact]
    public async Task Disabled_destination_is_rejected()
    {
        using var f = NewFactory();
        Seed.Standard(f, (d, _) => d.IsActive = false);
        var resp = await Http.Post(f.CreateClient(), Customer());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, resp.StatusCode);
        Assert.Equal("DestinationUnavailable", await Http.ErrorCode(resp));
        Assert.Empty(f.Upstream.Requests);
    }

    [Fact]
    public async Task Caller_supplied_destination_url_cannot_override_configuration()
    {
        using var f = NewFactory();
        Seed.Standard(f);
        var client = f.CreateClient();

        // (a) envelope-level override attempts are rejected outright
        var r1 = await Http.Post(client, new { clientId = "customer.get", url = "https://evil.test/", json = new { urlId = "1" } });
        var r2 = await Http.Post(client, new { clientId = "customer.get", baseUrl = "https://evil.test/", json = new { urlId = "1" } });
        Assert.Equal(HttpStatusCode.BadRequest, r1.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, r2.StatusCode);
        // (b) override attempt inside the payload: unknown parameter => rejected by default
        var r3 = await Http.Post(client, new { clientId = "customer.get", json = new { urlId = "1", url = "https://evil.test/" } });
        Assert.Equal(HttpStatusCode.BadRequest, r3.StatusCode);

        Assert.Empty(f.Upstream.Requests);
    }

    [Fact]
    public async Task Unknown_parameter_that_looks_like_a_url_never_changes_the_destination_even_when_unknowns_are_allowed()
    {
        using var f = NewFactory();
        Seed.Standard(f, (_, o) => { o.Method = "POST"; o.AllowUnknownParameters = true; });
        var resp = await Http.Post(f.CreateClient(), new { clientId = "customer.get", json = new { urlId = "1", destinationUrl = "https://evil.test/" } });

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var up = Assert.Single(f.Upstream.Requests);
        Assert.Equal("upstream.test", up.Uri.Host);
    }

    [Fact]
    public async Task Invalid_or_disallowed_http_method_is_rejected()
    {
        using var f = NewFactory();
        Seed.Standard(f);
        var client = f.CreateClient();

        // caller cannot choose the method
        var r1 = await Http.Post(client, new { clientId = "customer.get", method = "DELETE", json = new { urlId = "1" } });
        Assert.Equal(HttpStatusCode.BadRequest, r1.StatusCode);

        // proxy endpoint itself only accepts POST
        var r2 = await client.GetAsync("/api/proxy/execute");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, r2.StatusCode);

        Assert.Empty(f.Upstream.Requests);
    }

    [Fact]
    public async Task Operation_configured_with_a_disallowed_method_fails_closed()
    {
        using var f = NewFactory();
        Seed.Standard(f, (_, o) => o.Method = "TRACE");
        var resp = await Http.Post(f.CreateClient(), Customer());

        Assert.Equal(HttpStatusCode.InternalServerError, resp.StatusCode);
        Assert.Equal("OperationMisconfigured", await Http.ErrorCode(resp));
        Assert.Empty(f.Upstream.Requests);
    }

    [Fact]
    public async Task Missing_required_parameters_are_rejected()
    {
        using var f = NewFactory();
        Seed.Standard(f, (_, o) => o.ParameterRules.Add(new Api.Domain.ParameterRule
        {
            Name = "mustHave", Location = Api.Domain.ParameterLocation.Query, Type = Api.Domain.ParameterType.String, Required = true
        }));
        var client = f.CreateClient();

        var noUrlId = await Http.Post(client, new { clientId = "customer.get", json = new { mustHave = "x" } });
        var noRequired = await Http.Post(client, Customer());
        Assert.Equal(HttpStatusCode.BadRequest, noUrlId.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noRequired.StatusCode);
        Assert.Empty(f.Upstream.Requests);
    }

    [Fact]
    public async Task Unknown_parameters_are_rejected_by_default_and_dropped_for_bodyless_methods_when_allowed()
    {
        using var f = NewFactory();
        Seed.Standard(f);
        var rejected = await Http.Post(f.CreateClient(), new { clientId = "customer.get", json = new { urlId = "1", surprise = "x" } });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Empty(f.Upstream.Requests);

        using var f2 = NewFactory();
        Seed.Standard(f2, (_, o) => o.AllowUnknownParameters = true);
        var allowed = await Http.Post(f2.CreateClient(), new { clientId = "customer.get", json = new { urlId = "1", surprise = "x" } });
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        var up = Assert.Single(f2.Upstream.Requests);
        Assert.DoesNotContain("surprise", up.Uri.ToString());
    }

    [Theory]
    [InlineData("../admin")]
    [InlineData("..%2Fadmin")]
    [InlineData("%2e%2e")]
    [InlineData("a/b")]
    [InlineData("..\\x")]
    [InlineData("..")]
    [InlineData(".")]
    public async Task Path_traversal_attempts_are_rejected(string urlId)
    {
        using var f = NewFactory();
        Seed.Standard(f);
        var resp = await Http.Post(f.CreateClient(), Customer(urlId));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.Empty(f.Upstream.Requests);
    }

    [Fact]
    public async Task Disallowed_headers_are_not_forwarded()
    {
        using var f = NewFactory();
        Seed.Standard(f);
        var resp = await Http.Post(f.CreateClient(), Customer(), r =>
        {
            r.Headers.Add("X-Tenant-Id", "tenant-7");          // allow-listed
            r.Headers.Add("Authorization", "Bearer TOPSECRET");
            r.Headers.Add("Cookie", "session=abc");
            r.Headers.Add("X-Forwarded-For", "6.6.6.6");
            r.Headers.Add("X-Not-Allowed", "nope");
        });

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var h = Assert.Single(f.Upstream.Requests).Headers;
        Assert.Equal("tenant-7", h["X-Tenant-Id"]);
        foreach (var banned in new[] { "Authorization", "Cookie", "X-Forwarded-For", "X-Not-Allowed", "Host" })
            Assert.False(h.ContainsKey(banned), $"{banned} must not be forwarded");
    }

    [Fact]
    public async Task Invalid_AES_GCM_authentication_tag_is_rejected()
    {
        using var f = NewFactory();
        Seed.Secure(f);
        var resp = await Http.Post(f.CreateClient(), Http.Encrypt("customer.secure", "{\"urlId\":\"1\",\"note\":\"x\"}", corruptTag: true));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.Equal("InvalidEncryptedPayload", await Http.ErrorCode(resp));
        Assert.Empty(f.Upstream.Requests);
    }

    [Fact]
    public async Task Invalid_encrypted_payloads_are_never_forwarded()
    {
        using var f = NewFactory();
        Seed.Secure(f);
        var client = f.CreateClient();

        var cases = new List<object>
        {
            Http.Encrypt("customer.secure", "{\"urlId\":\"1\",\"note\":\"x\"}", key: new byte[32]),                         // wrong key
            Http.Encrypt("customer.secure", "{\"urlId\":\"1\",\"note\":\"x\"}", aad: "some.other.operation"),               // bound to another operation
            Http.Encrypt("customer.secure", "this is not json"),                                                             // decrypts, not JSON
            Http.Encrypt("customer.secure", "{\"urlId\":\"../x\",\"note\":\"x\"}"),                                          // decrypts, fails validation
            new { clientId = "customer.secure", encryptedPayload = new { nonce = "AAAA", ciphertext = "AAAA", tag = "AAAA" } }, // bad dimensions
            new { clientId = "customer.secure", encryptedPayload = new { nonce = "!!!", ciphertext = "!!!", tag = "!!!" } },    // not base64
            new { clientId = "customer.secure", json = new { urlId = "1", note = "plaintext must not be accepted" } },          // plaintext on an encrypted op
        };

        foreach (var c in cases)
            Assert.Equal(HttpStatusCode.BadRequest, (await Http.Post(client, c)).StatusCode);

        Assert.Empty(f.Upstream.Requests);
    }

    [Fact]
    public async Task Request_too_large_and_wrong_content_type_are_rejected()
    {
        using var f = NewFactory();
        Seed.Standard(f, (_, o) => o.MaxRequestBytes = 20);
        var client = f.CreateClient();

        var tooLarge = await Http.Post(client, Customer());
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);

        var wrongType = await client.PostAsync("/api/proxy/execute",
            new StringContent("{\"clientId\":\"customer.get\",\"json\":{\"urlId\":\"1\"}}", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrongType.StatusCode);

        Assert.Empty(f.Upstream.Requests);
    }

    // ---------- upstream behaviour ----------

    [Fact]
    public async Task Upstream_timeout_returns_504()
    {
        using var f = NewFactory();
        Seed.Standard(f, (d, _) => d.TimeoutMs = 200);
        f.Upstream.Responder = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; };

        var resp = await Http.Post(f.CreateClient(), Customer());

        Assert.Equal(HttpStatusCode.GatewayTimeout, resp.StatusCode);
        Assert.Equal("UpstreamTimeout", await Http.ErrorCode(resp));
        Assert.Equal("proxy", Http.Source(resp));
        var log = Assert.Single(f.Audit.Items);
        Assert.Equal("Timeout", log.Outcome);
        Assert.True(log.Forwarded);
    }

    [Fact]
    public async Task Upstream_http_errors_are_preserved_and_marked_as_upstream()
    {
        using var f = NewFactory();
        Seed.Standard(f);
        f.Upstream.Responder = (_, _) => Task.FromResult(RecordingHandler.Json(HttpStatusCode.NotFound, "{\"detail\":\"no such customer\"}"));

        var resp = await Http.Post(f.CreateClient(), Customer());

        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
        Assert.Equal("upstream", Http.Source(resp));
        Assert.Contains("no such customer", await resp.Content.ReadAsStringAsync());
        var log = Assert.Single(f.Audit.Items);
        Assert.Equal("UpstreamError", log.Outcome);
        Assert.Equal(404, log.UpstreamStatusCode);
    }

    [Fact]
    public async Task Upstream_connection_failure_returns_502_generated_by_proxy()
    {
        using var f = NewFactory();
        Seed.Standard(f);
        f.Upstream.Responder = (_, _) => throw new HttpRequestException("connection refused to internal-host-01:5432");

        var resp = await Http.Post(f.CreateClient(), Customer());

        Assert.Equal(HttpStatusCode.BadGateway, resp.StatusCode);
        Assert.Equal("proxy", Http.Source(resp));
        var body = await resp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("internal-host-01", body);   // no internal details leak
    }

    [Fact]
    public async Task Caller_cancellation_is_propagated_to_the_upstream_call()
    {
        using var f = NewFactory();
        Seed.Standard(f);
        var started = new TaskCompletionSource();
        var upstreamSawCancel = new TaskCompletionSource<bool>();
        f.Upstream.Responder = async (_, ct) =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { upstreamSawCancel.TrySetResult(true); throw; }
            return null!;
        };

        // Call the executor directly: deterministic, no dependence on TestServer abort semantics.
        var executor = f.Services.GetRequiredService<ProxyExecutor>();
        var body = JsonSerializer.SerializeToUtf8Bytes(Customer());
        var call = new ProxyCall(body, "application/json", new HeaderDictionary(), "corr-cancel-0001", false);
        using var cts = new CancellationTokenSource();

        var task = executor.ExecuteAsync(call, cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        var result = await task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(await upstreamSawCancel.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(499, result.StatusCode);                       // caller cancellation, NOT a 504 timeout
        Assert.Equal("CallerCancelled", Assert.Single(f.Audit.Items).Outcome);
    }

    // ---------- configuration concurrency + history ----------

    [Fact]
    public async Task Configuration_concurrency_conflict_returns_409_and_updates_take_effect()
    {
        using var f = NewFactory();
        var op = Seed.Standard(f);
        var admin = f.CreateClient();
        admin.DefaultRequestHeaders.Add("X-Admin-Key", ProxyFactory.AdminKey);
        var staleToken = op.ConcurrencyToken;

        var first = await admin.PutAsJsonAsync("/api/admin/operations/customer.get",
            new { isActive = true, maxRequestBytes = 2048, concurrencyToken = staleToken, changedBy = "alice" });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var fresh = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("concurrencyToken").GetGuid();
        Assert.NotEqual(staleToken, fresh);

        // second writer still holds the old token -> 409, and nothing is changed
        var stale = await admin.PutAsJsonAsync("/api/admin/operations/customer.get",
            new { isActive = false, maxRequestBytes = 1, concurrencyToken = staleToken, changedBy = "bob" });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ProxyDbContext>();
            var current = db.Operations.Single();
            Assert.True(current.IsActive);
            Assert.Equal(2048, current.MaxRequestBytes);
            var history = Assert.Single(db.ConfigurationHistory);       // only the successful change is recorded
            Assert.Equal("alice", history.ChangedBy);
        }

        // a correct, fresh-token update that disables the operation takes effect for new requests
        var disable = await admin.PutAsJsonAsync("/api/admin/operations/customer.get",
            new { isActive = false, maxRequestBytes = 2048, concurrencyToken = fresh, changedBy = "alice" });
        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        var after = await Http.Post(f.CreateClient(), Customer());
        Assert.Equal(HttpStatusCode.Forbidden, after.StatusCode);
        Assert.Empty(f.Upstream.Requests);
    }

    [Fact]
    public async Task Admin_api_requires_the_admin_key()
    {
        using var f = NewFactory();
        var op = Seed.Standard(f);
        var resp = await f.CreateClient().PutAsJsonAsync("/api/admin/operations/customer.get",
            new { isActive = false, maxRequestBytes = 100, concurrencyToken = op.ConcurrencyToken });
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    // ---------- audit ----------

    [Fact]
    public async Task Audit_records_are_created_for_success_and_rejection_without_sensitive_data()
    {
        using var f = NewFactory();
        Seed.Standard(f);
        var client = f.CreateClient();

        await Http.Post(client, Customer("secret-123"), r => r.Headers.Add("Authorization", "Bearer TOPSECRET"));
        await Http.Post(client, new { clientId = "nope.op", json = new { urlId = "1" } });

        var items = f.Audit.Items.ToArray();
        Assert.Equal(2, items.Length);
        Assert.Contains(items, l => l.Outcome == "Success" && l.Forwarded && l.UpstreamStatusCode == 200 && l.OperationKey == "customer.get" && l.ProxyStatusCode == 200);
        Assert.Contains(items, l => l.Outcome == "Rejected" && !l.Forwarded && l.Reason == "UnknownOperation" && l.ProxyStatusCode == 404);
        Assert.All(items, l => Assert.False(string.IsNullOrEmpty(l.CorrelationId)));

        var dump = JsonSerializer.Serialize(items);
        Assert.DoesNotContain("TOPSECRET", dump);
        Assert.DoesNotContain("secret-123", dump);
    }

    // ---------- found by the agent review (11/11/2026) ----------

    [Theory]
    [InlineData("customer.get\n")]
    [InlineData("customer.get\r\n")]
    [InlineData("customer.get\nX")]
    public async Task ClientId_with_a_trailing_or_embedded_newline_is_rejected_as_malformed_and_not_audited_with_the_newline(string clientId)
    {
        using var f = NewFactory();
        Seed.Standard(f);

        var resp = await Http.Post(f.CreateClient(), new { clientId, json = new { urlId = "1" } });

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);                    // malformed, not "unknown operation"
        Assert.Equal("InvalidRequest", await Http.ErrorCode(resp));
        Assert.Empty(f.Upstream.Requests);
        Assert.All(f.Audit.Items, l => Assert.DoesNotContain('\n', l.OperationKey));   // no log forging
    }

    [Fact]
    public async Task Admin_request_with_malformed_json_gets_400_not_500()
    {
        using var f = NewFactory();
        Seed.Standard(f);
        var req = new HttpRequestMessage(HttpMethod.Put, "/api/admin/operations/customer.get")
        {
            Content = new StringContent("{bad", Encoding.UTF8, "application/json")
        };
        req.Headers.Add("X-Admin-Key", ProxyFactory.AdminKey);

        var resp = await f.CreateClient().SendAsync(req);

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.Equal("InvalidRequest", await Http.ErrorCode(resp));
    }

    // ---------- open points fixed after the first build ----------

    /// <summary>Content with NO Content-Length (sent chunked), so only the streaming size check can catch it.</summary>
    private sealed class ChunkedContent(byte[] data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(data).AsTask();
        protected override bool TryComputeLength(out long length) { length = -1; return false; }
    }

    [Fact]
    public async Task Chunked_body_over_the_global_limit_gets_413_is_audited_and_never_forwarded()
    {
        using var f = new ProxyFactory(new() { ["Proxy:MaxRequestBytesGlobal"] = "100" }).Initialize();
        Seed.Standard(f);
        var big = Encoding.UTF8.GetBytes("{\"clientId\":\"customer.get\",\"json\":{\"urlId\":\"" + new string('a', 500) + "\"}}");
        var content = new ChunkedContent(big);
        content.Headers.ContentType = new("application/json");

        var resp = await f.CreateClient().PostAsync("/api/proxy/execute", content);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, resp.StatusCode);
        Assert.Equal("RequestTooLarge", await Http.ErrorCode(resp));
        Assert.Empty(f.Upstream.Requests);
        var log = Assert.Single(f.Audit.Items);
        Assert.Equal("RequestTooLarge", log.Reason);
        Assert.False(log.Forwarded);
    }

    [Fact]
    public async Task Rate_limited_request_gets_429_is_audited_and_never_forwarded()
    {
        using var f = new ProxyFactory(new() { ["Proxy:RateLimitPerMinute"] = "2" }).Initialize();
        Seed.Standard(f);
        var client = f.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await Http.Post(client, Customer())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Http.Post(client, Customer())).StatusCode);
        var limited = await Http.Post(client, Customer());

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(2, f.Upstream.Requests.Count);                       // the 3rd never reached the destination
        var log = f.Audit.Items.Single(l => l.Reason == "RateLimited");
        Assert.Equal(429, log.ProxyStatusCode);
        Assert.Equal("Rejected", log.Outcome);
        Assert.False(log.Forwarded);
    }
}
