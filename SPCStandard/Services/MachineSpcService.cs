using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Services;

public record TemperatureStatusView(decimal Temperature, SpcStatus Status, long? LastTestId, DateTime? ExpireAt, bool IsEnabled, string TestNest);
public record NgItemView(string ItemName, string? ItemCode, string? Unit, decimal? Actual, decimal Lower, decimal Upper, string? StandardPart, string? TestNest, decimal Temperature, string Status);
public record MachineStatusView(int MachineId, string Name, string Line, bool IsActive, SpcStatus Status, long? LastTestId, DateTime? ExpireAt, DateTime ServerTime, long RemainingSeconds)
{
    public List<TemperatureStatusView> Temperatures { get; init; } = [];
    public List<NgItemView> NgItems { get; init; } = [];
}

// 机台状态查询服务：页面和 API 通过这里读取当前 SPC 状态，不直接重跑上传判定。
public class MachineSpcService(SpcDbContext db, TimeProvider time)
{
    public async Task<List<MachineStatusView>> GetAsync(int? id = null, string? name = null)
    {
        var machines = db.Machines.AsNoTracking();
        if (id.HasValue) machines = machines.Where(x => x.Id == id);
        if (name is not null) { var value = AssetService.Name(name); machines = machines.Where(x => x.Name == value); }
        var rows = await (from m in machines join s in db.MachineStatuses.AsNoTracking() on m.Id equals s.MachineId into states
                          from s in states.DefaultIfEmpty() select new { Machine = m, State = s }).ToListAsync();
        var now = time.GetUtcNow().UtcDateTime;
        var windowMinutes = await db.Settings.Select(x => (int?)x.PassWindowMinutes).SingleOrDefaultAsync() ?? 10;
        var ids = rows.Select(x => x.Machine.Id).ToArray();
        var temperatures = await db.TemperatureStatuses.AsNoTracking().Where(x => ids.Contains(x.MachineId)).ToListAsync();
        var nests = await db.TestNests.AsNoTracking().Include(x => x.Temperatures).Where(x => ids.Contains(x.MachineId)).ToListAsync();
        var lastTestIds = rows.Select(x => x.State?.LastTestId).OfType<long>().Distinct().ToArray();
        var ngItems = lastTestIds.Length == 0 ? [] : await db.Set<SpcTestResult>().AsNoTracking()
            .Where(result => result.Result == SpcStatus.Fail && lastTestIds.Contains(result.PartTest.SpcTestId))
            .Select(result => new
            {
                TestId = result.PartTest.SpcTestId,
                result.ItemName,
                result.ItemCode,
                result.Unit,
                result.Actual,
                result.Lower,
                result.Upper,
                StandardPart = result.PartTest.PartName,
                TestNest = result.PartTest.TestNestName,
                result.PartTest.Temperature,
                Status = nameof(SpcStatus.Fail)
            }).ToListAsync();
        return rows.Select(row =>
        {
            var expiry = row.State?.ExpireAt is { } value ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : (DateTime?)null;
            var configured = nests.Where(x => x.MachineId == row.Machine.Id)
                .SelectMany(n => n.Temperatures.Select(t =>
                {
                    var current = temperatures.SingleOrDefault(x => x.TestNestId == n.Id && x.Temperature == t.Temperature);
                    var until = TemperatureRules.WindowUntil(current, windowMinutes);
                    return new TemperatureStatusView(t.Temperature, TemperatureRules.WindowStatus(current, now, windowMinutes), current?.LastTestId,
                        until is { } end ? DateTime.SpecifyKind(end, DateTimeKind.Utc) : null, n.IsEnabled && t.IsEnabled, n.Name);
                })).OrderBy(x => x.TestNest).ThenBy(x => x.Temperature).ToList();
            // 窗口可在两次上传之间结束；查询实时汇总，整机有效期仍来自原来的续期记录。
            var status = TemperatureRules.OverallStatus(configured.Where(x => x.IsEnabled).Select(x => x.Status).ToArray(), expiry, now);
            return new MachineStatusView(row.Machine.Id, row.Machine.Name, row.Machine.LineName, row.Machine.IsActive, status, row.State?.LastTestId, status is SpcStatus.Fail or SpcStatus.Exempt ? null : expiry, now,
                status == SpcStatus.Pass && expiry.HasValue ? Math.Max(0, (long)(expiry.Value - now).TotalSeconds) : 0)
            {
                NgItems = row.State?.LastTestId is { } lastTestId ? ngItems.Where(x => x.TestId == lastTestId)
                    .Select(x => new NgItemView(x.ItemName, x.ItemCode, x.Unit, x.Actual, x.Lower, x.Upper, x.StandardPart, x.TestNest, x.Temperature, x.Status)).ToList() : [],
                Temperatures = configured
            };
        }).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
    }
}

// 后台过期同步：定期把已经过期的机台 Pass 状态写成 Expired；查询路径仍会实时校验。
public class ExpirationWorker(IServiceScopeFactory scopes, WriteCoordinator writes, TimeProvider time, ILogger<ExpirationWorker> logger) : BackgroundService
{
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpcDbContext>();
        await DbInitializer.PrepareEmptyDatabaseAsync(db, cancellationToken);
        if ((await db.Database.GetPendingMigrationsAsync(cancellationToken)).Any())
            throw new InvalidOperationException("数据库未初始化或存在待应用迁移。请先执行 --migrate / --initialize。");
        writes.Initialize(await db.Tests.Select(x => (long?)x.ReceiptOrder).MaxAsync(cancellationToken) ?? 0);
        await base.StartAsync(cancellationToken);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await ExpireAsync(stoppingToken); }
                catch (Exception e) when (e is not OperationCanceledException) { logger.LogError(e, "到期状态同步失败；读取路径仍实时校验。"); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
    public async Task ExpireAsync(CancellationToken ct = default)
    {
        using var lease = await writes.EnterAsync(ct);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpcDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
        var now = time.GetUtcNow().UtcDateTime;
        // 只同步机台整体状态；载台温度是否可用在查询和重算时仍按有效期判断。
        var rows = await db.MachineStatuses.Where(x => x.Status == SpcStatus.Pass && (x.ExpireAt == null || x.ExpireAt <= now)).ToListAsync(ct);
        foreach (var row in rows)
        {
            row.Status = SpcStatus.Expired; row.Revision = Guid.NewGuid();
            audit.Add("SYSTEM", "Expire", new { row.MachineId, row.LastTestId, row.ExpireAt });
        }
        await db.SaveChangesAsync(ct);
    }
}
