using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public class SetupFactory(string? remoteAddress = "127.0.0.1", string? databasePath = null) : WebApplicationFactory<Program>
{
    public string DatabasePath { get; } = databasePath ?? Path.Combine(Path.GetTempPath(), $"spc-setup-{Guid.NewGuid():N}.db");
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<SpcDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<SpcDbContext>>();
            services.AddDbContext<SpcDbContext>(o => o.UseSqlite($"Data Source={DatabasePath};Foreign Keys=True;Pooling=False"));
            services.AddSingleton<IStartupFilter>(new ConnectionFilter(remoteAddress));
        });
    }
    private sealed class ConnectionFilter(string? address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, continuation) =>
            {
                context.Connection.RemoteIpAddress = address is null ? null : IPAddress.Parse(address);
                await continuation(context);
            });
            next(app);
        };
    }
    public HttpClient Client(string host = "localhost") => CreateClient(new WebApplicationFactoryClientOptions
    { BaseAddress = new Uri($"https://{host}"), AllowAutoRedirect = false });
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && databasePath is null) DeleteDatabase(DatabasePath);
    }
    public static void DeleteDatabase(string path)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" }) if (File.Exists(path + suffix)) File.Delete(path + suffix);
    }
}

public class SetupTests
{
    private const string Password = "Only_For_Setup_Tests!123";
    private static string Token(string html)
    {
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, "页面缺少防伪令牌");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }
    private static Dictionary<string, string> Form(string token) => new()
    {
        ["UserName"] = "firstadmin", ["Password"] = Password, ["ConfirmPassword"] = Password,
        ["ValidityMinutes"] = "90", ["__RequestVerificationToken"] = token
    };
    private static async Task<HttpResponseMessage> Initialize(HttpClient client) =>
        await client.PostAsync("/Setup", new FormUrlEncodedContent(Form(Token(await client.GetStringAsync("/Setup")))));

    [Fact] public async Task WebLanguageCanBeSwitchedAndPersistsAcrossRequests()
    {
        using var factory = new SetupFactory(); using var client = factory.Client();
        Assert.Contains("lang=\"en-US\"", await client.GetStringAsync("/Setup?culture=en-US"));
        Assert.Contains("First-run Setup", await client.GetStringAsync("/Setup"));
        Assert.Contains("lang=\"zh-CN\"", await client.GetStringAsync("/Setup?culture=zh-CN"));
        Assert.Contains("首次运行设置", WebUtility.HtmlDecode(await client.GetStringAsync("/Setup")));
    }

    [Fact] public async Task EmptyDatabaseStartsAndRoutesToSetup()
    {
        using var factory = new SetupFactory(); using var client = factory.Client();
        foreach (var path in new[] { "/", "/Account/Login", "/Rules" })
        {
            var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/Setup", response.Headers.Location!.OriginalString);
        }
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/machines/1/spc-status")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsync("/Rules", new StringContent(""))).StatusCode);
        var page = await client.GetAsync("/Setup");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode); Assert.True(page.Headers.CacheControl!.NoStore);
        Token(await page.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/css/site.css")).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpcDbContext>();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync()); Assert.False(await DbInitializer.IsInitializedAsync(db));
    }

    [Fact] public async Task SetupCreatesRootAndAllowsLoginButCannotRepeat()
    {
        using var factory = new SetupFactory(); using var client = factory.Client();
        var token = Token(await client.GetStringAsync("/Setup"));
        var result = await client.PostAsync("/Setup", new FormUrlEncodedContent(Form(token)));
        Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
        Assert.Equal("/Account/Login", result.Headers.Location!.OriginalString);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SpcDbContext>();
            var user = await db.Users.SingleAsync();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            Assert.True(await users.CheckPasswordAsync(user, Password)); Assert.True(await users.IsInRoleAsync(user, "Root"));
            Assert.Equal(new[] { "Engineer", "Operator", "Root" }, await db.Roles.OrderBy(x => x.Name).Select(x => x.Name).ToArrayAsync());
            Assert.Equal(90, (await db.Settings.SingleAsync()).ValidityMinutes);
            var audit = await db.Audits.SingleAsync(x => x.Action == "Initialize");
            Assert.Equal(user.Id, audit.Actor); Assert.DoesNotContain(Password, audit.Details);
        }
        Assert.Equal("/Account/Login", (await client.GetAsync("/Setup")).Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync("/Setup", new FormUrlEncodedContent(Form(token)))).StatusCode);
        var loginPage = await client.GetStringAsync("/Account/Login");
        Assert.Contains("初始化成功", WebUtility.HtmlDecode(loginPage));
        var login = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["UserName"] = "firstadmin", ["Password"] = Password, ["__RequestVerificationToken"] = Token(loginPage) }));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
    }

    [Theory]
    [InlineData("UserName", "")]
    [InlineData("Password", "short")]
    [InlineData("Password", "alllowercasepassword")]
    [InlineData("ConfirmPassword", "different")]
    [InlineData("ValidityMinutes", "0")]
    [InlineData("ValidityMinutes", "525601")]
    [InlineData("ValidityMinutes", "")]
    [InlineData("ValidityMinutes", "invalid")]
    public async Task InvalidInputLeavesNoPartialInitializationAndCanRetry(string field, string value)
    {
        using var factory = new SetupFactory(); using var client = factory.Client();
        var form = Form(Token(await client.GetStringAsync("/Setup"))); form[field] = value;
        if (field == "Password") form["ConfirmPassword"] = value;
        var response = await client.PostAsync("/Setup", new FormUrlEncodedContent(form));
        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.BadRequest });
        var html = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain($"value=\"{Password}\"", html);
        Assert.Contains("validation-summary-errors", html);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SpcDbContext>();
            Assert.Empty(await db.Users.ToListAsync()); Assert.Empty(await db.UserRoles.ToListAsync());
            Assert.Empty(await db.Settings.ToListAsync()); Assert.Empty(await db.Audits.ToListAsync());
        }
        Assert.Equal(HttpStatusCode.Redirect, (await Initialize(client)).StatusCode);
    }

    [Fact] public async Task SetupRequiresAntiforgery()
    {
        using var factory = new SetupFactory(); using var client = factory.Client();
        var form = Form(""); form.Remove("__RequestVerificationToken");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/Setup", new FormUrlEncodedContent(form))).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.False(await DbInitializer.IsInitializedAsync(scope.ServiceProvider.GetRequiredService<SpcDbContext>()));
    }

    [Theory]
    [InlineData("192.0.2.10", "localhost")]
    [InlineData(null, "localhost")]
    [InlineData("127.0.0.1", "untrusted.example")]
    public async Task SetupRejectsRemoteOrUntrustedHost(string? remote, string host)
    {
        using var factory = new SetupFactory(remote); using var client = factory.Client(host);
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "127.0.0.1");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/Setup")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/Setup", new FormUrlEncodedContent(Form("")))).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/")).StatusCode);
    }

    [Theory]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("::1", "[::1]")]
    public async Task SetupAllowsLoopbackAddresses(string remote, string host)
    {
        using var factory = new SetupFactory(remote); using var client = factory.Client(host);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Setup")).StatusCode);
    }

    [Fact] public async Task ConcurrentSetupCreatesOnlyOneAdministrator()
    {
        using var factory = new SetupFactory(); using var client = factory.Client();
        var form = Form(Token(await client.GetStringAsync("/Setup")));
        var responses = await Task.WhenAll(client.PostAsync("/Setup", new FormUrlEncodedContent(form)), client.PostAsync("/Setup", new FormUrlEncodedContent(form)));
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Redirect);
        Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpcDbContext>();
        Assert.Equal(1, await db.Users.CountAsync()); Assert.Equal(1, await db.Settings.CountAsync());
        Assert.Equal(1, await db.Audits.CountAsync(x => x.Action == "Initialize"));
    }

    [Theory]
    [InlineData("user")]
    [InlineData("settings")]
    [InlineData("audit")]
    public async Task ExistingInitializationMarkersCloseSetup(string marker)
    {
        using var factory = new SetupFactory(); using var client = factory.Client();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpcDbContext>();
        if (marker == "user") db.Users.Add(new IdentityUser("existing"));
        if (marker == "settings") db.Settings.Add(new SpcSettings { ValidityMinutes = 60 });
        if (marker == "audit") scope.ServiceProvider.GetRequiredService<AuditService>().Add("existing", "Initialize", new { });
        await db.SaveChangesAsync();
        Assert.Equal("/Account/Login", (await client.GetAsync("/Setup")).Headers.Location!.OriginalString);
        var exception = await Assert.ThrowsAsync<BusinessException>(() => DbInitializer.InitializeAsync(scope.ServiceProvider, "otheradmin", Password, 90));
        Assert.Equal(409, exception.Status);
    }

    [Fact] public async Task InitializationRemainsClosedAfterRestart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spc-restart-{Guid.NewGuid():N}.db");
        try
        {
            using (var first = new SetupFactory(databasePath: path))
            using (var client = first.Client()) Assert.Equal(HttpStatusCode.Redirect, (await Initialize(client)).StatusCode);
            using var second = new SetupFactory(databasePath: path); using var restarted = second.Client();
            Assert.Equal("/Account/Login", (await restarted.GetAsync("/Setup")).Headers.Location!.OriginalString);
            Assert.Equal(HttpStatusCode.Conflict, (await restarted.PostAsync("/Setup", new FormUrlEncodedContent(Form("")))).StatusCode);
        }
        finally { SetupFactory.DeleteDatabase(path); }
    }

    [Fact] public async Task ExistingDatabaseWithoutMigrationHistoryStillRefusesStartup()
    {
        using var factory = new SetupFactory();
        await using (var connection = new SqliteConnection($"Data Source={factory.DatabasePath};Pooling=False"))
        {
            await connection.OpenAsync(); await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE ExistingData (Value TEXT); INSERT INTO ExistingData VALUES ('preserve');";
            await command.ExecuteNonQueryAsync();
        }
        var error = Assert.Throws<InvalidOperationException>(() => factory.Client());
        Assert.Contains("--migrate", error.Message);
        await using var verify = new SqliteConnection($"Data Source={factory.DatabasePath};Pooling=False");
        await verify.OpenAsync(); await using var query = verify.CreateCommand();
        query.CommandText = "SELECT Value FROM ExistingData;";
        Assert.Equal("preserve", await query.ExecuteScalarAsync());
        query.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'AspNetUsers';";
        Assert.Equal(0L, await query.ExecuteScalarAsync());
    }

    [Fact] public async Task CommandLineInitializationStillWorks()
    {
        using var factory = new SetupFactory(); using var client = factory.Client();
        await using var scope = factory.Services.CreateAsyncScope();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Bootstrap:UserName"] = "cliadmin", ["Bootstrap:Password"] = Password, ["Bootstrap:ValidityMinutes"] = "120" }).Build();
        await DbInitializer.RunAsync(scope.ServiceProvider, configuration, false);
        var db = scope.ServiceProvider.GetRequiredService<SpcDbContext>(); Assert.False(await DbInitializer.IsInitializedAsync(db));
        await DbInitializer.RunAsync(scope.ServiceProvider, configuration, true);
        Assert.Equal("cliadmin", (await db.Users.SingleAsync()).UserName);
        Assert.Equal(120, (await db.Settings.SingleAsync()).ValidityMinutes);
        var error = await Assert.ThrowsAsync<BusinessException>(() => DbInitializer.RunAsync(scope.ServiceProvider, configuration, true));
        Assert.Equal(409, error.Status);
    }
    [Fact] public async Task LegacyAdminRoleIsUpgradedToRoot()
    {
        using var factory = new SetupFactory(); using var client = factory.Client();
        await using var scope = factory.Services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var user = new IdentityUser("legacyadmin");
        DbInitializer.Check(await roles.CreateAsync(new IdentityRole("Admin")));
        DbInitializer.Check(await users.CreateAsync(user, Password));
        DbInitializer.Check(await users.AddToRoleAsync(user, "Admin"));

        await DbInitializer.EnsureRolesAsync(scope.ServiceProvider);

        Assert.True(await roles.RoleExistsAsync("Root"));
        Assert.True(await users.IsInRoleAsync(user, "Root"));
    }
}
