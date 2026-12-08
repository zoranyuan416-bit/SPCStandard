using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Pages;

[Authorize(Roles = "Root,Engineer")]
public class XmlCollectionModel(SpcDbContext db, XmlCollectionService service) : AppPageModel
{
    [BindProperty] public string DirectoryPath { get; set; } = "";
    [BindProperty] public bool IsEnabled { get; set; }
    public XmlCollectionSettings? Settings { get; set; }
    public List<XmlCollectionRecord> Records { get; set; } = [];
    public async Task OnGetAsync()
    {
        Settings = await db.XmlCollectionSettings.AsNoTracking().SingleOrDefaultAsync();
        if (Request.Method == "GET") { DirectoryPath = Settings?.DirectoryPath ?? ""; IsEnabled = Settings?.IsEnabled ?? false; }
        Records = await db.XmlCollectionRecords.AsNoTracking().OrderByDescending(x => x.Id).Take(100).ToListAsync();
    }
    public Task<IActionResult> OnPostAsync() => ExecuteAsync(() => service.ConfigureAsync(DirectoryPath ?? "", IsEnabled, Actor), OnGetAsync);
}
