using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SPCStandard.Data;
using SPCStandard.Services;

namespace SPCStandard.Pages;

public class SetupModel(IServiceProvider services) : PageModel
{
    [BindProperty, Required(ErrorMessage = "请输入管理员用户名。"), StringLength(256)]
    public string UserName { get; set; } = "";

    [BindProperty, Required(ErrorMessage = "请输入管理员密码。"), MinLength(12, ErrorMessage = "密码至少需要12位。"), DataType(DataType.Password)]
    public string Password { get; set; } = "";

    [BindProperty, Required(ErrorMessage = "请再次输入密码。"), Compare(nameof(Password), ErrorMessage = "两次输入的密码不一致。"), DataType(DataType.Password)]
    public string ConfirmPassword { get; set; } = "";

    [BindProperty, Required(ErrorMessage = "请输入SPC有效期。"), Range(1, 525600, ErrorMessage = "SPC有效期必须为1到525600分钟。")]
    public int? ValidityMinutes { get; set; }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();
        try
        {
            await DbInitializer.InitializeAsync(services, UserName, Password, ValidityMinutes!.Value, HttpContext.RequestAborted);
            TempData["SetupMessage"] = UiText.Text("初始化成功，请使用刚创建的管理员账号登录。", "Setup is complete. Sign in with the administrator account you just created.");
            return RedirectToPage("/Account/Login");
        }
        catch (BusinessException e)
        {
            ModelState.AddModelError("", e.Message);
            Response.StatusCode = e.Status;
            return Page();
        }
    }
}
