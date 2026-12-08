using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Services;

namespace SPCStandard.Pages;

public abstract class AppPageModel : PageModel
{
    public string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new BusinessException("请先登录。", 401);
    public bool CanManage => User.IsInRole("Root") || User.IsInRole("Engineer");
    protected async Task<IActionResult> ExecuteAsync(Func<Task> action, Func<Task> reload)
    {
        try { await action(); return RedirectToPage(); }
        catch (BusinessException e) { ModelState.AddModelError("", e.Message); }
        catch (DbUpdateException) { ModelState.AddModelError("", "名称重复或数据冲突，请检查名称并刷新重试。"); }
        await reload(); return Page();
    }
}
