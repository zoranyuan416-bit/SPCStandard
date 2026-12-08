using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Pages;

[Authorize(Roles = "Root,Engineer")]
public class AssetsModel(SpcDbContext db, AssetService service, RuleService rules) : AppPageModel
{
    public List<Machine> Machines { get; set; } = [];
    private static decimal[] ParseTemperatures(string? value) => string.IsNullOrWhiteSpace(value) ? [] : TemperatureRules.Parse(value);
    public List<StandardPartBatch> Batches { get; set; } = [];
    public List<StandardPart> Parts { get; set; } = [];
    public List<SpcTestItem> Items { get; set; } = [];
    public List<StandardPartReplacement> Replacements { get; set; } = [];
    public IEnumerable<(string Key, string Label)> EditChoices =>
        Machines.Select(x => ($"Machine:{x.Id}", $"{UiText.Text("机台", "Machine")} {x.Name}"))
        .Concat(Batches.Select(x => ($"Batch:{x.Id}", $"{UiText.Text("批次", "Batch")} {x.Name}")))
        .Concat(Parts.Select(x => ($"Part:{x.Id}", $"{UiText.Text("标准件", "Standard Part")} {x.Name}")))
        .Concat(Items.Select(x => ($"Item:{x.Id}", $"{UiText.Text("项目", "Item")} {x.Name}")));
    public async Task OnGetAsync()
    {
        Machines = await db.Machines.AsNoTracking().Include(x => x.Temperatures).Include(x => x.TestNests).ThenInclude(x => x.Temperatures).OrderBy(x => x.Name).ToListAsync();
        Batches = await db.Batches.AsNoTracking().OrderBy(x => x.Name).ToListAsync();
        Parts = await db.Parts.AsNoTracking().Include(x => x.Batch).Include(x => x.RuleItems).OrderBy(x => x.Name).ToListAsync();
        Items = await db.TestItems.AsNoTracking().OrderBy(x => x.Name).ToListAsync();
        Replacements = await db.Replacements.AsNoTracking().Include(x => x.OldPart).Include(x => x.NewPart).OrderByDescending(x => x.Id).Take(100).ToListAsync();
    }
    public Task<IActionResult> OnPostAsync(string kind, string name, int parentId, string detail = "", string? temperatures = null) => !CanManage ? Task.FromResult<IActionResult>(Forbid()) : ExecuteAsync(() => service.CreateAsync(kind, name ?? "", parentId, detail ?? "", Actor, kind == "Machine" ? ParseTemperatures(temperatures ?? "25,50,70") : null), OnGetAsync);
    public Task<IActionResult> OnPostEditMachineAsync(int id, string name, string? line, bool active, decimal[]? selectedTemperatures, string? newTemperatures) => !CanManage ? Task.FromResult<IActionResult>(Forbid()) : ExecuteAsync(() => ModelState.IsValid ? service.EditMachineAsync(id, name ?? "", 0, line ?? "", active, selectedTemperatures ?? [], ParseTemperatures(newTemperatures), Actor) : throw new BusinessException("机台参数格式不合法。"), OnGetAsync);
    public Task<IActionResult> OnPostTestNestAsync(int machineId, int nestId, string name, bool enabled, decimal[]? selected, string? added) => !CanManage ? Task.FromResult<IActionResult>(Forbid()) : ExecuteAsync(() => ModelState.IsValid ? service.SaveTestNestAsync(machineId, nestId, name ?? "", enabled, selected ?? [], ParseTemperatures(added), Actor) : throw new BusinessException("载台参数格式不合法。"), OnGetAsync);
    public Task<IActionResult> OnPostItemAsync(int id, bool active) => !CanManage ? Task.FromResult<IActionResult>(Forbid()) : ExecuteAsync(() => rules.SetTestItemActiveAsync(id, active, Actor), OnGetAsync);
    public Task<IActionResult> OnPostMachineAsync(int id, bool active) => !CanManage ? Task.FromResult<IActionResult>(Forbid()) : ExecuteAsync(() => service.SetMachineActiveAsync(id, active, Actor), OnGetAsync);
    public Task<IActionResult> OnPostTemperaturesAsync(int id, string temperatures) => !CanManage ? Task.FromResult<IActionResult>(Forbid()) : ExecuteAsync(() => service.SetTemperaturesAsync(id, temperatures, Actor), OnGetAsync);
    public Task<IActionResult> OnPostEditAsync(string key, string name, string detail) => !CanManage ? Task.FromResult<IActionResult>(Forbid()) : ExecuteAsync(() => service.EditAsync(key ?? "", name ?? "", detail ?? "", Actor), OnGetAsync);
    public Task<IActionResult> OnPostRetireAsync(int id, PartStatus status, string reason, int? replacementId) => !CanManage ? Task.FromResult<IActionResult>(Forbid()) : ExecuteAsync(() => service.RetireAsync(id, status, reason ?? "", replacementId, Actor), OnGetAsync);
}
