using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting.WindowsServices;
using SPCStandard.Data;
using SPCStandard.Contracts;
using SPCStandard.Services;

var commands = new[] { "--migrate", "--initialize", "--backup", "--reset-root-password" };
var builder = WebApplication.CreateBuilder(args.Where(x => !commands.Contains(x)).ToArray());
if (WindowsServiceHelpers.IsWindowsService())
    builder.Host.UseWindowsService(o => o.ServiceName = "SPC Standard");
var dataDirectory = Path.Combine(builder.Environment.ContentRootPath, "App_Data");
Directory.CreateDirectory(dataDirectory);
// 托管入口：从配置读取 Kestrel 监听地址，决定网页和 API 通过哪些 URL 对外提供服务。
var listenUrls = builder.Configuration["Hosting:Urls"];
if (!string.IsNullOrWhiteSpace(listenUrls)) builder.WebHost.UseUrls(listenUrls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
var hasHttpsEndpoint = listenUrls?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Any(url => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) == true;
var logDirectory = builder.Configuration["Logging:File:Directory"] ?? Path.Combine(dataDirectory, "logs");
builder.Logging.AddProvider(new FileLoggerProvider(logDirectory, TimeProvider.System));
// 基础设施层：数据保护密钥和 SQLite 数据库都默认放在 App_Data 下，便于部署为单现场内部系统。
var protection = builder.Services.AddDataProtection().SetApplicationName("SPCStandard")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDirectory, "keys")));
if (OperatingSystem.IsWindows()) protection.ProtectKeysWithDpapi();
builder.Services.AddDbContext<SpcDbContext>(o => o.UseSqlite(builder.Configuration.GetConnectionString("Spc")
    ?? $"Data Source={Path.Combine(dataDirectory, "spc.db")};Foreign Keys=True;Default Timeout=30"));
// Web 层：Razor Pages 负责人工操作页面，Controllers 负责 API 上传和查询。
builder.Services.AddIdentity<IdentityUser, IdentityRole>(o =>
{
    o.Password.RequiredLength = 12;
    o.Lockout.MaxFailedAccessAttempts = 5;
    o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
}).AddEntityFrameworkStores<SpcDbContext>().AddDefaultTokenProviders();
builder.Services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthentication.Scheme, _ => { });
builder.Services.ConfigureApplicationCookie(o =>
{
    o.LoginPath = "/Account/Login";
    o.AccessDeniedPath = "/Account/Denied";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.Events.OnRedirectToLogin = c => { if (c.Request.Path.StartsWithSegments("/api")) c.Response.StatusCode = 401; else c.Response.Redirect(c.RedirectUri); return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = c => { if (c.Request.Path.StartsWithSegments("/api")) c.Response.StatusCode = 403; else c.Response.Redirect(c.RedirectUri); return Task.CompletedTask; };
});
builder.Services.AddAuthorization();
builder.Services.AddRazorPages(o =>
{
    o.Conventions.AuthorizeFolder("/");
    o.Conventions.AllowAnonymousToPage("/Account/Login");
    o.Conventions.AllowAnonymousToPage("/Setup");
    o.Conventions.AllowAnonymousToPage("/Error");
});
builder.Services.AddControllers(o => o.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()))
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddAntiforgery(o => o.HeaderName = "X-CSRF-TOKEN");
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = 5 * 1024 * 1024);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 6 * 1024 * 1024);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<WriteCoordinator>();
// 业务层：数据来源解析 -> SPC 判定 -> 状态更新 -> 页面/API 查询，学习主线优先看这些 Service。
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<AssetService>();
builder.Services.AddScoped<RuleService>();
builder.Services.AddScoped<SpcEvaluationService>();
builder.Services.AddScoped<SpcTestService>();
builder.Services.AddScoped<MachineSpcService>();
builder.Services.AddScoped<FileImportService>();
builder.Services.AddScoped<XmlImportService>();
builder.Services.AddScoped<XmlCollectionService>();
  builder.Services.AddScoped<ProductDayChartBaselineService>();
  builder.Services.AddScoped<ProductDayChartQuery>();
  builder.Services.AddScoped<ProductDayReportSnapshotService>();
  builder.Services.AddScoped<ReportExportService>();
  builder.Services.AddScoped<ProcessCapabilityService>();
builder.Services.AddScoped<IProductDayChartBaselineProvider, ProductDayChartBaselineProvider>();
builder.Services.AddScoped<IProductDayChartRuleService, ProductDayChartRuleService>();
// 后台任务：一个负责 SPC 过期状态同步，一个负责 UNC 目录 XML 自动采集。
builder.Services.AddHostedService<ExpirationWorker>();
builder.Services.AddHostedService<XmlCollectionWorker>();
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);
builder.Services.AddProblemDetails();
var app = builder.Build();
if (args.Contains("--backup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await DatabaseMaintenance.BackupAsync(scope.ServiceProvider.GetRequiredService<SpcDbContext>(), builder.Configuration["Maintenance:BackupPath"] ?? "");
    return;
}
if (args.Contains("--migrate") || args.Contains("--initialize"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await DbInitializer.RunAsync(scope.ServiceProvider, builder.Configuration, args.Contains("--initialize"));
    return;
}
if (args.Contains("--reset-root-password"))
{
    var index = Array.IndexOf(args, "--reset-root-password");
    if (args.Length <= index + 2) throw new InvalidOperationException("Usage: SPCStandard.exe --reset-root-password <userName> <newPassword>");
    await using var scope = app.Services.CreateAsyncScope();
    await DbInitializer.ResetRootPasswordAsync(scope.ServiceProvider, args[index + 1], args[index + 2]);
    Console.WriteLine($"Root password has been reset for user '{args[index + 1]}'.");
    return;
}
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<SpcDbContext>();
    await DbInitializer.PrepareEmptyDatabaseAsync(db);
    if (!(await db.Database.GetPendingMigrationsAsync()).Any())
        await DbInitializer.EnsureRolesAsync(scope.ServiceProvider);
}
// 统一异常出口：业务异常直接返回给页面/API，其他异常返回通用错误，避免泄露内部细节。
app.UseExceptionHandler(error => error.Run(async context =>
{
    var exception = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    var code = exception is BusinessException business ? business.Status : exception is DbUpdateException ? 409 : 500;
    var message = exception is BusinessException ? exception.Message : code == 409 ? "数据冲突，请刷新后重试。" : "服务处理失败，请联系管理员。";
    if (context.Request.Path.StartsWithSegments("/api"))
        await Results.Problem(statusCode: code, title: message).ExecuteAsync(context);
    else { context.Response.StatusCode = code; context.Response.ContentType = "text/plain; charset=utf-8"; await context.Response.WriteAsync(message); }
}));
if (hasHttpsEndpoint)
{
    if (!app.Environment.IsDevelopment()) app.UseHsts();
    app.UseHttpsRedirection();
}
// 请求管道：静态文件 -> 路由 -> 首次初始化检查 -> 登录认证 -> 授权 -> Razor Pages/API。
app.UseStaticFiles();
app.UseRouting();
var localization = new RequestLocalizationOptions().SetDefaultCulture("zh-CN")
    .AddSupportedCultures("zh-CN", "en-US").AddSupportedUICultures("zh-CN", "en-US");
localization.RequestCultureProviders = [new QueryStringRequestCultureProvider(), new CookieRequestCultureProvider()];
app.UseRequestLocalization(localization);
app.Use(async (context, next) =>
{
    var culture = context.Features.Get<IRequestCultureFeature>();
    if (culture?.Provider is QueryStringRequestCultureProvider && !context.Request.Path.StartsWithSegments("/api"))
        context.Response.Cookies.Append(CookieRequestCultureProvider.DefaultCookieName,
            CookieRequestCultureProvider.MakeCookieValue(culture.RequestCulture),
            new CookieOptions { MaxAge = TimeSpan.FromDays(365), HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = context.Request.IsHttps });
    await next(context);
});
app.UseMiddleware<SetupMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.MapRazorPages();
app.MapControllers().RequireAuthorization();
app.Run();

public partial class Program { }
