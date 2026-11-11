using System.Net;
using System.Threading.RateLimiting;
using Microsoft.EntityFrameworkCore;
using SecureProxy.Api.Audit;
using SecureProxy.Api.Config;
using SecureProxy.Api.Data;
using SecureProxy.Api.Endpoints;
using SecureProxy.Api.Security;
using SecureProxy.Api.Services;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

var globalMax = cfg.GetValue("Proxy:MaxRequestBytesGlobal", 1_048_576);
builder.WebHost.ConfigureKestrel(o =>
{
    // Defence in depth. Kestrel's limit is slightly ABOVE the proxy's own limit (margin >= the 8 KB read chunk), so the
    // proxy's bounded reader always trips first and answers 413 + audit; Kestrel would otherwise throw (500) on a chunked body.
    o.Limits.MaxRequestBodySize = (long)globalMax + ProxyEndpoints.KestrelMarginBytes;
    o.AddServerHeader = false;
});

builder.Services.AddDbContext<ProxyDbContext>(o => o.UseSqlServer(cfg.GetConnectionString("ProxyDb")));
builder.Services.AddMemoryCache();
// Binding errors (e.g. malformed JSON on the admin endpoint) throw in every environment, so they reach the exception
// handler below and get the standard error body. (By default this only happens in Development.)
builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IOperationConfigProvider, CachedOperationConfigProvider>();
builder.Services.AddSingleton<IKeySource, ConfigurationKeySource>();
builder.Services.AddSingleton<BufferedDbAuditSink>();
builder.Services.AddSingleton<IAuditSink>(sp => sp.GetRequiredService<BufferedDbAuditSink>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<BufferedDbAuditSink>());
builder.Services.AddSingleton<ProxyExecutor>();

// HttpClient lifecycle via IHttpClientFactory. No redirects (a 3xx must not move the request to another host),
// no cookies, no client-level timeout (the per-destination timeout is applied in ProxyExecutor).
// Deliberately NO retry handler: retrying could duplicate non-idempotent operations.
builder.Services.AddHttpClient("upstream", c => c.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,   // size limit is measured AFTER decompression
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    });

// Rate limiting (per client IP) chained with bounded concurrency (global).
var perMinute = cfg.GetValue("Proxy:RateLimitPerMinute", 600);
var maxConcurrent = cfg.GetValue("Proxy:MaxConcurrentRequests", 100);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // 429 is a rejected attempt too: audit it (metadata only) so the audit trail has no blind spot.
    o.OnRejected = (ctx, _) =>
    {
        var cid = Guid.NewGuid().ToString("N");
        ctx.HttpContext.Response.Headers["X-Correlation-Id"] = cid;
        ctx.HttpContext.Response.Headers["X-Proxy-Source"] = "proxy";
        var now = DateTime.UtcNow;
        ctx.HttpContext.RequestServices.GetRequiredService<IAuditSink>().TryEnqueue(new SecureProxy.Api.Domain.RequestLog
        {
            CorrelationId = cid,
            OperationKey = "(rate-limited)",
            StartedAtUtc = now,
            CompletedAtUtc = now,
            ProxyStatusCode = StatusCodes.Status429TooManyRequests,
            Outcome = "Rejected",
            Reason = "RateLimited"
        });
        return ValueTask.CompletedTask;
    };
    o.GlobalLimiter = PartitionedRateLimiter.CreateChained(
        PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
            RateLimitPartition.GetFixedWindowLimiter(
                ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                partition => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1) })),
        PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
            RateLimitPartition.GetConcurrencyLimiter("global",
                partition => new ConcurrencyLimiterOptions { PermitLimit = maxConcurrent, QueueLimit = 0 })));
});

var app = builder.Build();

app.UseExceptionHandler(a => a.Run(async ctx =>
{
    // A request the framework itself could not read (malformed JSON, aborted or malformed body) is the caller's
    // problem: keep its 4xx status and the standard error shape instead of a misleading 500.
    var ex = ctx.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    if (ex is Microsoft.AspNetCore.Http.BadHttpRequestException bad && bad.StatusCode is >= 400 and < 500)
    {
        ctx.Response.StatusCode = bad.StatusCode;
        await ctx.Response.WriteAsJsonAsync(new { error = new { code = "InvalidRequest", message = "The request could not be read." } });
        return;
    }
    ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await ctx.Response.WriteAsJsonAsync(new { error = new { code = "InternalError", message = "An unexpected error occurred." } });
}));
app.UseRateLimiter();
app.MapProxyEndpoints();

if (app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    await DevSeeder.SeedAsync(scope.ServiceProvider.GetRequiredService<ProxyDbContext>());
}

app.Run();

public partial class Program { }
