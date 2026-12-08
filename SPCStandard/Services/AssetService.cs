using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Services;

public class AssetService(SpcDbContext db, WriteCoordinator writes, AuditService audit, TimeProvider time)
{
    public static string Name(string value)
    {
        var name = value.Trim();
        if (name.Length is < 1 or > 200 || name.Any(char.IsControl))
            throw new BusinessException("名称需为1到200字，不能包含控制字符。");
        return name;
    }
    private async Task CheckNameAsync(string kind, string name, int id = 0)
    {
        var duplicate = kind switch
        {
            "Customer" => await db.Customers.AnyAsync(x => x.Name == name && x.Id != id),
            "Site" => await db.Sites.AnyAsync(x => x.Name == name && x.Id != id),
            "Machine" => await db.Machines.AnyAsync(x => x.Name == name && x.Id != id),
            "Batch" => await db.Batches.AnyAsync(x => x.Name == name && x.Id != id),
            "Part" => await db.Parts.AnyAsync(x => x.Name == name && x.Id != id),
            "Item" => await db.TestItems.AnyAsync(x => x.Name == name && x.Id != id),
            _ => throw new BusinessException("未知资料类型。")
        };
        if (duplicate) throw new BusinessException("同类资料名称已存在（包含已停用资料），请使用不同名称。", 409);
    }
    private async Task<int> EnsureDefaultSiteAsync()
    {
        const string customerName = "本地客户";
        const string siteName = "本地现场";
        var site = await db.Sites.SingleOrDefaultAsync(x => x.Name == siteName);
        if (site is not null) return site.Id;
        var customer = await db.Customers.SingleOrDefaultAsync(x => x.Name == customerName);
        if (customer is null)
        {
            customer = new Customer { Code = Guid.NewGuid().ToString("N"), Name = customerName };
            db.Customers.Add(customer);
            await db.SaveChangesAsync();
        }
        site = new Site { Code = Guid.NewGuid().ToString("N"), Name = siteName, CustomerId = customer.Id };
        db.Sites.Add(site);
        await db.SaveChangesAsync();
        return site.Id;
    }
    public async Task CreateAsync(string kind, string name, int parentId, string detail, string actor, decimal[]? temperatures = null)
    {
        name = Name(name); detail = detail.Trim();
        if (detail.Length > 200) throw new BusinessException("附加信息不能超过200字。");
        var code = Guid.NewGuid().ToString("N");
        using var lease = await writes.EnterAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        await CheckNameAsync(kind, name);
        switch (kind)
        {
            case "Machine":
                var siteId = await EnsureDefaultSiteAsync();
                var machine = new Machine { Code = code, Name = name, SiteId = siteId, LineName = detail };
                ConfigureTemperatures(machine, temperatures ?? [25]);
                foreach (var nestName in new[] { "LeftA", "LeftB", "RightA", "RightB" })
                    machine.TestNests.Add(new MachineTestNest { Name = nestName, Temperatures = machine.Temperatures.Select(t => new TestNestTemperature { Temperature = t.Temperature, IsEnabled = t.IsEnabled }).ToList() });
                db.Machines.Add(machine); db.MachineStatuses.Add(new MachineSpcStatus { Machine = machine, Status = machine.Temperatures.Count == 0 ? SpcStatus.Exempt : SpcStatus.NotTested }); break;
            case "Batch": db.Batches.Add(new StandardPartBatch { Code = code, Name = name }); break;
            case "Part":
                if (!await db.Batches.AnyAsync(x => x.Id == parentId)) throw new BusinessException("请选择批次。");
                db.Parts.Add(new StandardPart { Code = code, Name = name, BatchId = parentId, Model = detail }); break;
            case "Item":
                if (detail.Length > 40) throw new BusinessException("单位不能超过40字。");
                db.TestItems.Add(new SpcTestItem { Code = code, Name = name, Unit = detail }); break;
            default: throw new BusinessException("未知资料类型。");
        }
        audit.Add(actor, "CreateAsset", new { kind, name, parentId, detail, temperatures });
        await db.SaveChangesAsync(); await tx.CommitAsync();
    }
    public async Task EditAsync(string key, string name, string detail, string actor)
    {
        var tokens = key.Split(':');
        if (tokens.Length != 2 || !int.TryParse(tokens[1], out var id)) throw new BusinessException("请选择要修改的资料。");
        name = Name(name); detail = detail.Trim();
        if (detail.Length > 200) throw new BusinessException("各字段最多200字。");
        using var lease = await writes.EnterAsync();
        await CheckNameAsync(tokens[0], name, id);
        object? entity = tokens[0] switch
        {
            "Customer" => await db.Customers.FindAsync(id), "Site" => await db.Sites.FindAsync(id),
            "Machine" => await db.Machines.FindAsync(id), "Batch" => await db.Batches.FindAsync(id),
            "Part" => await db.Parts.FindAsync(id), "Item" => await db.TestItems.FindAsync(id), _ => null
        };
        if (entity is null) throw new BusinessException("资料不存在。");
        var before = db.Entry(entity).CurrentValues.Properties.Where(p => p.Name is not ("Code" or "SerialNumber")).ToDictionary(p => p.Name, p => db.Entry(entity).Property(p.Name).CurrentValue);
        switch (entity)
        {
            case Customer c: c.Name = name; break;
            case Site s: s.Name = name; break;
            case Machine m: m.Name = name; m.LineName = detail; break;
            case StandardPartBatch b: b.Name = name; break;
            case StandardPart p: p.Name = name; p.Model = detail; break;
            case SpcTestItem i:
                if (detail.Length > 40) throw new BusinessException("单位最多40字。");
                i.Name = name; i.Unit = detail; break;
        }
        audit.Add(actor, "EditAsset", new { key, Before = before, After = new { name, detail } });
        await db.SaveChangesAsync();
    }
    private static void ConfigureTemperatures(Machine machine, IEnumerable<decimal> enabled)
    {
        var values = TemperatureRules.ValidateMany(enabled);
        if (machine.Temperatures.Select(x => x.Temperature).Union(values).Count() > 100) throw new BusinessException("每台机台最多配置100个温度。");
        foreach (var row in machine.Temperatures) row.IsEnabled = values.Contains(row.Temperature);
        foreach (var value in values.Except(machine.Temperatures.Select(x => x.Temperature))) machine.Temperatures.Add(new MachineTemperature { Temperature = value });
        machine.TemperaturesConfigured = true;
        machine.RequiredTemperatures = TemperatureRules.Format(values);
    }
    public async Task EditMachineAsync(int id, string name, int siteId, string line, bool active, decimal[] selected, decimal[] created, string actor)
    {
        name = Name(name); line = line.Trim();
        if (line.Length > 200) throw new BusinessException("产线最多200字。");
        using var lease = await writes.EnterAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var machine = await db.Machines.Include(x => x.Temperatures).Include(x => x.TestNests).ThenInclude(x => x.Temperatures).SingleOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("机台不存在。");
        await CheckNameAsync("Machine", name, id);
        var previousRequired = TemperatureRules.RequiredPairs(machine).Order().ToArray();
        var before = new { machine.Name, machine.SiteId, machine.LineName, machine.IsActive, Temperatures = machine.Temperatures.Select(x => new { x.Temperature, x.IsEnabled }).ToArray() };
        ConfigureTemperatures(machine, selected.Concat(created));
        machine.Name = name; machine.LineName = line; machine.IsActive = active;
        var state = await db.MachineStatuses.SingleOrDefaultAsync(x => x.MachineId == id);
        if (state is null) { state = new MachineSpcStatus { MachineId = id }; db.MachineStatuses.Add(state); }
        var rows = await db.TemperatureStatuses.Where(x => x.MachineId == id).ToListAsync();
        var required = TemperatureRules.RequiredPairs(machine);
        if (!previousRequired.SequenceEqual(required.Order()) || required.Length == 0)
            TemperatureRules.Recalculate(state, required, rows, time.GetUtcNow().UtcDateTime, false, await GetPassWindowAsync());
        audit.Add(actor, "EditMachine", new { Before = before, After = new { machine.Name, machine.SiteId, machine.LineName, machine.IsActive, Temperatures = machine.Temperatures.Select(x => new { x.Temperature, x.IsEnabled }).ToArray() } });
        await db.SaveChangesAsync(); await tx.CommitAsync();
    }
    public async Task SetTemperaturesAsync(int id, string temperatures, string actor)
    {
        var required = TemperatureRules.Parse(temperatures);
        using var lease = await writes.EnterAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var machine = await db.Machines.Include(x => x.Temperatures).Include(x => x.TestNests).ThenInclude(x => x.Temperatures).SingleOrDefaultAsync(x => x.Id == id) ?? throw new BusinessException("机台不存在。");
        var before = machine.RequiredTemperatures;
        ConfigureTemperatures(machine, required);
        var state = await db.MachineStatuses.SingleOrDefaultAsync(x => x.MachineId == id);
        if (state is null) { state = new MachineSpcStatus { MachineId = id }; db.MachineStatuses.Add(state); }
        var rows = await db.TemperatureStatuses.Where(x => x.MachineId == id).ToListAsync();
        TemperatureRules.Recalculate(state, TemperatureRules.RequiredPairs(machine), rows, time.GetUtcNow().UtcDateTime, false, await GetPassWindowAsync());
        audit.Add(actor, "MachineTemperatures", new { machine.Name, Before = before, After = machine.RequiredTemperatures });
        await db.SaveChangesAsync(); await tx.CommitAsync();
    }
    public async Task SaveTestNestAsync(int machineId, int nestId, string name, bool enabled, decimal[] selected, decimal[] added, string actor)
    {
        name = Name(name);
        var values = TemperatureRules.ValidateMany(selected.Concat(added));
        using var lease = await writes.EnterAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var machine = await db.Machines.Include(x => x.TestNests).ThenInclude(x => x.Temperatures).SingleOrDefaultAsync(x => x.Id == machineId) ?? throw new BusinessException("机台不存在。");
        var before = TemperatureRules.RequiredPairs(machine).Order().ToArray();
        if (machine.TestNests.Any(x => x.Id != nestId && x.Name == name)) throw new BusinessException("本机载台名称不能重复。", 409);
        var nest = nestId == 0 ? new MachineTestNest { Machine = machine } : machine.TestNests.SingleOrDefault(x => x.Id == nestId) ?? throw new BusinessException("载台不属于此机台。");
        if (nestId == 0)
        {
            if (machine.TestNests.Count >= 100) throw new BusinessException("每机最多100个载台。");
            machine.TestNests.Add(nest);
        }
        if (nest.Temperatures.Select(x => x.Temperature).Union(values).Count() > 100) throw new BusinessException("每载台最多100个温度。");
        nest.Name = name; nest.IsEnabled = enabled;
        foreach (var t in nest.Temperatures) t.IsEnabled = values.Contains(t.Temperature);
        foreach (var t in values.Except(nest.Temperatures.Select(x => x.Temperature))) nest.Temperatures.Add(new TestNestTemperature { Temperature = t });
        await db.SaveChangesAsync();
        var required = TemperatureRules.RequiredPairs(machine);
        if (!before.SequenceEqual(required.Order()))
        {
            var state = await db.MachineStatuses.SingleOrDefaultAsync(x => x.MachineId == machineId);
            if (state is null) { state = new MachineSpcStatus { MachineId = machineId }; db.MachineStatuses.Add(state); }
            TemperatureRules.Recalculate(state, required, await db.TemperatureStatuses.Where(x => x.MachineId == machineId).ToListAsync(), time.GetUtcNow().UtcDateTime, false, await GetPassWindowAsync());
        }
        audit.Add(actor, "SaveTestNest", new { machineId, nest.Id, name, enabled, Temperatures = values });
        await db.SaveChangesAsync(); await tx.CommitAsync();
    }
    private async Task<int> GetPassWindowAsync() => await db.Settings.Select(x => (int?)x.PassWindowMinutes).SingleOrDefaultAsync() ?? 10;
    public async Task SetMachineActiveAsync(int id, bool active, string actor)
    {
        using var lease = await writes.EnterAsync();
        var machine = await db.Machines.FindAsync(id) ?? throw new BusinessException("机台不存在。");
        audit.Add(actor, "MachineStatus", new { machine.Name, Before = machine.IsActive, After = active });
        machine.IsActive = active; await db.SaveChangesAsync();
    }
    public async Task RetireAsync(int id, PartStatus status, string reason, int? replacementId, string actor)
    {
        if (status == PartStatus.Active || !Enum.IsDefined(status) || string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
            throw new BusinessException("请选择停用状态并填写原因（最多1000字）。");
        using var lease = await writes.EnterAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var part = await db.Parts.FindAsync(id) ?? throw new BusinessException("标准件不存在。");
        if (part.Status != PartStatus.Active) throw new BusinessException("只能停用当前有效标准件。");
        if (replacementId.HasValue)
        {
            var next = await db.Parts.FindAsync(replacementId.Value) ?? throw new BusinessException("新标准件不存在，请先建档。");
            if (next.Id == id || next.Status != PartStatus.Active) throw new BusinessException("替换件必须是另一颗有效标准件。");
            var cursor = next.Id;
            var visited = new HashSet<int> { id };
            while (true)
            {
                if (!visited.Add(cursor)) throw new BusinessException("替换关系不能形成环。");
                var link = await db.Replacements.FirstOrDefaultAsync(x => x.OldPartId == cursor);
                if (link is null) break;
                cursor = link.NewPartId;
            }
            db.Replacements.Add(new StandardPartReplacement { OldPartId = id, NewPartId = next.Id, Reason = reason.Trim(), Actor = actor, CreatedAt = time.GetUtcNow().UtcDateTime });
        }
        part.Status = status; part.RetiredReason = reason.Trim(); part.RetiredBy = actor; part.RetiredAt = time.GetUtcNow().UtcDateTime;
        audit.Add(actor, "RetirePart", new { part.Name, Before = PartStatus.Active, After = status, reason, replacementId });
        await db.SaveChangesAsync(); await tx.CommitAsync();
    }
}
