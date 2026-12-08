using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Services;

public class RuleService(SpcDbContext db, WriteCoordinator writes, AuditService audit)
{
    public async Task SaveItemAsync(int partId, int itemId, decimal lower, decimal upper, decimal? target, string actor, decimal temperature = 25)
    {
        temperature = TemperatureRules.Validate(temperature);
        if (lower > upper || target.HasValue && (target < lower || target > upper)) throw new BusinessException("需满足下限≤上限，目标值（如填写）需位于范围内。");
        using var lease = await writes.EnterAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        if (!await db.Parts.AnyAsync(x => x.Id == partId && x.Status == PartStatus.Active)) throw new BusinessException("标准件不存在或已停用。");
        var item = await db.TestItems.FindAsync(itemId) ?? throw new BusinessException("项目不存在。");
        if (!item.IsActive) throw new BusinessException("项目已停用。");
        var existing = await db.RuleItems.SingleOrDefaultAsync(x => x.StandardPartId == partId && x.Temperature == temperature && x.TestItemId == itemId);
        var before = existing is null ? null : new { existing.Target, existing.Lower, existing.Upper };
        if (existing is null)
        {
            existing = new StandardPartRuleItem { StandardPartId = partId, Temperature = temperature, TestItemId = itemId };
            db.RuleItems.Add(existing);
        }
        existing.Lower = lower; existing.Upper = upper; existing.Target = target;
        audit.Add(actor, "SaveRuleItem", new { partId, temperature, itemId, item.Name, Before = before, lower, upper, target });
        await db.SaveChangesAsync(); await tx.CommitAsync();
    }
    public async Task RemoveItemAsync(int partId, int itemId, string actor, decimal temperature = 25)
    {
        temperature = TemperatureRules.Validate(temperature);
        using var lease = await writes.EnterAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var item = await db.RuleItems.Include(x => x.TestItem).SingleOrDefaultAsync(x => x.StandardPartId == partId && x.Temperature == temperature && x.TestItemId == itemId)
            ?? throw new BusinessException("项目已不在该标准件规则中，请刷新页面。", 409);
        audit.Add(actor, "RemoveRuleItem", new { partId, temperature, itemId, item.TestItem.Name, item.Target, item.Lower, item.Upper });
        db.RuleItems.Remove(item);
        await db.SaveChangesAsync(); await tx.CommitAsync();
    }

    public async Task SetTestItemActiveAsync(int itemId, bool active, string actor)
    {
        using var lease = await writes.EnterAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var item = await db.TestItems.FindAsync(itemId) ?? throw new BusinessException("项目不存在。");
        if (item.IsActive == active) throw new BusinessException("项目状态已变更，请刷新后重试。", 409);
        item.IsActive = active;
        if (!active)
        {
            var rules = await db.RuleItems.Where(x => x.TestItemId == itemId).ToListAsync();
            foreach (var rule in rules)
                audit.Add(actor, "RemoveRuleItem", new { rule.StandardPartId, rule.Temperature, itemId, item.Name, rule.Target, rule.Lower, rule.Upper });
            db.RuleItems.RemoveRange(rules);
        }
        audit.Add(actor, "TestItemStatus", new { item.Id, item.Name, IsActive = active });
        await db.SaveChangesAsync(); await tx.CommitAsync();
    }

    public async Task SetValidityAsync(int minutes, string actor)
    {
        if (minutes is < 1 or > 525600) throw new BusinessException("有效时长须为1到525600分钟。");
        using var lease = await writes.EnterAsync();
        var settings = await db.Settings.SingleAsync();
        audit.Add(actor, "ValidityMinutes", new { Before = settings.ValidityMinutes, After = minutes });
        settings.ValidityMinutes = minutes;
        await db.SaveChangesAsync();
    }

    public async Task SetPassWindowAsync(int minutes, string actor)
    {
        if (minutes is < 1 or > 525600) throw new BusinessException(UiText.Text("PASS判定窗口须为1到525600分钟。", "The PASS window must be between 1 and 525,600 minutes."));
        using var lease = await writes.EnterAsync();
        var settings = await db.Settings.SingleAsync();
        audit.Add(actor, "PassWindowMinutes", new { Before = settings.PassWindowMinutes, After = minutes });
        settings.PassWindowMinutes = minutes;
        await db.SaveChangesAsync();
    }
}
