using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Pages;

[Authorize(Roles = "Root,Engineer")]
public class RulesModel(SpcDbContext db, RuleService service) : AppPageModel
{
    [BindProperty(SupportsGet = true)] public int? PartId { get; set; }
    [BindProperty(SupportsGet = true)] public decimal Temperature { get; set; } = 25;
    public List<decimal> ConfiguredTemperatures { get; set; } = [];
    public List<decimal> Temperatures { get; set; } = [];
    public List<StandardPart> Parts { get; set; } = [];
    public List<SpcTestItem> Items { get; set; } = [];
    public List<StandardPartRuleItem> Rules { get; set; } = [];
    public int Minutes { get; set; }
    public int PassWindowMinutes { get; set; }
    public async Task OnGetAsync()
    {
        Parts = await db.Parts.AsNoTracking().OrderBy(x => x.Name).ToListAsync();
        Temperatures = (await db.TestNestTemperatures.Select(x => x.Temperature).Union(db.RuleItems.Select(x => x.Temperature)).ToListAsync()).Append(25).Distinct().Order().ToList();
        Items = await db.TestItems.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Name).ToListAsync();
        if (PartId.HasValue)
        {
            ConfiguredTemperatures = (await db.RuleItems.Where(x => x.StandardPartId == PartId).Select(x => x.Temperature).Distinct().ToListAsync()).Order().ToList();
            Rules = await db.RuleItems.AsNoTracking().Include(x => x.TestItem).Where(x => x.StandardPartId == PartId && x.Temperature == Temperature).OrderBy(x => x.TestItem.Name).ToListAsync();
        }
        var settings = await db.Settings.AsNoTracking().SingleOrDefaultAsync();
        Minutes = settings?.ValidityMinutes ?? 0;
        PassWindowMinutes = settings?.PassWindowMinutes ?? 10;
    }
    public Task<IActionResult> OnPostItemAsync(int itemId, decimal? lower, decimal? upper, decimal? target)
    {
        if (!CanManage) return Task.FromResult<IActionResult>(Forbid());
        return SaveAsync(() => ModelState.IsValid && lower.HasValue && upper.HasValue ? service.SaveItemAsync(PartId ?? 0, itemId, lower.Value, upper.Value, target, Actor, Temperature) : throw new BusinessException("温度及上下限必填且数值格式必须合法。"));
    }
    public Task<IActionResult> OnPostRemoveAsync(int itemId) => !CanManage ? Task.FromResult<IActionResult>(Forbid()) : SaveAsync(() => ModelState.IsValid ? service.RemoveItemAsync(PartId ?? 0, itemId, Actor, Temperature) : throw new BusinessException("温度格式不合法。"));
    public Task<IActionResult> OnPostSettingsAsync(int minutes) => !CanManage ? Task.FromResult<IActionResult>(Forbid()) : SaveAsync(() => ModelState.IsValid ? service.SetValidityAsync(minutes, Actor) : throw new BusinessException("有效时长格式不合法。"));
    public Task<IActionResult> OnPostPassWindowAsync(int minutes) => !CanManage ? Task.FromResult<IActionResult>(Forbid()) : SaveAsync(() => ModelState.IsValid ? service.SetPassWindowAsync(minutes, Actor) : throw new BusinessException(UiText.Text("PASS判定窗口格式不合法。", "Enter a valid PASS window.")));
    private async Task<IActionResult> SaveAsync(Func<Task> action)
    {
        var result = await ExecuteAsync(action, OnGetAsync);
        return result is RedirectToPageResult ? RedirectToPage(new { PartId, Temperature }) : result;
    }
}
