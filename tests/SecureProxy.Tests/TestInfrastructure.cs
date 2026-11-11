using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using SecureProxy.Api.Audit;
using SecureProxy.Api.Data;
using SecureProxy.Api.Domain;

namespace SecureProxy.Tests;

public sealed record RecordedRequest(string Method, Uri Uri, Dictionary<string, string> Headers, string? Body);

/// <summary>Fake upstream. Records EVERY request it receives, so tests can prove a rejected request never arrived.</summary>
public sealed class RecordingHandler : HttpMessageHandler
{
    public ConcurrentQueue<RecordedRequest> Requests { get; } = new();

    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Responder { get; set; } =
        (_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{\"ok\":true}"));

    public static HttpResponseMessage Json(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        Requests.Enqueue(new RecordedRequest(
            request.Method.Method,
            request.RequestUri!,
            request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase),
            body));
        return await Responder(request, ct);
    }
}

public sealed class InMemoryAuditSink : IAuditSink
{
    public ConcurrentQueue<RequestLog> Items { get; } = new();
    public bool TryEnqueue(RequestLog log) { Items.Enqueue(log); return true; }
}

public sealed class ProxyFactory : WebApplicationFactory<Program>
{
    public static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    public const string AdminKey = "test-admin-key";

    public RecordingHandler Upstream { get; } = new();
    public InMemoryAuditSink Audit { get; } = new();
    private SqliteConnection Conn { get; } = new("DataSource=:memory:");
    private readonly Dictionary<string, string> _extra;

    public ProxyFactory(Dictionary<string, string>? extraSettings = null) => _extra = extraSettings ?? new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Conn.Open();
        builder.UseEnvironment("Testing");
        builder.UseSetting("Proxy:ConfigCacheSeconds", "0");          // config changes are visible immediately in tests
        builder.UseSetting("Admin:ApiKey", AdminKey);
        builder.UseSetting("ProxyKeys:TestKey", Convert.ToBase64String(Key));
        builder.UseSetting("ConnectionStrings:ProxyDb", "unused");
        foreach (var kv in _extra) builder.UseSetting(kv.Key, kv.Value);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<ProxyDbContext>>();
            services.AddDbContext<ProxyDbContext>(o => o.UseSqlite(Conn));
            services.RemoveAll<IAuditSink>();
            services.AddSingleton<IAuditSink>(Audit);
            services.RemoveAll<IHostedService>();                      // no background DB audit writer in tests
            services.AddHttpClient("upstream").ConfigurePrimaryHttpMessageHandler(() => Upstream);
        });
    }

    public ProxyFactory Initialize()
    {
        using var scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ProxyDbContext>().Database.EnsureCreated();
        return this;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) Conn.Dispose();
    }
}

public static class Seed
{
    /// <summary>GET customers/{urlId}?expand=..., header allow-list: X-Tenant-Id. Destination https://upstream.test/api/</summary>
    public static Operation Standard(ProxyFactory f, Action<Destination, Operation>? tweak = null)
    {
        var dest = new Destination { Name = "upstream", BaseUrl = "https://upstream.test/api/", TimeoutMs = 5000 };
        var op = new Operation { Key = "customer.get", Destination = dest, Method = "GET", PathTemplate = "customers/{urlId}" };
        op.ParameterRules.Add(new ParameterRule { Name = "urlId", Location = ParameterLocation.Path, Type = ParameterType.String, Required = true, MaxLength = 32 });
        op.ParameterRules.Add(new ParameterRule { Name = "expand", Location = ParameterLocation.Query, Type = ParameterType.String, Required = false, MaxLength = 20 });
        op.HeaderRules.Add(new HeaderRule { HeaderName = "X-Tenant-Id", Required = false });
        tweak?.Invoke(dest, op);
        return Save(f, op);
    }

    /// <summary>POST customers/{urlId}/notes, encryption required (profile key reference "TestKey").</summary>
    public static Operation Secure(ProxyFactory f)
    {
        var dest = new Destination { Name = "upstream", BaseUrl = "https://upstream.test/api/", TimeoutMs = 5000 };
        var op = new Operation
        {
            Key = "customer.secure", Destination = dest, Method = "POST", PathTemplate = "customers/{urlId}/notes",
            EncryptionRequired = true,
            EncryptionProfile = new EncryptionProfile { Name = "p", KeyReference = "TestKey" }
        };
        op.ParameterRules.Add(new ParameterRule { Name = "urlId", Location = ParameterLocation.Path, Type = ParameterType.String, Required = true, MaxLength = 32 });
        op.ParameterRules.Add(new ParameterRule { Name = "note", Location = ParameterLocation.Body, Type = ParameterType.String, Required = true, MaxLength = 100 });
        return Save(f, op);
    }

    private static Operation Save(ProxyFactory f, Operation op)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ProxyDbContext>();
        db.Operations.Add(op);
        db.SaveChanges();
        return op;
    }
}

public static class Http
{
    public static HttpRequestMessage Req(object body, Action<HttpRequestMessage>? headers = null)
    {
        var m = new HttpRequestMessage(HttpMethod.Post, "/api/proxy/execute") { Content = JsonContent.Create(body) };
        headers?.Invoke(m);
        return m;
    }

    public static Task<HttpResponseMessage> Post(HttpClient c, object body, Action<HttpRequestMessage>? headers = null) =>
        c.SendAsync(Req(body, headers));

    public static async Task<string?> ErrorCode(HttpResponseMessage r)
    {
        var json = await r.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("error").GetProperty("code").GetString();
    }

    public static string Source(HttpResponseMessage r) => r.Headers.GetValues("X-Proxy-Source").Single();

    public static object Encrypt(string clientId, string plaintextJson, bool corruptTag = false, byte[]? key = null, string? aad = null)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plain = Encoding.UTF8.GetBytes(plaintextJson);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(key ?? ProxyFactory.Key, 16);
        aes.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes(aad ?? clientId));
        if (corruptTag) tag[0] ^= 0xFF;
        return new
        {
            clientId,
            encryptedPayload = new { nonce = Convert.ToBase64String(nonce), ciphertext = Convert.ToBase64String(cipher), tag = Convert.ToBase64String(tag) }
        };
    }

    public static async Task WaitFor(Func<bool> condition, int seconds = 5)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition() && DateTime.UtcNow < until) await Task.Delay(25);
        Assert.True(condition(), "Condition was not met in time.");
    }
}
