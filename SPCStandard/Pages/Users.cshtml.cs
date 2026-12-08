using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Services;

namespace SPCStandard.Pages;

[Authorize(Roles = "Root")]
public class UsersModel(UserManager<IdentityUser> users, SpcDbContext db, AuditService audit, WriteCoordinator writes) : PageModel
{
    public List<(IdentityUser User, string Roles)> Rows { get; set; } = [];
    [BindProperty, Required] public string UserName { get; set; } = "";
    [BindProperty, Required, MinLength(12), DataType(DataType.Password)] public string Password { get; set; } = "";
    [BindProperty] public string Role { get; set; } = "Operator";
    public async Task OnGetAsync()
    {
        foreach (var user in await users.Users.OrderBy(x => x.UserName).ToListAsync()) Rows.Add((user, string.Join(",", await users.GetRolesAsync(user))));
    }
    public async Task<IActionResult> OnPostAsync()
    {
        if (!new[] { "Root", "Engineer", "Operator" }.Contains(Role)) ModelState.AddModelError("", "无效角色。");
        if (!ModelState.IsValid) { await OnGetAsync(); return Page(); }
        using var lease = await writes.EnterAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var user = new IdentityUser(UserName.Trim());
        try
        {
            DbInitializer.Check(await users.CreateAsync(user, Password));
            DbInitializer.Check(await users.AddToRoleAsync(user, Role));
            audit.Add(User.FindFirstValue(ClaimTypes.NameIdentifier)!, "CreateUser", new { user.UserName, Role });
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return RedirectToPage();
        }
        catch (BusinessException e) { ModelState.AddModelError("", e.Message); await OnGetAsync(); return Page(); }
    }
    public async Task<IActionResult> OnPostMaintainAsync(string id, string operation, string? role, string? newPassword)
    {
        using var lease = await writes.EnterAsync();
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFound();
        if (id == User.FindFirstValue(ClaimTypes.NameIdentifier)) return BadRequest("请用个人密码页面修改自身密码；不可修改当前Root角色。");
        await using var transaction = await db.Database.BeginTransactionAsync();
        try
        {
            switch (operation)
            {
                case "Enable":
                    DbInitializer.Check(await users.SetLockoutEndDateAsync(user, null));
                    DbInitializer.Check(await users.ResetAccessFailedCountAsync(user));
                    break;
                case "Role":
                    if (!new[] { "Root", "Engineer", "Operator" }.Contains(role)) throw new BusinessException("无效角色。");
                    if (await users.IsInRoleAsync(user, "Root") && role != "Root" && await OtherRootCountAsync(id) == 0) throw new BusinessException("至少保留一个Root账号。", 409);
                    DbInitializer.Check(await users.RemoveFromRolesAsync(user, await users.GetRolesAsync(user)));
                    DbInitializer.Check(await users.AddToRoleAsync(user, role!));
                    break;
                case "Password":
                    if (string.IsNullOrWhiteSpace(newPassword)) throw new BusinessException("新密码必填。");
                    var token = await users.GeneratePasswordResetTokenAsync(user);
                    DbInitializer.Check(await users.ResetPasswordAsync(user, token, newPassword));
                    break;
                default: throw new BusinessException("无效操作。");
            }
            DbInitializer.Check(await users.UpdateSecurityStampAsync(user));
            audit.Add(User.FindFirstValue(ClaimTypes.NameIdentifier)!, "MaintainUser", new { user.UserName, operation, Role = operation == "Role" ? role : null });
            await db.SaveChangesAsync(); await transaction.CommitAsync();
            return RedirectToPage();
        }
        catch (BusinessException e) { ModelState.AddModelError("", e.Message); await OnGetAsync(); return Page(); }
    }
    public async Task<IActionResult> OnPostDisableAsync(string id)
    {
        if (id == User.FindFirstValue(ClaimTypes.NameIdentifier)) return BadRequest("不能停用当前Root账号。");
        using var lease = await writes.EnterAsync();
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFound();
        if (await users.IsInRoleAsync(user, "Root") && await OtherRootCountAsync(id) == 0) return BadRequest("至少保留一个Root账号。");
        await using var transaction = await db.Database.BeginTransactionAsync();
        DbInitializer.Check(await users.SetLockoutEnabledAsync(user, true));
        DbInitializer.Check(await users.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue));
        DbInitializer.Check(await users.UpdateSecurityStampAsync(user));
        audit.Add(User.FindFirstValue(ClaimTypes.NameIdentifier)!, "DisableUser", new { user.UserName });
        await db.SaveChangesAsync(); await transaction.CommitAsync();
        return RedirectToPage();
    }
    private async Task<int> OtherRootCountAsync(string userId)
    {
        var roots = await users.GetUsersInRoleAsync("Root");
        return roots.Count(x => x.Id != userId && x.LockoutEnd != DateTimeOffset.MaxValue);
    }
}
