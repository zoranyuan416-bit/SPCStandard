using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Pages;

public class SpcChartModel(SpcDbContext db) : AppPageModel
{
    [BindProperty(SupportsGet = true)] public string? Machine { get; set; }
    [BindProperty(SupportsGet = true)] public string? TestNest { get; set; }
    [BindProperty(SupportsGet = true)] public decimal? Temperature { get; set; }
    [BindProperty(SupportsGet = true)] public string? Item { get; set; }
    [BindProperty(SupportsGet = true)] public DateTimeOffset? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateTimeOffset? To { get; set; }

    public int Total { get; set; }
    public List<string> Machines { get; set; } = [];
    public List<string> TestNests { get; set; } = [];
    public List<decimal> Temperatures { get; set; } = [];
    public List<string> Items { get; set; } = [];
    public List<SpcChartPoint> Points { get; set; } = [];
    public string ChartJson { get; set; } = "[]";
    public string ChartOptionsJson { get; set; } = "[]";
    public string SelectedJson => JsonSerializer.Serialize(new
    {
        machine = Machine ?? "",
        nest = TestNest ?? "",
        temperature = Temperature?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
        item = Item ?? ""
    });
    private static DateTimeOffset LocalNowMinute()
    {
        var now = DateTimeOffset.Now;
        return new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, now.Offset);
    }

    public async Task OnGetAsync()
    {
        var now = LocalNowMinute();
        From ??= now.AddDays(-7);
        To ??= now;

        var configuredMachines = await db.Machines.AsNoTracking().Include(x => x.TestNests).ThenInclude(x => x.Temperatures).Where(x => x.IsActive).OrderBy(x => x.Name).ToListAsync();
        var ruleItems = await db.RuleItems.AsNoTracking().Include(x => x.TestItem).Include(x => x.StandardPart)
            .Where(x => x.TestItem.IsActive && x.StandardPart.Status == PartStatus.Active)
            .Select(x => new { x.Temperature, x.TestItem.Name }).Distinct().ToListAsync();
        ChartOptionsJson = JsonSerializer.Serialize(configuredMachines.Select(m => new
        {
            name = m.Name,
            nests = m.TestNests.Where(n => n.IsEnabled).OrderBy(n => n.Name).Select(n => new
            {
                name = n.Name,
                temperatures = n.Temperatures.Where(t => t.IsEnabled).OrderBy(t => t.Temperature).Select(t => new
                {
                    value = t.Temperature,
                    items = ruleItems.Where(i => i.Temperature == t.Temperature).Select(i => i.Name).Distinct().OrderBy(i => i).ToArray()
                }).ToArray()
            }).ToArray()
        }));
        Machines = configuredMachines.Select(x => x.Name).ToList();

        var machineName = string.IsNullOrWhiteSpace(Machine) ? null : AssetService.Name(Machine);
        var nestName = string.IsNullOrWhiteSpace(TestNest) ? null : AssetService.Name(TestNest);
        var itemName = string.IsNullOrWhiteSpace(Item) ? null : AssetService.Name(Item);
        var machineKey = machineName?.ToUpperInvariant();
        var nestKey = nestName?.ToUpperInvariant();
        var itemKey = itemName?.ToUpperInvariant();

        var selectedMachine = machineKey is null ? null : configuredMachines.SingleOrDefault(x => x.Name.ToUpper() == machineKey);
        TestNests = selectedMachine?.TestNests.Where(x => x.IsEnabled).OrderBy(x => x.Name).Select(x => x.Name).ToList() ?? [];
        var selectedNest = nestKey is null ? null : selectedMachine?.TestNests.SingleOrDefault(x => x.IsEnabled && x.Name.ToUpper() == nestKey);
        Temperatures = selectedNest?.Temperatures.Where(x => x.IsEnabled).OrderBy(x => x.Temperature).Select(x => x.Temperature).ToList()
            ?? selectedMachine?.TestNests.Where(x => x.IsEnabled).SelectMany(x => x.Temperatures).Where(x => x.IsEnabled).Select(x => x.Temperature).Distinct().OrderBy(x => x).ToList()
            ?? [];

        var resultBase = db.Set<SpcTestResult>().AsNoTracking();
        if (machineKey is not null) resultBase = resultBase.Where(x => x.PartTest.SpcTest.MachineName.ToUpper() == machineKey || x.PartTest.SpcTest.Machine.Name.ToUpper() == machineKey);
        if (nestKey is not null) resultBase = resultBase.Where(x => x.PartTest.TestNestName != null && x.PartTest.TestNestName.ToUpper() == nestKey);
        if (Temperature.HasValue) resultBase = resultBase.Where(x => x.PartTest.Temperature == Temperature.Value);
        Items = ruleItems.Where(x => !Temperature.HasValue || x.Temperature == Temperature.Value).Select(x => x.Name).Distinct().OrderBy(x => x).ToList();

        if (machineName is null || itemKey is null) return;

        var start = From?.UtcDateTime;
        var end = To?.UtcDateTime;
        var query = resultBase.Where(x => x.ItemName.ToUpper() == itemKey && x.Actual != null);
        if (start.HasValue) query = query.Where(x => (x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt) >= start.Value);
        if (end.HasValue) query = query.Where(x => (x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt) <= end.Value);

        Total = await query.CountAsync();
        Points = await query.OrderBy(x => x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt).ThenBy(x => x.PartTest.SpcTest.ReceiptOrder).ThenBy(x => x.Id).Take(2000).Select(x => new SpcChartPoint(
            x.Id,
            x.PartTest.SpcTest.Id,
            x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt,
            x.PartTest.SpcTest.ReceivedAt,
            x.PartTest.SpcTest.TestedAt,
            x.PartTest.SpcTest.MachineName,
            x.PartTest.TestNestName ?? UiText.Text("旧历史：未记录载台", "Legacy record: no nest recorded"),
            x.PartTest.Temperature,
            x.PartTest.PartName,
            x.PartTest.StandardPart.SerialNumber,
            x.ItemName,
            x.Unit,
            x.Actual!.Value,
            x.Lower,
            x.Upper,
            x.Target,
            x.Result)).ToListAsync();

        ChartJson = JsonSerializer.Serialize(Points.Select((x, i) => new
        {
            index = i,
            time = x.CurveTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
            utc = x.CurveTime.ToString("u"),
            receivedAt = x.ReceivedAt.ToString("u"),
            testedAt = x.TestedAt?.ToString("u"),
            testId = x.TestId,
            nest = x.TestNest,
            temperature = x.Temperature,
            sn = string.IsNullOrWhiteSpace(x.SerialNumber) ? x.PartName : x.SerialNumber,
            partName = x.PartName,
            item = x.ItemName,
            unit = x.Unit,
            actual = x.Actual,
            lower = x.Lower,
            upper = x.Upper,
            target = x.Target,
            result = x.Result.ToString()
        }));
    }
}

public record SpcChartPoint(long ResultId, long TestId, DateTime CurveTime, DateTime ReceivedAt, DateTime? TestedAt, string MachineName, string TestNest, decimal Temperature, string PartName, string SerialNumber, string ItemName, string Unit, decimal Actual, decimal Lower, decimal Upper, decimal? Target, SpcStatus Result);
