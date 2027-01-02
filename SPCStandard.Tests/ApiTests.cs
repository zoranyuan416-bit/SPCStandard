using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public class ApiFactory : WebApplicationFactory<Program>
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"spc-tests-{Guid.NewGuid():N}.db");
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<SpcDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<SpcDbContext>>();
            services.AddDbContext<SpcDbContext>(o => o.UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False"));
            using var db = new SpcDbContext(new DbContextOptionsBuilder<SpcDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);
            db.Database.Migrate();
        });
    }
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) foreach (var suffix in new[] { "", "-wal", "-shm" }) if (System.IO.File.Exists(path + suffix)) System.IO.File.Delete(path + suffix);
    }
}

public class ApiTests : IAsyncLifetime
{
    private readonly ApiFactory factory = new();
    private HttpClient client = null!;
    private const string Password = "Only_For_Tests!123";
    public async Task InitializeAsync()
    {
        client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        await using var scope = factory.Services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        foreach (var role in new[] { "Root", "Engineer", "Operator" })
        {
            if (!await roles.RoleExistsAsync(role)) Assert.True((await roles.CreateAsync(new IdentityRole(role))).Succeeded);
            var user = new IdentityUser(role.ToLowerInvariant());
            Assert.True((await users.CreateAsync(user, Password)).Succeeded); Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
        }
        var db = scope.ServiceProvider.GetRequiredService<SpcDbContext>();
        db.Settings.Add(new SpcSettings { ValidityMinutes = 60 });
        var customer = new Customer { Code = "C", Name = "Client" }; var site = new Site { Code = "S", Name = "Site", Customer = customer };
        db.Machines.Add(new Machine { Code = "M001", Name = "Machine", Site = site, TestNests = [new MachineTestNest { Name = "LeftA", Temperatures = [new TestNestTemperature { Temperature = 25 }] }] });
        var part = new StandardPart { Code = "STD-001", Name = "Part", SerialNumber = "SN-001", Batch = new StandardPartBatch { Code = "B", Name = "Batch" } };
        var item = new SpcTestItem { Code = "ITH", Name = "Current", Unit = "mA" };
        db.Parts.Add(part); db.TestItems.Add(item);
        await db.SaveChangesAsync();
        var rules = scope.ServiceProvider.GetRequiredService<RuleService>();
        await rules.SaveItemAsync(part.Id, item.Id, 1, 2, null, "engineer");
    }
    private static string Token(string html)
    {
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, "页面缺少防伪令牌"); return WebUtility.HtmlDecode(match.Groups[1].Value);
    }
    private async Task Login(string user)
    {
        var page = await client.GetStringAsync("/Account/Login");
        var response = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string> { ["UserName"] = user, ["Password"] = Password, ["__RequestVerificationToken"] = Token(page) }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }
    [Fact] public async Task AnonymousApiAndRawAreProtected()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/machines/1/spc-status")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/spc/tests/1/raw")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/spc/product-day?date=2025-12-01&timeZoneId=UTC")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/spc/product-day/report?date=2025-12-01&timeZoneId=UTC")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/spc/process-capability?year=2025&month=12&timeZoneId=UTC")).StatusCode);
    }

    [Fact]
    public async Task ProcessCapabilityUsesCookieAuthFiltersAndReturnsNullableMetrics()
    {
        await Login("operator");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", Token(await client.GetStringAsync("/Upload")));
        foreach (var (requestId, value) in new[] { ("cap-api-1", 1.25m), ("cap-api-2", 1.5m), ("cap-api-3", 1.75m) })
        {
            var upload = await client.PostAsJsonAsync("/api/spc/tests", new
            {
                machineName = "Machine", requestId, testedAt = "2025-12-01T00:00:00+08:00",
                standardParts = new[] { new { partName = "Part", testNest = "LeftA", results = new[] { new { itemName = "Current", value } } } }
            });
            Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        }

        var response = await client.GetAsync("/api/spc/process-capability?year=2025&month=12&productName=Part&tester=Machine&timeZoneId=China%20Standard%20Time&parameter=Current&temperature=25");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var query = json.GetProperty("query");
        Assert.Equal("China Standard Time", query.GetProperty("timeZoneId").GetString());
        Assert.Equal("2025-11-30T16:00:00Z", query.GetProperty("fromUtc").GetString());
        var card = Assert.Single(json.GetProperty("cards").EnumerateArray());
        Assert.Equal(3, card.GetProperty("n").GetInt32());
        Assert.Equal(3, card.GetProperty("validCount").GetInt32());
        Assert.Equal("MovingRange", card.GetProperty("sigmaMethod").GetString());
        Assert.Equal(1m, card.GetProperty("lsl").GetDecimal());
        Assert.Equal(2m, card.GetProperty("usl").GetDecimal());
        Assert.True(card.GetProperty("cp").GetDecimal() > 0);
        Assert.Equal(1m, card.GetProperty("passRatio").GetDecimal());
    }

    [Fact]
    public async Task ProcessCapabilityPageRendersStandaloneControls()
    {
        await Login("operator");
        var html = await client.GetStringAsync("/ProcessCapability");
        Assert.Contains("id=\"capability-board\"", html);
        Assert.Contains("process-capability.js", html);
        Assert.Contains("name=\"temperature\"", html);
        Assert.Contains("name=\"parameter\"", html);
    }

    [Fact]
    public async Task ProductDayChartUsesCookieAuthAndReturnsStableSnapshotContract()
    {
        await Login("operator");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", Token(await client.GetStringAsync("/Upload")));
        var body = new
        {
            machineName = "Machine",
            requestId = "product-day-api",
            testedAt = "2025-12-01T00:00:00+08:00",
            standardParts = new[] { new { partName = "Part", testNest = "LeftA", results = new[] { new { itemName = "Current", value = 1.5m } } } }
        };
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/spc/tests", body)).StatusCode);
        var response = await client.GetAsync("/api/spc/product-day?date=2025-12-01&productSn=SN-001&productName=Part&tester=Machine&timeZoneId=China%20Standard%20Time&pageSize=10");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("2025-12-01", json.GetProperty("date").GetString());
        var group = Assert.Single(json.GetProperty("groups").EnumerateArray());
        var point = Assert.Single(group.GetProperty("points").EnumerateArray());
        Assert.Equal("TestedAt", point.GetProperty("timeSource").GetString());
        Assert.Equal("Present", point.GetProperty("serialNumberStatus").GetString());
        Assert.Equal(1.5m, point.GetProperty("value").GetDecimal());
        Assert.Equal("SN-001", json.GetProperty("productSerialNumber").GetString());
        Assert.Equal("Part", json.GetProperty("productName").GetString());
        var line = group.GetProperty("controlLine");
        Assert.Equal("Ready", line.GetProperty("status").GetString());
        Assert.Equal("RuleItem", line.GetProperty("source").GetString());
        Assert.Equal(2m, line.GetProperty("ucl").GetDecimal());
        Assert.Equal(1m, line.GetProperty("lcl").GetDecimal());
        Assert.True(line.GetProperty("upper2Sigma").GetDecimal() > line.GetProperty("upper1Sigma").GetDecimal());
        Assert.True(line.GetProperty("lower2Sigma").GetDecimal() < line.GetProperty("lower1Sigma").GetDecimal());
        Assert.Equal("NotEnoughData", group.GetProperty("rules").GetProperty("overallStatus").GetString());

        const string route = "/api/spc/product-day?";
        const string day = "date=2025-12-01&machine=Machine&siteTimeZone=China%20Standard%20Time";
        var legacy = await client.GetFromJsonAsync<System.Text.Json.JsonElement>($"{route}{day}&sn=SN-001");
        var legacyPoint = Assert.Single(Assert.Single(legacy.GetProperty("groups").EnumerateArray()).GetProperty("points").EnumerateArray());
        Assert.Equal(point.GetProperty("resultId").GetInt64(), legacyPoint.GetProperty("resultId").GetInt64());
        var excluded = await client.GetFromJsonAsync<System.Text.Json.JsonElement>($"{route}{day}&sn=wrong");
        Assert.Empty(excluded.GetProperty("groups").EnumerateArray());

        var month = await client.GetFromJsonAsync<System.Text.Json.JsonElement>(
            $"{route}year=2025&month=12&sn=SN-001&tester=Machine&timeZoneId=China%20Standard%20Time");
        Assert.Equal(2025, month.GetProperty("year").GetInt32());
        Assert.Equal(12, month.GetProperty("month").GetInt32());
        Assert.Equal("China Standard Time", month.GetProperty("timeZoneId").GetString());
        Assert.Equal("2025-11-30T16:00:00Z", month.GetProperty("fromUtc").GetString());
        Assert.Equal("2025-12-31T16:00:00Z", month.GetProperty("toUtcExclusive").GetString());
        var monthGroup = Assert.Single(month.GetProperty("groups").EnumerateArray());
        Assert.Equal(point.GetRawText(), Assert.Single(monthGroup.GetProperty("points").EnumerateArray()).GetRawText());
        Assert.Equal("NotEnoughData", monthGroup.GetProperty("rules").GetProperty("status").GetString());
        Assert.Equal("NotEnoughData", monthGroup.GetProperty("rules").GetProperty("overallStatus").GetString());
        Assert.Equal("Calculated", monthGroup.GetProperty("rules").GetProperty("pts").GetString());
        var pts = monthGroup.GetProperty("pts");
        Assert.Equal(1, pts.GetProperty("sequence").GetInt32());
        Assert.Equal(point.GetProperty("resultId").GetInt64(), pts.GetProperty("resultId").GetInt64());
        Assert.Equal("2025-12-01", pts.GetProperty("localDate").GetString());

        var report = await client.GetFromJsonAsync<System.Text.Json.JsonElement>(
            "/api/spc/product-day/report?date=2025-12-01&productSn=SN-001&productName=Part&tester=Machine&timeZoneId=China%20Standard%20Time");
        Assert.Equal("product-day-report.v1", report.GetProperty("schemaVersion").GetString());
        var reportQuery = report.GetProperty("query");
        Assert.Equal("China Standard Time", reportQuery.GetProperty("requestTimeZone").GetString());
        Assert.Equal("2025-11-30T16:00:00Z", reportQuery.GetProperty("fromUtc").GetString());
        Assert.Equal("2025-12-01", reportQuery.GetProperty("filters").GetProperty("date").GetString());
        var reportSummary = report.GetProperty("summary");
        Assert.Equal(1, reportSummary.GetProperty("totalPoints").GetInt32());
        Assert.Equal(1, reportSummary.GetProperty("visiblePoints").GetInt32());
        var reportCard = Assert.Single(report.GetProperty("cards").EnumerateArray());
        Assert.Equal("Part", reportCard.GetProperty("key").GetProperty("product").GetString());
        Assert.Equal("Current", reportCard.GetProperty("key").GetProperty("parameter").GetString());
        Assert.Equal(1.0m, reportCard.GetProperty("specification").GetProperty("lower").GetDecimal());
        Assert.Equal(1.0m, reportCard.GetProperty("controlLine").GetProperty("lcl").GetDecimal());
        Assert.Equal("NotEnoughData", reportCard.GetProperty("rules").GetProperty("overallStatus").GetString());

        using var apiKeyClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        apiKeyClient.DefaultRequestHeaders.Add(ApiKeyAuthentication.HeaderName, "SPCStandard-Test-Key-ChangeMe");
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await apiKeyClient.GetAsync("/api/spc/product-day/report?date=2025-12-01&timeZoneId=UTC")).StatusCode);
    }

    [Fact]
    public async Task ProductDayCsvUsesCookieAuthBomAndAuditsWithoutAllowingApiKey()
    {
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/reports/product-day.csv?date=2025-12-01&timeZone=UTC")).StatusCode);

        using var apiClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        apiClient.DefaultRequestHeaders.Add(ApiKeyAuthentication.HeaderName, "SPCStandard-Test-Key-ChangeMe");
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await apiClient.GetAsync("/api/reports/product-day.csv?date=2025-12-01&timeZone=UTC")).StatusCode);

        await Login("operator");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", Token(await client.GetStringAsync("/Upload")));
        var upload = new
        {
            machineName = "Machine",
            requestId = "product-day-csv",
            testedAt = "2025-12-01T00:00:00+08:00",
            standardParts = new[]
            {
                new { partName = "Part", testNest = "LeftA", results = new[] { new { itemName = "Current", value = 1.5m } } }
            }
        };
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/spc/tests", upload)).StatusCode);

        var response = await client.GetAsync(
            "/api/reports/product-day.csv?date=2025-12-01&productSn=SN-001&productName=Part&tester=Machine&timeZoneId=China%20Standard%20Time");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("product-day-2025-12-01-", response.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 3);
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);
        var csv = Encoding.UTF8.GetString(bytes);
        Assert.Contains("TotalPoints,ExportedPoints,Truncated", csv);
        Assert.Contains("SN-001", csv);
        Assert.Contains(",1.5,Present,", csv);
        Assert.Contains("TestedAtUtc", csv);

        await using var scope = factory.Services.CreateAsyncScope();
        var actions = await scope.ServiceProvider.GetRequiredService<SpcDbContext>().Audits
            .Where(x => x.Action.StartsWith("Export"))
            .OrderBy(x => x.Id).Select(x => x.Action).ToListAsync();
        Assert.Equal(new[] { "ExportStarted", "ExportCompleted" }, actions);
    }

    [Fact]
    public async Task ProductDayChartPageListsDistinctHistoricalSnapshotCandidates()
    {
        await Login("operator");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SpcDbContext>();
            var machine = await db.Machines.Include(x => x.Site).Include(x => x.TestNests).SingleAsync();
            var part = await db.Parts.SingleAsync();
            var item = await db.TestItems.SingleAsync();
            var nest = machine.TestNests.Single();
            db.Tests.Add(new SpcTest
            {
                MachineId = machine.Id,
                MachineCode = machine.Code,
                MachineName = machine.Name,
                SiteTimeZoneId = machine.Site.TimeZoneId,
                Actor = "page-test",
                RequestId = "historical-candidate",
                PayloadHash = "historical-candidate-hash",
                Source = "page-test",
                ReceiptOrder = 1,
                ReceivedAt = new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc),
                TestedAt = new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc),
                ValidityMinutes = 60,
                ExpireAt = new DateTime(2025, 12, 1, 1, 0, 0, DateTimeKind.Utc),
                Result = SpcStatus.Pass,
                Parts = [new SpcStandardPartTest
                {
                    TestNestId = nest.Id,
                    TestNestName = nest.Name,
                    Temperature = 25,
                    StandardPartId = part.Id,
                    PartCode = part.Code,
                    PartName = "HistoricalOnly",
                    SerialNumberSnapshot = "SN-HISTORICAL",
                    SerialNumberStatus = ProductSerialNumberStatus.Present,
                    Result = SpcStatus.Pass,
                    Results = [new SpcTestResult
                    {
                        ItemCode = item.Code,
                        ItemName = item.Name,
                        Unit = item.Unit,
                        Actual = 1.5m,
                        Target = 1.5m,
                        Lower = 1,
                        Upper = 2,
                        Result = SpcStatus.Pass,
                        Message = "page-test"
                    }]
                }]
            });
            await db.SaveChangesAsync();
        }

        var html = await client.GetStringAsync("/ProductDayChart");
        Assert.Contains("id=\"pd-product\"", html);
        Assert.Contains("id=\"pd-product-input\"", html);
        Assert.Contains("value=\"HistoricalOnly\"", html);
        Assert.Contains("value=\"HistoricalOnly\">HistoricalOnly", html);
    }

    [Fact]
    public async Task ProductDayChartRejectsMalformedAndUnrepresentableDatesAsBadRequest()
    {
        await Login("operator");
        var maxDate = await client.GetAsync("/api/spc/product-day?date=9999-12-31&timeZoneId=UTC");
        var malformed = await client.GetAsync("/api/spc/product-day?date=not-a-date&timeZoneId=UTC");

        Assert.Equal(HttpStatusCode.BadRequest, maxDate.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.DoesNotContain("服务处理失败", await maxDate.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("year=2026")]
    [InlineData("month=1")]
    [InlineData("year=2026&month=0")]
    [InlineData("year=2026&month=13")]
    [InlineData("year=0&month=1")]
    [InlineData("year=10000&month=1")]
    [InlineData("year=invalid&month=1")]
    [InlineData("year=9999&month=12")]
    [InlineData("year=1&month=1&timeZoneId=China%20Standard%20Time")]
    [InlineData("date=2026-01-01&year=2026&month=1")]
    public async Task ProductDayChartRejectsInvalidCalendarMonth(string parameters)
    {
        await Login("operator");
        var response = await client.GetAsync($"/api/spc/product-day?tester=Machine&{parameters}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
    [Fact] public async Task OperatorCannotManageUsersOrWriteRules()
    {
        await Login("operator");
        var users = await client.GetAsync("/Users"); Assert.Equal(HttpStatusCode.Redirect, users.StatusCode);
        var token = Token(await client.GetStringAsync("/Upload"));
        var response = await client.PostAsync("/Rules?handler=Settings", new FormUrlEncodedContent(new Dictionary<string, string> { ["minutes"] = "120", ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("Denied", response.Headers.Location!.ToString());
    }
    [Fact] public async Task JsonWriteRequiresAntiforgeryAndReturnsValidationProblem()
    {
        await Login("operator");
        var body = new { machineName = "Machine", requestId = "test", standardParts = Array.Empty<object>() };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/spc/tests", body)).StatusCode);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", Token(await client.GetStringAsync("/Upload")));
        var response = await client.PostAsJsonAsync("/api/spc/tests", body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); Assert.Contains("problem+json", response.Content.Headers.ContentType!.MediaType);
    }
    [Fact] public async Task AllPagesRenderForRoot()
    {
        await Login("root");
        foreach (var path in new[] { "/", "/Assets", "/Rules", "/Upload", "/History", "/Users", "/Audit", "/XmlCollection" })
        { var response = await client.GetAsync(path); Assert.Equal(HttpStatusCode.OK, response.StatusCode); }
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Upload?handler=Template")).StatusCode);
    }
    [Fact] public async Task AuthenticatedJsonCreatesHistoryAndRawWithIdempotency()
    {
        await Login("operator");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", Token(await client.GetStringAsync("/Upload")));
        var body = new { machineName = "Machine", requestId = "positive", testedAt = "2025-12-01T00:00:00+08:00", standardParts = new[] { new { partName = "Part", testNest = "LeftA", results = new[] { new { itemName = "Current", value = 1.5m } } } } };
        var response = await client.PostAsJsonAsync("/api/spc/tests", body); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("Pass", json.GetProperty("result").GetString());
        Assert.Equal("Machine", json.GetProperty("machineName").GetString()); Assert.False(json.TryGetProperty("machineCode", out _));
        Assert.Equal("Part", json.GetProperty("parts")[0].GetProperty("partName").GetString());
        Assert.False(json.GetProperty("parts")[0].TryGetProperty("ruleVersionId", out _));
        Assert.Equal("Current", json.GetProperty("parts")[0].GetProperty("items")[0].GetProperty("name").GetString());
        var id = json.GetProperty("id").GetInt64();
        Assert.EndsWith("Z", json.GetProperty("receivedAt").GetString());
        var replay = await client.PostAsJsonAsync("/api/spc/tests", body);
        Assert.Equal(id, (await replay.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("id").GetInt64());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/Test?id={id}")).StatusCode);
        Assert.Contains("positive", await client.GetStringAsync($"/api/spc/tests/{id}/raw"));
    }
    [Fact] public async Task BrowserFileUploadCreatesResultAndSanitizesFilename()
    {
        await Login("operator");
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(Token(await client.GetStringAsync("/Upload"))), "__RequestVerificationToken");
        form.Add(new StringContent("Machine"), "MachineName"); form.Add(new StringContent("browser"), "RequestId"); form.Add(new StringContent("LeftA"), "TestNest");
        form.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("MachineName,PartName,Current\nMachine,Part,1.5")), "DataFile", "../../capture.csv");
        var response = await client.PostAsync("/Upload", form); Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var detail = await client.GetStringAsync(response.Headers.Location); Assert.Contains("Pass", detail);
        var raw = await client.GetAsync("/api/spc/tests/1/raw"); Assert.Equal("capture.csv", raw.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
    }
    [Fact] public async Task InvalidTimestampAndMissingLimitsAreRejected()
    {
        await Login("root");
        var token = Token(await client.GetStringAsync("/Upload")); client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);
        var body = new { machineName = "Machine", requestId = "badtime", testedAt = "2026-01-01T08:00:00", standardParts = Array.Empty<object>() };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/spc/tests", body)).StatusCode);
        var response = await client.PostAsync("/Rules?handler=Item", new FormUrlEncodedContent(new Dictionary<string, string> { ["PartId"] = "1", ["itemId"] = "1", ["__RequestVerificationToken"] = token }));
        Assert.Contains("上下限", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }
    [Fact] public async Task AssetsPageCreatesByNameAndDoesNotShowLegacyCodes()
    {
        await Login("engineer");
        var html = await client.GetStringAsync("/Assets");
        Assert.DoesNotContain("name=\"code\"", html); Assert.DoesNotContain("M001", html); Assert.DoesNotContain("STD-001", html);
        var response = await client.PostAsync("/Assets", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["kind"] = "Machine", ["name"] = "新机台", ["temperatures"] = "25", ["__RequestVerificationToken"] = Token(html) }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<SpcDbContext>().Machines.AnyAsync(x => x.Name == "新机台"));
    }

    [Fact] public async Task StatusCanBeQueriedByNameAndDoesNotReturnCode()
    {
        await Login("operator");
        var response = await client.GetAsync("/api/machines/by-name/spc-status?name=Machine");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("Machine", json.GetProperty("name").GetString()); Assert.False(json.TryGetProperty("code", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/machines/by-name/spc-status?name=M001")).StatusCode);
    }

    [Fact] public async Task StatusCanBeQueriedByNameWithApiKey()
    {
        using var apiClient = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        apiClient.DefaultRequestHeaders.Add(ApiKeyAuthentication.HeaderName, "SPCStandard-Test-Key-ChangeMe");
        var response = await apiClient.GetAsync("/api/machines/by-name/spc-status?name=Machine");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("Machine", json.GetProperty("name").GetString()); Assert.False(json.TryGetProperty("code", out _));
    }

    [Fact] public async Task JsonRejectsLegacyCodeFields()
    {
        await Login("operator"); client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", Token(await client.GetStringAsync("/Upload")));
        var old = new { machineCode = "M001", requestId = "legacy", standardParts = new[] { new { partNumber = "STD-001", results = new[] { new { itemCode = "ITH", value = 1.5m } } } } };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/spc/tests", old)).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope(); Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<SpcDbContext>().Tests.CountAsync());
    }

    [Theory]
    [InlineData("/Assets?handler=Item")]
    [InlineData("/Rules?handler=Remove")]
    public async Task OperatorCannotRemoveMonitoringItems(string path)
    {
        await Login("operator");
        var token = Token(await client.GetStringAsync("/Upload"));
        var response = await client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>
        { ["id"] = "1", ["active"] = "false", ["PartId"] = "1", ["itemId"] = "1", ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode); Assert.Contains("Denied", response.Headers.Location!.ToString());
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<SpcDbContext>();
        Assert.True((await db.TestItems.FindAsync(1))!.IsActive); Assert.Equal(1, await db.RuleItems.CountAsync());
    }

    [Fact] public async Task EngineerCanGloballyRemoveWithAntiforgeryAndSeeNoMonitoringItems()
    {
        await Login("engineer");
        var fields = new Dictionary<string, string> { ["id"] = "1", ["active"] = "false" };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/Assets?handler=Item", new FormUrlEncodedContent(fields))).StatusCode);
        fields["__RequestVerificationToken"] = Token(await client.GetStringAsync("/Assets"));
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/Assets?handler=Item", new FormUrlEncodedContent(fields))).StatusCode);
        Assert.Contains("监控暂停", WebUtility.HtmlDecode(await client.GetStringAsync("/Rules?PartId=1")));
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<SpcDbContext>();
        Assert.False((await db.TestItems.FindAsync(1))!.IsActive); Assert.Equal(0, await db.RuleItems.CountAsync());
    }

    [Fact] public async Task NameBasedMultipartApiAcceptsChineseNames()
    {
        await Login("operator");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var assets = scope.ServiceProvider.GetRequiredService<AssetService>();
            await assets.EditAsync("Machine:1", "中文机台", "", "engineer");
            await assets.EditAsync("Part:1", "中文标准件", "", "engineer");
            await assets.EditAsync("Item:1", "中文项目", "mA", "engineer");
        }
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(Token(await client.GetStringAsync("/Upload"))), "__RequestVerificationToken");
        form.Add(new StringContent("中文机台"), "machineName"); form.Add(new StringContent("multipart-names"), "requestId"); form.Add(new StringContent("LeftA"), "testNest");
        form.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("MachineName,PartName,ItemName,Value\n中文机台,中文标准件,中文项目,1.5")), "file", "names.csv");
        var response = await client.PostAsync("/api/spc/tests/upload", form); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("中文机台", json.GetProperty("machineName").GetString()); Assert.Equal("Pass", json.GetProperty("result").GetString());
    }

    [Fact] public async Task RulesPageSavesImmediatelyAndKeepsSelectedPart()
    {
        await Login("engineer");
        var html = await client.GetStringAsync("/Rules?PartId=1");
        var decoded = WebUtility.HtmlDecode(html);
        Assert.DoesNotContain("草稿", decoded); Assert.DoesNotContain("发布", decoded); Assert.DoesNotContain("版本", decoded);
        var fields = new Dictionary<string, string> { ["PartId"] = "1", ["itemId"] = "1", ["lower"] = "3", ["upper"] = "4", ["target"] = "3.5" };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/Rules?handler=Item", new FormUrlEncodedContent(fields))).StatusCode);
        fields["__RequestVerificationToken"] = Token(html);
        var response = await client.PostAsync("/Rules?handler=Item", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode); Assert.Contains("PartId=1", response.Headers.Location!.OriginalString);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", fields["__RequestVerificationToken"]);
        var input = new { machineName = "Machine", requestId = "immediate", standardParts = new[] { new { partName = "Part", testNest = "LeftA", results = new[] { new { itemName = "Current", value = 3.5m } } } } };
        var test = await client.PostAsJsonAsync("/api/spc/tests", input);
        Assert.Equal(HttpStatusCode.OK, test.StatusCode);
        Assert.Equal("Pass", (await test.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("result").GetString());
        var removed = await client.PostAsync("/Rules?handler=Remove", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope(); Assert.Empty(await scope.ServiceProvider.GetRequiredService<SpcDbContext>().RuleItems.ToListAsync());
    }
    [Fact] public async Task EngineerConfiguresTemperaturesAndJsonReportsPartialProgress()
    {
        await Login("engineer");
        var token = Token(await client.GetStringAsync("/Assets"));
        var fields = new Dictionary<string, string> { ["machineId"] = "1", ["nestId"] = "1", ["name"] = "LeftA", ["enabled"] = "true", ["added"] = "25,50" };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/Assets?handler=TestNest", new FormUrlEncodedContent(fields))).StatusCode);
        fields["__RequestVerificationToken"] = token;
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/Assets?handler=TestNest", new FormUrlEncodedContent(fields))).StatusCode);
        var rule = new Dictionary<string, string> { ["PartId"] = "1", ["Temperature"] = "50", ["itemId"] = "1", ["lower"] = "1", ["upper"] = "2", ["__RequestVerificationToken"] = token };
        var save = await client.PostAsync("/Rules?handler=Item", new FormUrlEncodedContent(rule));
        Assert.Equal(HttpStatusCode.Redirect, save.StatusCode); Assert.Contains("Temperature=50", save.Headers.Location!.OriginalString);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);
        foreach (var temperature in new[] { 25, 50 })
        {
            var upload = await client.PostAsJsonAsync("/api/spc/tests", new { machineName = "Machine", requestId = $"temp-{temperature}", standardParts = new[] { new { partName = "Part", testNest = "LeftA", temperature, results = new[] { new { itemName = "Current", value = 1.5m } } } } });
            Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
            var detail = await upload.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            Assert.Equal(temperature, detail.GetProperty("parts")[0].GetProperty("temperature").GetDecimal());
            var states = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/machines/spc-status");
            Assert.Equal(temperature == 25 ? "NotTested" : "Pass", states[0].GetProperty("status").GetString());
            Assert.Equal(2, states[0].GetProperty("temperatures").GetArrayLength());
        }
    }
    [Fact] public async Task OperatorCannotChangeRequiredTemperatures()
    {
        await Login("operator");
        var fields = new Dictionary<string, string> { ["id"] = "1", ["temperatures"] = "50", ["__RequestVerificationToken"] = Token(await client.GetStringAsync("/Upload")) };
        var response = await client.PostAsync("/Assets?handler=Temperatures", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode); Assert.Contains("Denied", response.Headers.Location!.OriginalString);
    }
    [Fact] public async Task CreateAndEditMachineWithNumericTemperaturesUsesAntiforgeryAndDropdowns()
    {
        await Login("engineer");
        var token = Token(await client.GetStringAsync("/Assets"));
        var fields = new Dictionary<string, string> { ["kind"] = "Machine", ["name"] = "NumericMachine", ["parentId"] = "1", ["detail"] = "Line", ["temperatures"] = "25,50,70,85" };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/Assets", new FormUrlEncodedContent(fields))).StatusCode);
        fields["__RequestVerificationToken"] = token;
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/Assets", new FormUrlEncodedContent(fields))).StatusCode);
        var rulePage = WebUtility.HtmlDecode(await client.GetStringAsync("/Rules?PartId=1&Temperature=85"));
        Assert.Contains("name=\"Temperature\"", rulePage); Assert.Contains("85", rulePage); Assert.DoesNotContain("ConditionName",rulePage);
        var rule = new Dictionary<string, string> { ["PartId"] = "1", ["Temperature"] = "85", ["itemId"] = "1", ["lower"] = "1", ["upper"] = "2", ["__RequestVerificationToken"] = token };
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/Rules?handler=Item", new FormUrlEncodedContent(rule))).StatusCode);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);
        var upload = await client.PostAsJsonAsync("/api/spc/tests", new { machineName = "NumericMachine", requestId = "numeric-json", standardParts = new[] { new { partName = "Part", testNest = "LeftA", temperature = 85, results = new[] { new { itemName = "Current", value = 1.5m } } } } });
        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        Assert.Equal(85, (await upload.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("parts")[0].GetProperty("temperature").GetDecimal());
        var edit = new Dictionary<string, string> { ["id"] = "2", ["name"] = "NumericMachine", ["siteId"] = "1", ["line"] = "Updated", ["active"] = "true", ["__RequestVerificationToken"] = token };
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/Assets?handler=EditMachine", new FormUrlEncodedContent(edit))).StatusCode);
        var state = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/machines/2/spc-status");
        Assert.Equal("NotTested", state.GetProperty("status").GetString());
        Assert.Equal(16, state.GetProperty("temperatures").GetArrayLength());
    }
    [Fact] public async Task OperatorCannotEditMachineConditions()
    {
        await Login("operator");
        var fields = new Dictionary<string, string> { ["id"] = "1", ["name"] = "Machine", ["siteId"] = "1", ["active"] = "true", ["__RequestVerificationToken"] = Token(await client.GetStringAsync("/Upload")) };
        var response = await client.PostAsync("/Assets?handler=EditMachine", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode); Assert.Contains("Denied", response.Headers.Location!.OriginalString);
    }
    [Fact] public async Task XmlCollectionSettingsRequireEngineerAndAntiforgery()
    {
        await Login("operator");
        var denied = await client.GetAsync("/XmlCollection");
        Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode); Assert.Contains("Denied", denied.Headers.Location!.OriginalString);
        await Login("engineer");
        var fields = new Dictionary<string, string> { ["DirectoryPath"] = @"\\server\share\spc", ["IsEnabled"] = "false" };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/XmlCollection", new FormUrlEncodedContent(fields))).StatusCode);
        fields["__RequestVerificationToken"] = Token(await client.GetStringAsync("/XmlCollection"));
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/XmlCollection", new FormUrlEncodedContent(fields))).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var saved = await scope.ServiceProvider.GetRequiredService<SpcDbContext>().XmlCollectionSettings.SingleAsync();
        Assert.Equal(@"\\server\share\spc", saved.DirectoryPath); Assert.False(saved.IsEnabled);
    }
    public Task DisposeAsync() { client.Dispose(); factory.Dispose(); return Task.CompletedTask; }
}
