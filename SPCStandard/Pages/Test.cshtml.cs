using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Pages;

public class TestModel(SpcDbContext db, MachineSpcService states) : AppPageModel
{
    public SpcTest Test { get; set; } = null!;
    public MachineStatusView? Current { get; set; }
    public async Task<IActionResult> OnGetAsync(long id)
    {
        var test = await db.Tests.AsNoTracking().Include(x => x.Parts).ThenInclude(x => x.Results).SingleOrDefaultAsync(x => x.Id == id);
        if (test is null) return NotFound();
        Test = test; Current = (await states.GetAsync(test.MachineId)).SingleOrDefault();
        return Page();
    }
}
