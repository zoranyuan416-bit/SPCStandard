using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Data;

public static class DbInitializer
{
    public static async Task PrepareEmptyDatabaseAsync(SpcDbContext db, CancellationToken ct = default)
    {
        await db.Database.OpenConnectionAsync(ct);
        bool empty;
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name NOT GLOB 'sqlite_*';";
            empty = Convert.ToInt64(await command.ExecuteScalarAsync(ct)) == 0;
        }
        finally { await db.Database.CloseConnectionAsync(); }
        if (!empty) return;
        await db.Database.MigrateAsync(ct);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
    }

    public static async Task<bool> IsInitializedAsync(SpcDbContext db, CancellationToken ct = default) =>
        await db.Users.AnyAsync(ct) || await db.Settings.AnyAsync(ct) || await db.Audits.AnyAsync(x => x.Action == "Initialize", ct);

    public static async Task RunAsync(IServiceProvider services, IConfiguration config, bool initialize)
    {
        var db = services.GetRequiredService<SpcDbContext>();
        await db.Database.MigrateAsync();
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        await EnsureRolesAsync(services);
        if (!initialize) return;
        var name = config["Bootstrap:UserName"] ?? throw new InvalidOperationException("请设置Bootstrap:UserName。");
        var password = config["Bootstrap:Password"] ?? throw new InvalidOperationException("请通过外部秘密配置Bootstrap:Password。");
        if (!int.TryParse(config["Bootstrap:ValidityMinutes"], out var minutes) || minutes is < 1 or > 525600)
            throw new InvalidOperationException("Bootstrap:ValidityMinutes必须为1到525600分钟。");
        await InitializeAsync(services, name, password, minutes);
    }

    public static async Task InitializeAsync(IServiceProvider services, string name, string password, int minutes, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new BusinessException("请输入管理员用户名。");
        if (minutes is < 1 or > 525600) throw new BusinessException("SPC有效期必须为1到525600分钟。");
        using var lease = await services.GetRequiredService<WriteCoordinator>().EnterAsync(ct);
        var db = services.GetRequiredService<SpcDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await IsInitializedAsync(db, ct)) throw new BusinessException("系统已初始化，不可重复初始化。请登录后使用管理页面。", 409);
        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in new[] { "Root", "Engineer", "Operator" })
            if (!await roles.RoleExistsAsync(role)) Check(await roles.CreateAsync(new IdentityRole(role)));
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        var user = new IdentityUser(name);
        Check(await users.CreateAsync(user, password));
        Check(await users.AddToRoleAsync(user, "Root"));
        db.Settings.Add(new SpcSettings { ValidityMinutes = minutes });
        services.GetRequiredService<AuditService>().Add(user.Id, "Initialize", new { UserName = name, ValidityMinutes = minutes });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public static async Task ResetRootPasswordAsync(IServiceProvider services, string name, string password, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new BusinessException("请输入用户名。");
        if (string.IsNullOrWhiteSpace(password)) throw new BusinessException("请输入新密码。");

        using var lease = await services.GetRequiredService<WriteCoordinator>().EnterAsync(ct);
        var db = services.GetRequiredService<SpcDbContext>();
        await db.Database.MigrateAsync(ct);
        await EnsureRolesAsync(services);

        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        var user = await users.FindByNameAsync(name.Trim()) ?? throw new BusinessException("未找到指定用户。", 404);
        if (!await users.IsInRoleAsync(user, "Root")) throw new BusinessException("只能重置 Root 用户密码。", 403);

        var token = await users.GeneratePasswordResetTokenAsync(user);
        Check(await users.ResetPasswordAsync(user, token, password));
        Check(await users.SetLockoutEndDateAsync(user, null));
        Check(await users.ResetAccessFailedCountAsync(user));
        Check(await users.UpdateSecurityStampAsync(user));

        services.GetRequiredService<AuditService>().Add("SYSTEM", "ResetRootPassword", new { user.UserName });
        await db.SaveChangesAsync(ct);
    }

    public static async Task EnsureRolesAsync(IServiceProvider services)
    {
        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in new[] { "Root", "Engineer", "Operator" })
            if (!await roles.RoleExistsAsync(role)) Check(await roles.CreateAsync(new IdentityRole(role)));
        if (!await roles.RoleExistsAsync("Admin")) return;

        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        var db = services.GetRequiredService<SpcDbContext>();
        var audit = services.GetService<AuditService>();
        var changed = false;
        foreach (var user in await users.GetUsersInRoleAsync("Admin"))
        {
            if (!await users.IsInRoleAsync(user, "Root"))
            {
                Check(await users.AddToRoleAsync(user, "Root"));
                Check(await users.UpdateSecurityStampAsync(user));
                audit?.Add("SYSTEM", "UpgradeAdminToRoot", new { user.UserName });
                changed = true;
            }
        }
        if (changed) await db.SaveChangesAsync();
    }
    public static void Check(IdentityResult result)
    {
        if (!result.Succeeded) throw new BusinessException(string.Join("；", result.Errors.Select(x => x.Description)));
    }
}
