using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SecureProxy.Api.Config;
using SecureProxy.Api.Contracts;
using SecureProxy.Api.Data;
using SecureProxy.Api.Domain;
using SecureProxy.Api.Services;

namespace SecureProxy.Api.Endpoints;

public sealed record UpdateOperationRequest(bool IsActive, int MaxRequestBytes, Guid ConcurrencyToken, string? ChangedBy);

public static class ProxyEndpoints
{
    private static readonly Regex CorrelationPattern =
        new(@"^[A-Za-z0-9-]{8,64}\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>Extra room Kestrel gets above the proxy's own body limit (see Program.cs).</summary>
    public const int KestrelMarginBytes = 16 * 1024;

    public static void MapProxyEndpoints(this WebApplication app)
    {
        app.MapPost("/api/proxy/execute", ExecuteAsync);
        app.MapPut("/api/admin/operations/{key}", UpdateOperationAsync);
    }

    private static async Task ExecuteAsync(HttpContext ctx, ProxyExecutor executor, IConfiguration cfg)
    {
        var max = cfg.GetValue("Proxy:MaxRequestBytesGlobal", 1_048_576);

        var cid = ctx.Request.Headers["X-Correlation-Id"].FirstOrDefault();
        if (cid is null || !CorrelationPattern.IsMatch(cid)) cid = Guid.NewGuid().ToString("N");

        var (body, tooLarge) = await ReadBoundedAsync(ctx.Request, max, ctx.RequestAborted);
        var call = new ProxyCall(body, ctx.Request.ContentType, ctx.Request.Headers, cid, tooLarge);

        var result = await executor.ExecuteAsync(call, ctx.RequestAborted);
        if (ctx.RequestAborted.IsCancellationRequested) return;

        ctx.Response.StatusCode = result.StatusCode;
        ctx.Response.Headers["X-Proxy-Source"] = result.Source;       // "upstream" vs "proxy"
        ctx.Response.Headers["X-Correlation-Id"] = cid;
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";

        if (result.Error is not null)
        {
            await ctx.Response.WriteAsJsonAsync(new { error = result.Error });
        }
        else if (result.Body is { Length: > 0 })
        {
            if (result.ContentType is not null) ctx.Response.ContentType = result.ContentType;
            await ctx.Response.Body.WriteAsync(result.Body);
        }
    }

    private static async Task<(byte[] Body, bool TooLarge)> ReadBoundedAsync(HttpRequest req, int max, CancellationToken ct)
    {
        if (req.ContentLength > max) return (Array.Empty<byte>(), true);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        try
        {
            while ((n = await req.Body.ReadAsync(buffer, ct)) > 0)
            {
                if (ms.Length + n > max) return (Array.Empty<byte>(), true);
                ms.Write(buffer, 0, n);
            }
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return (Array.Empty<byte>(), true);   // server-level limit hit first: still a clean 413 + audit
        }
        return (ms.ToArray(), false);
    }

    private static async Task<IResult> UpdateOperationAsync(
        string key, UpdateOperationRequest body, HttpContext ctx, ProxyDbContext db,
        IOperationConfigProvider configs, IConfiguration cfg, TimeProvider time, CancellationToken ct)
    {
        // Fail closed: no configured admin key => admin API is unusable.
        var expected = cfg["Admin:ApiKey"];
        var supplied = ctx.Request.Headers["X-Admin-Key"].ToString();
        if (string.IsNullOrEmpty(expected) ||
            // Hash both sides first: FixedTimeEquals returns early when the lengths differ, which would leak the key length.
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(supplied)), SHA256.HashData(Encoding.UTF8.GetBytes(expected))))
            return Results.Unauthorized();

        if (body.MaxRequestBytes is < 1 or > 10_485_760)
            return Results.BadRequest(new { error = new { code = "InvalidRequest", message = "maxRequestBytes is out of range." } });

        var op = await db.Operations.FirstOrDefaultAsync(o => o.Key == key, ct);
        if (op is null || op.Key != key) return Results.NotFound();

        // Optimistic concurrency: the caller must present the token it last read.
        db.Entry(op).Property(o => o.ConcurrencyToken).OriginalValue = body.ConcurrencyToken;

        var summary = $"IsActive {op.IsActive}->{body.IsActive}; MaxRequestBytes {op.MaxRequestBytes}->{body.MaxRequestBytes}";
        var now = time.GetUtcNow().UtcDateTime;
        op.IsActive = body.IsActive;
        op.MaxRequestBytes = body.MaxRequestBytes;
        op.UpdatedAtUtc = now;
        op.ConcurrencyToken = Guid.NewGuid();

        db.ConfigurationHistory.Add(new ConfigurationChange
        {
            EntityType = "Operation",
            EntityKey = op.Key,
            ChangedAtUtc = now,
            ChangedBy = string.IsNullOrWhiteSpace(body.ChangedBy) ? "admin" : body.ChangedBy.Trim()[..Math.Min(100, body.ChangedBy.Trim().Length)],
            Summary = summary
        });

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = new { code = "ConfigurationConflict", message = "The operation was modified by someone else. Reload and retry." } });
        }

        configs.Invalidate(op.Key);
        return Results.Ok(new { op.Key, op.IsActive, op.MaxRequestBytes, concurrencyToken = op.ConcurrencyToken });
    }
}
