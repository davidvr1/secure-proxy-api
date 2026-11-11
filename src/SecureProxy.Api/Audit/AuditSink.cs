using System.Threading.Channels;
using SecureProxy.Api.Data;
using SecureProxy.Api.Domain;

namespace SecureProxy.Api.Audit;

public interface IAuditSink
{
    bool TryEnqueue(RequestLog log);
}

/// <summary>
/// AUDIT POLICY: every attempt (success, rejected, failed) is recorded. Persistence is BUFFERED + BEST-EFFORT:
/// the request path never blocks on SQL Server. If SQL is down, records wait in a bounded in-memory queue and
/// are retried; if the queue overflows or retries are exhausted the records are dropped, counted and written
/// to the structured application log (metadata only). See DESIGN-NOTES.md for the trade-off.
/// </summary>
public sealed class BufferedDbAuditSink(IServiceScopeFactory scopes, ILogger<BufferedDbAuditSink> logger)
    : BackgroundService, IAuditSink
{
    private readonly Channel<RequestLog> _channel = Channel.CreateBounded<RequestLog>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    private long _dropped;
    public long Dropped => Interlocked.Read(ref _dropped);

    public bool TryEnqueue(RequestLog log)
    {
        if (_channel.Writer.TryWrite(log)) return true;
        var total = Interlocked.Increment(ref _dropped);
        logger.LogError("Audit record dropped (buffer full/closed). TotalDropped={Dropped} Operation={OperationKey} Outcome={Outcome} Correlation={CorrelationId}",
            total, log.OperationKey, log.Outcome, log.CorrelationId);
        return false;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<RequestLog>(100);
        try
        {
            while (await _channel.Reader.WaitToReadAsync(stoppingToken))
            {
                batch.Clear();
                while (batch.Count < 100 && _channel.Reader.TryRead(out var item)) batch.Add(item);
                await PersistAsync(batch);
            }
        }
        catch (OperationCanceledException) { /* shutting down; remaining items flushed in StopAsync */ }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _channel.Writer.TryComplete();
        await base.StopAsync(cancellationToken);
        var rest = new List<RequestLog>();
        while (_channel.Reader.TryRead(out var item)) rest.Add(item);
        if (rest.Count > 0) await PersistAsync(rest);
    }

    private async Task PersistAsync(List<RequestLog> batch)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ProxyDbContext>();
                db.RequestLogs.AddRange(batch);
                await db.SaveChangesAsync(cts.Token);
                return;
            }
            catch (Exception ex)
            {
                if (attempt == 3)
                {
                    Interlocked.Add(ref _dropped, batch.Count);
                    logger.LogError(ex, "Audit persistence failed after retries; {Count} records dropped", batch.Count);
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2));
            }
        }
    }
}
