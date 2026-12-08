using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Services;

public sealed class BusinessException(string message, int status = 400) : Exception(message)
{
    public int Status { get; } = status;
}

public record SubmissionReceipt(DateTime ReceivedAt, long Order);
public sealed class WriteCoordinator
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private long sequence;
    public long Next(long now)
    {
        lock (gate) { sequence = Math.Max(sequence + 1, now); return sequence; }
    }
    public void Initialize(long last) { lock (gate) { sequence = Math.Max(sequence, last); } }
    public async Task<IDisposable> EnterAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        return new Lease(gate);
    }
    private sealed class Lease(SemaphoreSlim semaphore) : IDisposable
    {
        public void Dispose() => semaphore.Release();
    }

    public SubmissionReceipt Capture(TimeProvider time)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return new SubmissionReceipt(now, Next(now.Ticks));
    }
}

public class AuditService(SpcDbContext db, TimeProvider time)
{
    public void Add(string actor, string action, object details) => db.Audits.Add(new AuditLog
    {
        Actor = actor, Action = action, CreatedAt = time.GetUtcNow().UtcDateTime,
        Details = System.Text.Json.JsonSerializer.Serialize(details)
    });
}
