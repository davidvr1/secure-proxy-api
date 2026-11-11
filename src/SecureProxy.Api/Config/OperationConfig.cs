using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SecureProxy.Api.Common;
using SecureProxy.Api.Data;
using SecureProxy.Api.Domain;

namespace SecureProxy.Api.Config;

public sealed record ParameterRuleConfig(string Name, ParameterLocation Location, ParameterType Type, bool Required, int? MaxLength, long? Min, long? Max, string? Pattern);
public sealed record HeaderRuleConfig(string Name, bool Required);

/// <summary>Immutable snapshot. A request that already holds one is unaffected by later config changes.</summary>
public sealed record OperationConfig(
    int OperationId, string Key, bool IsActive, string Method, string PathTemplate,
    int MaxRequestBytes, int MaxResponseBytes, bool AllowUnknownParameters,
    bool EncryptionRequired, string? KeyReference, bool EncryptionProfileActive,
    int DestinationId, bool DestinationActive, string BaseUrl, int TimeoutMs,
    IReadOnlyList<ParameterRuleConfig> Parameters, IReadOnlyList<HeaderRuleConfig> Headers);

public interface IOperationConfigProvider
{
    Task<OperationConfig?> GetAsync(string key, CancellationToken ct);
    void Invalidate(string key);
}

public sealed class CachedOperationConfigProvider(IServiceScopeFactory scopes, IMemoryCache cache, IConfiguration cfg)
    : IOperationConfigProvider
{
    private readonly TimeSpan _ttl = TimeSpan.FromSeconds(cfg.GetValue("Proxy:ConfigCacheSeconds", 30));

    public async Task<OperationConfig?> GetAsync(string key, CancellationToken ct)
    {
        var cacheKey = "op:" + key;
        if (_ttl > TimeSpan.Zero && cache.TryGetValue(cacheKey, out OperationConfig? hit) && hit is not null)
            return hit;

        OperationConfig? snapshot;
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ProxyDbContext>();
            snapshot = await LoadAsync(db, key, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fail closed: if config cannot be read and is not cached, nothing is forwarded.
            throw new ConfigUnavailableException(ex);
        }

        // Negative results are NOT cached (no cache growth from random keys).
        if (snapshot is not null && _ttl > TimeSpan.Zero) cache.Set(cacheKey, snapshot, _ttl);
        return snapshot;
    }

    public void Invalidate(string key) => cache.Remove("op:" + key);

    private static async Task<OperationConfig?> LoadAsync(ProxyDbContext db, string key, CancellationToken ct)
    {
        var op = await db.Operations.AsNoTracking()
            .Include(o => o.Destination)
            .Include(o => o.EncryptionProfile)
            .Include(o => o.ParameterRules)
            .Include(o => o.HeaderRules)
            .AsSplitQuery()
            .FirstOrDefaultAsync(o => o.Key == key, ct);

        // SQL Server collation is usually case-insensitive; keys must match exactly.
        if (op is null || !string.Equals(op.Key, key, StringComparison.Ordinal)) return null;

        return new OperationConfig(
            op.Id, op.Key, op.IsActive, op.Method, op.PathTemplate,
            op.MaxRequestBytes, op.MaxResponseBytes, op.AllowUnknownParameters,
            op.EncryptionRequired, op.EncryptionProfile?.KeyReference, op.EncryptionProfile?.IsActive ?? false,
            op.DestinationId, op.Destination.IsActive, op.Destination.BaseUrl, op.Destination.TimeoutMs,
            op.ParameterRules.Select(r => new ParameterRuleConfig(r.Name, r.Location, r.Type, r.Required, r.MaxLength, r.Min, r.Max, r.Pattern)).ToList(),
            op.HeaderRules.Select(h => new HeaderRuleConfig(h.HeaderName, h.Required)).ToList());
    }
}
