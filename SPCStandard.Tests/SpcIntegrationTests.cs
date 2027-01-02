using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SPCStandard.Data;
using SPCStandard.Contracts;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public sealed class TestClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

public partial class SpcIntegrationTests : IAsyncLifetime
{
    private readonly SqliteConnection connection = new("Data Source=:memory:;Foreign Keys=True");
    private ServiceProvider provider = null!;
    private readonly TestClock clock = new();
    public async Task InitializeAsync()
    {
        await connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddDbContext<SpcDbContext>(o => o.UseSqlite(connection));
        services.AddSingleton<TimeProvider>(clock); services.AddSingleton<WriteCoordinator>();
        services.AddScoped<AuditService>(); services.AddScoped<AssetService>(); services.AddScoped<RuleService>();
        services.AddScoped<SpcEvaluationService>(); services.AddScoped<SpcTestService>(); services.AddScoped<MachineSpcService>();
        services.AddScoped<XmlImportService>(); services.AddScoped<XmlCollectionService>();
        services.AddScoped<ProductDayChartQuery>();
        services.AddScoped<ProcessCapabilityService>();
        services.AddLogging(); services.AddScoped<ProductDayReportSnapshotService>(); services.AddScoped<ReportExportService>();
        services.AddScoped<IProductDayChartBaselineProvider, NotConfiguredProductDayChartBaselineProvider>();
        services.AddScoped<IProductDayChartRuleService, ProductDayChartRuleService>();
        provider = services.BuildServiceProvider();
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>(); await db.Database.MigrateAsync();
            var customer = new Customer { Code = "C", Name = "测试客户" };
            var site = new Site { Code = "S", Name = "测试现场", Customer = customer };
            var batch = new StandardPartBatch { Code = "B", Name = "测试批次" };
            db.Machines.AddRange(new Machine { Code = "M001", Name = "机台1", Site = site }, new Machine { Code = "M002", Name = "机台2", Site = site });
            foreach (var machine in db.ChangeTracker.Entries<Machine>().Select(x => x.Entity).ToArray()) machine.TestNests.Add(new MachineTestNest { Name = "LeftA", Temperatures = [new TestNestTemperature { Temperature = 25 }] });
            db.Parts.AddRange(new StandardPart { Code = "STD-001", Name = "件1", SerialNumber = "SN-001", Batch = batch }, new StandardPart { Code = "STD-002", Name = "件2", Batch = batch });
            db.TestItems.Add(new SpcTestItem { Code = "ITH", Name = "阈值电流", Unit = "mA" });
            db.Settings.Add(new SpcSettings { ValidityMinutes = 60 }); await db.SaveChangesAsync();
            var rules = sp.GetRequiredService<RuleService>();
            foreach (var p in await db.Parts.ToListAsync())
            {
                await rules.SaveItemAsync(p.Id, 1, p.Code == "STD-001" ? 1 : 3, p.Code == "STD-001" ? 2 : 4, null, "engineer");
            }
            return true;
        });
    }
    private async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = provider.CreateAsyncScope(); return await action(scope.ServiceProvider);
    }
    private static TestInput Input(string key, decimal? value = 1.5m, string machine = "机台1") => new(machine, key, [new("件1", [new("阈值电流", value)])]);
    private Task<SpcTest> Submit(TestInput input, SubmissionReceipt? receipt = null) => InScope(sp => sp.GetRequiredService<SpcTestService>().SubmitAsync(input with { StandardParts = input.StandardParts.Select(p => p with { TestNest = string.IsNullOrEmpty(p.TestNest) ? "LeftA" : p.TestNest }).ToList() }, "operator", Encoding.UTF8.GetBytes("test input"), "test.json", "JSON", receipt: receipt));
    private Task<MachineStatusView> State(string name = "机台1") => InScope(async sp => (await sp.GetRequiredService<MachineSpcService>().GetAsync()).Single(x => x.Name == name));
    [Fact] public async Task OnePartPassesWithoutTestingWholeBatch()
    {
        var test = await Submit(Input("one")); Assert.Equal(SpcStatus.Pass, test.Result); Assert.Single(test.Parts);
        Assert.Equal(SpcStatus.Pass, (await State()).Status); Assert.Equal(SpcStatus.NotTested, (await State("机台2")).Status);
    }
    [Fact] public async Task AnyCompletePartPasses()
    {
        var test = await Submit(new TestInput("机台1", "multi", [new("件1", [new("阈值电流", 9)]), new("件2", [new("阈值电流", 3.5m)])]));
        Assert.Equal(SpcStatus.Pass, test.Result); Assert.Equal(SpcStatus.Fail, test.Parts.Single(x => x.PartName == "件1").Result);
    }
    [Fact] public async Task ARecentPassMasksFailuresUntilTheWindowExpires()
    {
        var first = await Submit(Input("first"));
        clock.Now = clock.Now.AddMinutes(3);
        var failure = await Submit(Input("fail", 9));
        Assert.Equal(SpcStatus.Fail, failure.Result);
        var state = await State();
        Assert.Equal(SpcStatus.Pass, state.Status);
        Assert.Equal(first.ExpireAt, state.ExpireAt);
        Assert.Equal(failure.Id, state.LastTestId);
        Assert.Equal(failure.ReceivedAt.AddMinutes(7), Assert.Single(state.Temperatures).ExpireAt);
        clock.Now = clock.Now.AddMinutes(7);
        Assert.Equal(SpcStatus.Fail, (await State()).Status);
        clock.Now = clock.Now.AddMinutes(3);
        Assert.Equal(SpcStatus.Expired, (await State()).Status);
    }
    [Fact] public async Task ChangingWindowAffectsCurrentTemperatureWithoutRenewingMachine()
    {
        var first = await Submit(Input("first"));
        clock.Now = clock.Now.AddMinutes(11);
        Assert.Equal(SpcStatus.Expired, (await State()).Status);
        await InScope(async sp => { await sp.GetRequiredService<RuleService>().SetPassWindowAsync(15, "engineer"); return true; });
        var state = await State();
        Assert.Equal(SpcStatus.Pass, Assert.Single(state.Temperatures).Status);
        Assert.Equal(first.ExpireAt, state.ExpireAt);
    }
    [Fact] public async Task ExpiryUsesReceiptNotEquipmentTimeAndBoundaryIsExpired()
    {
        var test = await Submit(Input("oldtime") with { TestedAt = clock.Now.AddDays(-10) });
        Assert.Equal(clock.Now.UtcDateTime.AddHours(1), test.ExpireAt);
        clock.Now = clock.Now.AddHours(1); Assert.Equal(SpcStatus.Expired, (await State()).Status);
    }
    [Fact] public async Task ParsingDelayDoesNotExtendExpiry()
    {
        var receipt = provider.GetRequiredService<WriteCoordinator>().Capture(clock);
        clock.Now = clock.Now.AddHours(2);
        var test = await Submit(Input("delayed"), receipt);
        Assert.Equal(receipt.ReceivedAt.AddHours(1), test.ExpireAt); Assert.Equal(SpcStatus.Expired, (await State()).Status);
    }
    [Fact] public async Task ReplayDoesNotExtendOrOverrideNewerFailure()
    {
        var first = await Submit(Input("same")); clock.Now = clock.Now.AddMinutes(10);
        await Submit(Input("fail", 9)); var replay = await Submit(Input("same"));
        Assert.Equal(first.Id, replay.Id); Assert.Equal(first.ExpireAt, replay.ExpireAt); Assert.Equal(SpcStatus.Fail, (await State()).Status);
        var error = await Assert.ThrowsAsync<BusinessException>(() => Submit(Input("same", 2))); Assert.Equal(409, error.Status);
    }
    [Fact] public async Task RetiringPartDoesNotRevokePassButRejectsNewUse()
    {
        await Submit(Input("pass"));
        await InScope(async sp => { await sp.GetRequiredService<AssetService>().RetireAsync(1, PartStatus.Damaged, "损坏", 2, "engineer"); return true; });
        Assert.Equal(SpcStatus.Pass, (await State()).Status);
        await Assert.ThrowsAsync<BusinessException>(() => Submit(Input("retired")));
    }
    [Fact] public async Task RuleEditsAndGlobalSettingsDoNotRewriteHistory()
    {
        var first = await Submit(Input("old"));
        await InScope(async sp =>
        {
            var rules = sp.GetRequiredService<RuleService>(); var db = sp.GetRequiredService<SpcDbContext>();
            await rules.SaveItemAsync(1, 1, 5, 6, null, "engineer");
            await rules.SetValidityAsync(120, "admin"); return true;
        });
        Assert.Equal(first.ExpireAt, (await State()).ExpireAt);
        var next = await Submit(Input("new", 5.5m)); Assert.Equal(clock.Now.UtcDateTime.AddHours(2), next.ExpireAt);
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            var old = await db.Tests.Include(x => x.Parts).ThenInclude(x => x.Results).SingleAsync(x => x.Id == first.Id);
            Assert.Equal(1, old.Parts.Single().Results.Single().Lower); Assert.Equal(60, old.ValidityMinutes); return true;
        });
    }
    [Fact] public async Task MissingRequiredIsFailureAndInvalidRequestIsAtomic()
    {
        var missing = await Submit(Input("missing", null)); Assert.Equal(SpcStatus.Fail, missing.Result);
        await Assert.ThrowsAsync<BusinessException>(() => Submit(new TestInput("机台1", "empty", [])));
        await Assert.ThrowsAsync<BusinessException>(() => Submit(new TestInput("机台1", "bad", [new("件1", [new("阈值电流", 1.5m)]), new("UNKNOWN", [])])));
        await InScope(async sp => { Assert.Equal(1, await sp.GetRequiredService<SpcDbContext>().Tests.CountAsync()); return true; });
    }
    [Fact] public async Task OlderReceiptCannotOverwriteNewerReceipt()
    {
        var writes = provider.GetRequiredService<WriteCoordinator>(); var older = writes.Capture(clock); var newer = writes.Capture(clock);
        var pass = await Submit(Input("newer"), newer); await Submit(Input("older", 9), older);
        Assert.Equal(pass.Id, (await State()).LastTestId); Assert.Equal(SpcStatus.Pass, (await State()).Status);
    }
    [Fact] public async Task ConcurrentSameKeyCreatesOneTest()
    {
        var results = await Task.WhenAll(Submit(Input("parallel")), Submit(Input("parallel")));
        Assert.Equal(results[0].Id, results[1].Id);
        await InScope(async sp => { Assert.Equal(1, await sp.GetRequiredService<SpcDbContext>().Tests.CountAsync()); return true; });
    }
    [Fact] public async Task DecimalRoundTripPreservesActualAndLimits()
    {
        var value = 1.2345678901234567890123456789m; var test = await Submit(Input("precision", value));
        await InScope(async sp =>
        {
            var row = await sp.GetRequiredService<SpcDbContext>().Tests.Include(x => x.Parts).ThenInclude(x => x.Results).SingleAsync(x => x.Id == test.Id);
            Assert.Equal(value, row.Parts.Single().Results.Single().Actual); return true;
        });
    }
    [Fact] public async Task MetadataEditsLeaveHistoryButNewTestsCaptureNewName()
    {
        var first = await Submit(Input("before-name"));
        await InScope(async sp =>
        {
            await sp.GetRequiredService<AssetService>().EditAsync("Item:1", "New name", "A", "engineer");
            return true;
        });
        var next = await Submit(new TestInput("机台1", "after-name", [new("件1", [new("New name", 1.5m)])]));
        Assert.Equal("mA", first.Parts.Single().Results.Single().Unit);
        Assert.Equal("A", next.Parts.Single().Results.Single().Unit);
        Assert.Equal("New name", next.Parts.Single().Results.Single().ItemName);
    }
    [Fact] public async Task CurrentRulesAreEditableButHistoryIsProtected()
    {
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>(); var item = await db.RuleItems.FirstAsync(); item.Lower = 0;
            await db.SaveChangesAsync(); return true;
        });
        var test = await Submit(Input("immutable"));
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>(); var row = await db.Tests.FindAsync(test.Id); row!.Result = SpcStatus.Fail;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync()); return true;
        });
    }
    [Fact] public async Task BackupRestoresTestAndOriginalArtifact()
    {
        var test = await Submit(Input("backup"));
        var path = Path.Combine(Path.GetTempPath(), $"spc-backup-{Guid.NewGuid():N}.db");
        try
        {
            await InScope(async sp => { await DatabaseMaintenance.BackupAsync(sp.GetRequiredService<SpcDbContext>(), path); return true; });
            await Assert.ThrowsAsync<IOException>(() => InScope(async sp => { await DatabaseMaintenance.BackupAsync(sp.GetRequiredService<SpcDbContext>(), path); return true; }));
            await using var backup = new SqliteConnection($"Data Source={path};Pooling=False"); await backup.OpenAsync();
            await using var restored = new SpcDbContext(new DbContextOptionsBuilder<SpcDbContext>().UseSqlite(backup).Options);
            Assert.Equal(test.Id, (await restored.Tests.SingleAsync()).Id); Assert.NotEmpty((await restored.Artifacts.SingleAsync()).Content);
            Assert.Empty(await restored.Database.GetPendingMigrationsAsync());
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
    public async Task DisposeAsync() { await provider.DisposeAsync(); await connection.DisposeAsync(); }
}
