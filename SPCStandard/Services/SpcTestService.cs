using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Services;

// 一次上传的主业务流程：校验输入 -> 匹配机台/载台/标准件/规则 -> 判定 -> 保存测试记录 -> 更新机台状态。
public class SpcTestService(SpcDbContext db, WriteCoordinator writes, SpcEvaluationService evaluator, AuditService audit, TimeProvider time)
{
    // This is the payload shape used before PartInput gained SerialNumber.
    // Keeping it private prevents the compatibility format from becoming a
    // public request contract again.
    private sealed record LegacyPartInput(string PartName, List<ItemInput> Results, decimal Temperature = 25, string TestNest = "");
    private sealed record LegacyTestInput(string MachineName, string RequestId, List<LegacyPartInput> StandardParts, DateTimeOffset? TestedAt = null);

    public async Task<SpcTest> SubmitAsync(TestInput input, string actor, byte[] raw, string fileName, string source, CancellationToken ct = default, SubmissionReceipt? receipt = null)
    {
        receipt ??= writes.Capture(time);
        var received = receipt.ReceivedAt;
        var order = receipt.Order;
        if (input is null || string.IsNullOrWhiteSpace(input.MachineName) || string.IsNullOrWhiteSpace(input.RequestId)
            || input.RequestId.Length > 100 || input.StandardParts is null || input.StandardParts.Count is < 1 or > 100)
            throw new BusinessException("机台、请求标识和1到100颗标准件必填。");
        if (raw.Length is < 1 or > 4 * 1024 * 1024) throw new BusinessException("原始数据须为1字节到4MB。", 413);
        if (input.StandardParts.Any(x => x is null || string.IsNullOrWhiteSpace(x.PartName) || x.Results is null || x.Results.Count > 200 || x.Results.Any(v => v is null || string.IsNullOrWhiteSpace(v.ItemName))))
            throw new BusinessException("标准件/项目结构不合法，每颗最多200项。");
        if (input.StandardParts.Any(p => string.IsNullOrWhiteSpace(p.TestNest))) throw new BusinessException("新上传必须提供TestNest（测试载台）。");
        var parts = input.StandardParts.Select(p => new PartInput(
            AssetService.Name(p.PartName),
            p.Results.Select(r => new ItemInput(AssetService.Name(r.ItemName), r.Value)).OrderBy(r => r.ItemName, StringComparer.Ordinal).ToList(),
            TemperatureRules.Validate(p.Temperature),
            AssetService.Name(p.TestNest),
            string.IsNullOrWhiteSpace(p.SerialNumber) ? null : AssetService.Name(p.SerialNumber)))
            .OrderBy(p => p.PartName, StringComparer.Ordinal).ThenBy(p => p.TestNest, StringComparer.Ordinal).ThenBy(p => p.Temperature).ToList();
        if (parts.Select(p => (p.PartName, p.TestNest, p.Temperature)).Distinct().Count() != parts.Count) throw new BusinessException("同载台同温度重复标准件。");
        // 规范化后的 canonical 数据用于幂等校验：同一 actor + requestId 只能提交同一份数据。
        var canonical = new TestInput(AssetService.Name(input.MachineName), input.RequestId.Trim(), parts, input.TestedAt?.ToUniversalTime());
        var hash = Convert.ToHexString(SHA256.HashData(source == "XML" ? raw : JsonSerializer.SerializeToUtf8Bytes(canonical)));
        // Rows written before SerialNumber was added were hashed from the old
        // shape.  Accept that hash only when the retry has no SN value; a new
        // request carrying an SN must remain distinct from the old payload.
        var legacyHash = source == "JSON" && parts.All(x => x.SerialNumber is null)
            ? Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new LegacyTestInput(
                canonical.MachineName, canonical.RequestId,
                parts.Select(x => new LegacyPartInput(x.PartName, x.Results, x.Temperature, x.TestNest)).ToList(),
                canonical.TestedAt))))
            : null;
        // 有效期起点：XML 使用设备测试完成时间；其他上传使用服务器接收时间。
        var effective = source == "XML" ? input.TestedAt?.UtcDateTime ?? throw new BusinessException("XML缺少测试完成时间。") : received;
        if (source == "XML" && effective > received) throw new BusinessException("XML测试完成时间晚于服务器当前时间，请检查设备时钟或服务器时区。");
        using var lease = await writes.EnterAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var existing = await db.Tests.Include(x => x.Parts).ThenInclude(x => x.Results).SingleOrDefaultAsync(x => x.Actor == actor && x.RequestId == canonical.RequestId, ct);
        if (existing is not null)
        {
            if (existing.PayloadHash != hash && existing.PayloadHash != legacyHash)
                throw new BusinessException("同一请求标识已用于不同数据。", 409);
            return existing;
        }
        var machine = await db.Machines.Include(x => x.Site).Include(x => x.TestNests).ThenInclude(x => x.Temperatures).SingleOrDefaultAsync(x => x.Name == canonical.MachineName, ct);
        if (machine is null || !machine.IsActive) throw new BusinessException("机台不存在或已停用。");
        var settings = await db.Settings.AsNoTracking().SingleOrDefaultAsync(ct);
        var validity = settings?.ValidityMinutes ?? 0;
        if (validity <= 0) throw new BusinessException("请先配置全局有效时长。");
        // SpcTest 是一次上传的总记录，Artifact 保存原始文件/请求内容，便于追溯。
        var test = new SpcTest
        {
            MachineId = machine.Id, MachineCode = machine.Code, MachineName = machine.Name, Actor = actor, RequestId = canonical.RequestId,
            PayloadHash = hash, ReceiptOrder = order, ReceivedAt = received, TestedAt = input.TestedAt?.UtcDateTime,
            Source = source, ValidityMinutes = validity, SiteTimeZoneId = string.IsNullOrWhiteSpace(machine.Site.TimeZoneId) ? "UTC" : machine.Site.TimeZoneId,
            Artifact = new TestUploadArtifact { FileName = Path.GetFileName(fileName), ContentType = source == "JSON" ? "application/json" : "application/octet-stream", Content = raw, Hash = Convert.ToHexString(SHA256.HashData(raw)) }
        };
        foreach (var partInput in parts)
        {
            // 每颗标准件必须匹配到机台载台、载台温度、启用标准件，以及该温度下的规则。
            var nest = machine.TestNests.SingleOrDefault(x => x.Name == partInput.TestNest) ?? throw new BusinessException($"机台未配置载台 {partInput.TestNest}。");
            if (!nest.Temperatures.Any(x => x.Temperature == partInput.Temperature)) throw new BusinessException($"载台 {nest.Name} 未配置{partInput.Temperature}℃。");
            var part = await db.Parts.SingleOrDefaultAsync(x => x.Name == partInput.PartName, ct);
            if (part is null || part.Status != PartStatus.Active) throw new BusinessException($"标准件 {partInput.PartName} 不存在或已停用。");
            var rules = await db.RuleItems.Include(x => x.TestItem).Where(x => x.StandardPartId == part.Id && x.Temperature == partInput.Temperature).ToListAsync(ct);
            if (rules.Count == 0) throw new BusinessException($"标准件 {part.Name} 在{partInput.Temperature}℃没有监控项目，请先配置并保存至少一个项目。");
            var results = evaluator.Evaluate(rules, source == "XML" ? partInput.Results.Where(x => rules.Any(r => r.TestItem.Name == x.ItemName)).ToList() : partInput.Results);
            var serial = partInput.SerialNumber ?? part.SerialNumber;
            test.Parts.Add(new SpcStandardPartTest
            {
                StandardPartId = part.Id, TestNestId = nest.Id, TestNestName = nest.Name,
                Temperature = partInput.Temperature, PartCode = part.Code, PartName = part.Name,
                SerialNumberSnapshot = string.IsNullOrWhiteSpace(serial) ? null : serial,
                SerialNumberStatus = string.IsNullOrWhiteSpace(serial) ? ProductSerialNumberStatus.Missing : ProductSerialNumberStatus.Present,
                Results = results, Result = SpcEvaluationService.PartResult(results)
            });
        }
        // 先按“载台 + 温度”汇总：该组内任意标准件 Pass，则该载台温度 Pass。
        var temperatureResults = test.Parts.GroupBy(x => (TestNestId: x.TestNestId!.Value, x.Temperature)).ToDictionary(g => g.Key, g => SpcEvaluationService.Overall(g.Select(x => x.Result)));
        // 本次上传整体结果：本次涉及的所有载台温度都 Pass，上传记录才 Pass。
        test.Result = temperatureResults.Values.All(x => x == SpcStatus.Pass) ? SpcStatus.Pass : SpcStatus.Fail;
        test.ExpireAt = test.Result == SpcStatus.Pass ? effective.AddMinutes(validity) : null;
        db.Tests.Add(test);
        var state = await db.MachineStatuses.SingleOrDefaultAsync(x => x.MachineId == machine.Id, ct);
        if (state is null) { state = new MachineSpcStatus { MachineId = machine.Id }; db.MachineStatuses.Add(state); }
        var temperatures = await db.TemperatureStatuses.Where(x => x.MachineId == machine.Id).ToListAsync(ct);
        var changed = false;
        var passChanged = false;
        foreach (var (key, result) in temperatureResults)
        {
            // 过期 XML 仍保存历史记录，但不覆盖当前机台状态。
            if (source == "XML" && effective.AddMinutes(Math.Max(validity, settings!.PassWindowMinutes)) <= time.GetUtcNow().UtcDateTime) continue;
            var current = temperatures.SingleOrDefault(x => x.TestNestId == key.TestNestId && x.Temperature == key.Temperature);
            if (current is null)
            {
                current = new MachineTemperatureStatus { MachineId = machine.Id, TestNestId = key.TestNestId, Temperature = key.Temperature };
                temperatures.Add(current); db.TemperatureStatuses.Add(current);
            }
            if (effective > current.EffectiveAt || (effective == current.EffectiveAt && order > current.ReceiptOrder))
            {
                current.Status = result; current.LastTest = test; current.ReceiptOrder = order; current.ReceivedAt = received;
                current.EffectiveAt = effective;
                changed = true;
            }
            if (result == SpcStatus.Pass && (current.LastPassAt is null || effective > current.LastPassAt
                || (effective == current.LastPassAt && order > current.LastPassOrder)))
            {
                current.LastPassAt = effective;
                current.LastPassOrder = order;
                current.CandidateExpireAt = effective.AddMinutes(validity);
                current.ValidityMinutes = validity;
                changed = true;
                passChanged = true;
            }
        }
        if (changed && order > state.ReceiptOrder) { state.LastTest = test; state.ReceiptOrder = order; }
        // 更新完载台温度状态后，再按机台全部启用载台温度重新计算整机状态。
        if (changed) TemperatureRules.Recalculate(state, TemperatureRules.RequiredPairs(machine), temperatures, time.GetUtcNow().UtcDateTime, true, settings!.PassWindowMinutes, passChanged);
        audit.Add(actor, "SubmitTest", new { test.TestNo, test.MachineName, test.Result, test.ExpireAt, RequestId = canonical.RequestId });
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        return test;
    }
}

public record ItemDetails(string Name, string Unit, decimal? Actual, decimal? Target, decimal Lower, decimal Upper, SpcStatus Result, string Message);
public record PartDetails(string PartName, SpcStatus Result, List<ItemDetails> Items, decimal Temperature, string? TestNest);
public record TestDetails(long Id, string TestNo, string MachineName, SpcStatus Result, DateTime ReceivedAt, DateTime? TestedAt, DateTime? ExpireAt, int ValidityMinutes, List<PartDetails> Parts)
{
    public static TestDetails From(SpcTest t) => new(t.Id, t.TestNo, t.MachineName, t.Result, DateTime.SpecifyKind(t.ReceivedAt, DateTimeKind.Utc), t.TestedAt is { } tested ? DateTime.SpecifyKind(tested, DateTimeKind.Utc) : null, t.ExpireAt is { } expiry ? DateTime.SpecifyKind(expiry, DateTimeKind.Utc) : null, t.ValidityMinutes,
        t.Parts.Select(p => new PartDetails(p.PartName, p.Result, p.Results.Select(i => new ItemDetails(i.ItemName, i.Unit, i.Actual, i.Target, i.Lower, i.Upper, i.Result, i.Message)).ToList(), p.Temperature, p.TestNestName)).ToList());
}
