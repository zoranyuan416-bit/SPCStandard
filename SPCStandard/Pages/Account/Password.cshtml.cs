using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using SPCStandard.Data;
using SPCStandard.Services;

namespace SPCStandard.Pages.Account;

public class PasswordModel(UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, SpcDbContext db, WriteCoordinator writes, AuditService audit) : AppPageModel
{
    [BindProperty, Required, DataType(DataType.Password)] public string CurrentPassword { get; set; } = "";
    [BindProperty, Required, MinLength(12), DataType(DataType.Password)] public string NewPassword { get; set; } = "";
    [BindProperty, Required, Compare(nameof(NewPassword)), DataType(DataType.Password)] public string ConfirmPassword { get; set; } = "";
    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();
        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();
        using var lease = await writes.EnterAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var result = await users.ChangePasswordAsync(user, CurrentPassword, NewPassword);
        if (!result.Succeeded) { foreach(var error in result.Errors) ModelState.AddModelError("", error.Description); return Page(); }
        audit.Add(Actor, "ChangeOwnPassword", new { user.UserName });
        await db.SaveChangesAsync(); await tx.CommitAsync();
        await signIn.RefreshSignInAsync(user);
        return RedirectToPage("/Index");
    }
}
