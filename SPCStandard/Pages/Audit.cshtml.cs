using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Pages;

[Authorize(Roles = "Root,Engineer")]
public class AuditModel(SpcDbContext db) : AppPageModel
{
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;
    public List<AuditLog> Rows { get; set; } = [];
    public int Total { get; set; }
    public async Task OnGetAsync()
    {
        PageNumber = Math.Clamp(PageNumber, 1, 100000);
        Total = await db.Audits.CountAsync();
        Rows = await db.Audits.AsNoTracking().OrderByDescending(x => x.Id).Skip((PageNumber - 1) * 50).Take(50).ToListAsync();
    }
}
