using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Pages;

public class HistoryModel(SpcDbContext db) : AppPageModel
{
    [BindProperty(SupportsGet = true)] public string? Machine { get; set; }
    [BindProperty(SupportsGet = true)] public string? Part { get; set; }
    [BindProperty(SupportsGet = true)] public string? Result { get; set; }
    [BindProperty(SupportsGet = true)] public DateTimeOffset? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateTimeOffset? To { get; set; }
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;
    public int Total { get; set; }
    public List<SpcTest> Rows { get; set; } = [];
    public async Task OnGetAsync()
    {
        PageNumber = Math.Clamp(PageNumber, 1, 100000);
        var query = TestQueries.Filter(db, Machine, Part, Result, From, To);
        Total = await query.CountAsync();
        Rows = await query.OrderByDescending(x => x.Id).Skip((PageNumber - 1) * 50).Take(50).ToListAsync();
    }
}
