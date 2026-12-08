using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Pages;

public class UploadModel(SpcDbContext db, FileImportService imports, SpcTestService tests) : AppPageModel
{
    [BindProperty] public IFormFile? DataFile { get; set; }
    [BindProperty] public string MachineName { get; set; } = "";
    [BindProperty] public string RequestId { get; set; } = Guid.NewGuid().ToString("N");
    public List<Machine> Machines { get; set; } = [];
    [BindProperty] public decimal? Temperature { get; set; }
    [BindProperty] public string? TestNest { get; set; }
    public List<string> TestNests { get; set; } = [];
    public List<decimal> Temperatures { get; set; } = [];
    public async Task OnGetAsync()
    {
        Machines = await db.Machines.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Name).ToListAsync();
        Temperatures = (await db.TestNestTemperatures.Select(x => x.Temperature).Union(db.RuleItems.Select(x => x.Temperature)).ToListAsync()).Distinct().Order().ToList();
        TestNests = await db.TestNests.Select(x => x.Name).Distinct().OrderBy(x => x).ToListAsync();
    }
    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        try
        {
            if (DataFile is null) throw new BusinessException("请选择CSV/XLSX文件。");
            if (!ModelState.IsValid) throw new BusinessException("温度格式不合法。");
            var upload = await imports.ReadAsync(DataFile, MachineName, RequestId, ct, Temperature, TestNest);
            var test = await tests.SubmitAsync(upload.Input, Actor, upload.Raw, upload.FileName, upload.Source, ct, upload.Receipt);
            return RedirectToPage("/Test", new { id = test.Id });
        }
        catch (BusinessException e) { ModelState.AddModelError("", e.Message); }
        await OnGetAsync(); return Page();
    }
    public IActionResult OnGetTemplate()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("SPC");
        var rows = new[] { new[] { "MachineName", "PartName", "TestNest", "Temperature", "ItemName", "Value" }, new[] { "测试机一", "标准件一", "LeftA", "25", "阈值电流", "10.12" }, new[] { "测试机一", "标准件一", "LeftA", "25", "波长", "1550.2" } };
        for (var r = 0; r < rows.Length; r++) for (var c = 0; c < rows[r].Length; c++) sheet.Cell(r + 1, c + 1).Value = rows[r][c];
        using var stream = new MemoryStream(); workbook.SaveAs(stream);
        return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "spc-template.xlsx");
    }
}
