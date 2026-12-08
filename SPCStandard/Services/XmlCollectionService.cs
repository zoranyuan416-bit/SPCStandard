using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Services;

// XML 自动采集服务：配置 UNC 目录，后台扫描 XML，成功/失败后按目录归档。
public class XmlCollectionService(SpcDbContext db, XmlImportService importer, SpcTestService tests, WriteCoordinator writes, AuditService audit, TimeProvider time)
{
    public async Task ConfigureAsync(string path, bool enabled, string actor)
    {
        path = path.Trim().TrimEnd('\\');
        if (path.Length > 1000 || (path.Length > 0 && (!path.StartsWith(@"\\") || path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\") || path[2..].Split('\\').Length < 2))) throw new BusinessException(@"请填写UNC共享目录，例如\\server\share\spc。");
        if (enabled && string.IsNullOrWhiteSpace(path)) throw new BusinessException("启用采集必须填写共享目录。");
        using var lease = await writes.EnterAsync();
        var settings = await db.XmlCollectionSettings.SingleOrDefaultAsync();
        if (settings is null) { settings = new XmlCollectionSettings(); db.XmlCollectionSettings.Add(settings); }
        settings.DirectoryPath = path; settings.IsEnabled = enabled; settings.LastError = null;
        audit.Add(actor, "ConfigureXmlCollection", new { path, enabled });
        await db.SaveChangesAsync();
    }

    public async Task ProcessAsync(string path, string directory, CancellationToken ct = default)
    {
        byte[] raw = [];
        string hash;
        string? sizeError = null;
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 8192, true))
        {
            hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
            if (stream.Length is < 1 or > FileImportService.MaxBytes) sizeError = "XML须为1字节到4MB。";
            else
            {
                stream.Position = 0;
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, ct); raw = buffer.ToArray();
            }
        }
        var record = await db.XmlCollectionRecords.SingleOrDefaultAsync(x => x.ContentHash == hash, ct);
        if (record is null)
        {
            // 以文件内容 hash 作为请求标识，保证同一 XML 重复出现时不会重复生成不同测试记录。
            var receipt = writes.Capture(time);
            long? testId = null; string? error = null;
            try
            {
                if (sizeError is not null) throw new BusinessException(sizeError, 413);
                // 提交后、采集记录保存前中断也可通过固定请求标识恢复，不重新读取规则。
                var previous = await db.Tests.SingleOrDefaultAsync(x => x.Actor == "XML-COLLECTOR" && x.RequestId == hash, ct);
                if (previous is not null) testId = previous.Id;
                else
                {
                    var input = await importer.ParseAsync(raw, hash, ct);
                    testId = (await tests.SubmitAsync(input, "XML-COLLECTOR", raw, Path.GetFileName(path), "XML", ct, receipt)).Id;
                }
            }
            catch (BusinessException e) { error = e.Message; db.ChangeTracker.Clear(); }
            record = new XmlCollectionRecord { ContentHash = hash, FileName = Path.GetFileName(path), SourcePath = path, Succeeded = testId.HasValue, SpcTestId = testId, Error = error, ProcessedAt = time.GetUtcNow().UtcDateTime };
            using var lease = await writes.EnterAsync(ct);
            db.XmlCollectionRecords.Add(record); await db.SaveChangesAsync(ct);
        }
        var archive = Path.Combine(directory, record.Succeeded ? "Success" : "Failed");
        Directory.CreateDirectory(archive);
        var destination = Path.Combine(archive, $"{hash}-{Guid.NewGuid():N}.xml");
        // 原文件在解析期间如被替换，不移动新内容，留待下一轮处理。
        await using (var check = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 8192, true))
        {
            if (Convert.ToHexString(await SHA256.HashDataAsync(check, ct)) != hash) return;
            File.Move(path, destination);
        }
        using (var lease = await writes.EnterAsync(ct))
        {
            record.ArchivePath = destination;
            var settings = await db.XmlCollectionSettings.SingleOrDefaultAsync(ct);
            if (settings is not null)
            {
                if (record.Succeeded) { settings.LastSuccessFile = record.FileName; settings.LastSuccessAt = time.GetUtcNow().UtcDateTime; }
                else { settings.LastFailedFile = record.FileName; settings.LastFailedAt = time.GetUtcNow().UtcDateTime; settings.LastError = record.Error; }
            }
            await db.SaveChangesAsync(ct);
        }
    }
}

public class XmlCollectionWorker(IServiceScopeFactory scopes, TimeProvider time, ILogger<XmlCollectionWorker> logger) : BackgroundService
{
    private readonly Dictionary<string, (long Length, DateTime Modified)> observed = new(StringComparer.OrdinalIgnoreCase);
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10), time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await ScanAsync(stoppingToken); }
                catch (Exception e) when (e is not OperationCanceledException) { logger.LogError(e, "XML采集扫描失败，将在下一轮重试。"); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
    public async Task ScanAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpcDbContext>();
        var settings = await db.XmlCollectionSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        if (settings is null || !settings.IsEnabled) { observed.Clear(); return; }
        string? error = null;
        var observedCount = 0;
        try
        {
            // 只扫描配置目录顶层 XML；文件连续两轮大小和修改时间一致才认为写入稳定。
            var files = Directory.GetFiles(settings.DirectoryPath, "*.xml", SearchOption.TopDirectoryOnly);
            observedCount = files.Length;
            foreach (var old in observed.Keys.Except(files, StringComparer.OrdinalIgnoreCase).ToArray()) observed.Remove(old);
            foreach (var path in files.Order(StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(path); var current = (info.Length, info.LastWriteTimeUtc);
                    var stable = observed.TryGetValue(path, out var last) && last == current;
                    observed[path] = current;
                    if (!stable) continue;
                    await using var fileScope = scopes.CreateAsyncScope();
                    await fileScope.ServiceProvider.GetRequiredService<XmlCollectionService>().ProcessAsync(path, settings.DirectoryPath, ct);
                    observed.Remove(path);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    error = $"{Path.GetFileName(path)}：{e.Message}";
                    logger.LogWarning(e, "XML文件处理/归档失败：{File}", path);
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { error = e.Message; }
        using var lease = await scope.ServiceProvider.GetRequiredService<WriteCoordinator>().EnterAsync(ct);
        var tracked = await db.XmlCollectionSettings.SingleAsync(ct);
        tracked.LastScanAt = time.GetUtcNow().UtcDateTime; tracked.LastError = error; tracked.LastObservedFileCount = observedCount;
        await db.SaveChangesAsync(ct);
    }
}
