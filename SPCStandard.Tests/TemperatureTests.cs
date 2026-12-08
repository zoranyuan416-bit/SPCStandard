using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public partial class SpcIntegrationTests
{
    private Task ConfigureTemperatures(string values = "25,50,70") => InScope(async sp =>
    {
        var rules = sp.GetRequiredService<RuleService>();
        foreach (var t in new[] { 50m, 70m })
        {
            await rules.SaveItemAsync(1, 1, 1, 2, null, "engineer", t);
            await rules.SaveItemAsync(2, 1, 3, 4, null, "engineer", t);
        }
        var db = sp.GetRequiredService<SpcDbContext>();
        var nest = await db.TestNests.SingleAsync(x => x.MachineId == 1);
        var selected = TemperatureRules.Parse(values);
        await sp.GetRequiredService<AssetService>().SaveTestNestAsync(1, nest.Id, "LeftA", true, selected, [], "engineer");
        foreach (var t in new[] { 25m, 50m, 70m }.Except(selected)) if (!await db.TestNestTemperatures.AnyAsync(x => x.TestNestId == nest.Id && x.Temperature == t)) db.TestNestTemperatures.Add(new TestNestTemperature { TestNestId = nest.Id, Temperature = t, IsEnabled = false });
        await db.SaveChangesAsync();
        return true;
    });
    private Task<SpcTest> SubmitTemperature(string key, decimal temperature, decimal value = 1.5m, string part = "件1", SubmissionReceipt? receipt = null) =>
        Submit(new TestInput("机台1", key, [new PartInput(part, [new("阈值电流", value)], temperature)]), receipt);

    [Fact] public async Task ThreeTemperaturesMayUseDifferentPartsAndStartUnifiedExpiry()
    {
        await ConfigureTemperatures();
        await SubmitTemperature("25", 25);
        Assert.Equal(SpcStatus.NotTested, (await State()).Status);
        clock.Now = clock.Now.AddMinutes(3); await SubmitTemperature("50", 50, 3.5m, "件2");
        Assert.Equal(SpcStatus.NotTested, (await State()).Status);
        clock.Now = clock.Now.AddMinutes(3); await SubmitTemperature("70", 70);
        var state = await State(); Assert.Equal(SpcStatus.Pass, state.Status);
        Assert.Equal(clock.Now.UtcDateTime.AddHours(1), state.ExpireAt);
        Assert.All(state.Temperatures, x => Assert.Equal(SpcStatus.Pass, x.Status));
        clock.Now = clock.Now.AddMinutes(45);
        Assert.Equal(SpcStatus.Expired, (await State()).Status);
        Assert.Equal(state.ExpireAt, (await State()).ExpireAt);
    }
    [Fact] public async Task OnlyConfiguredTemperatureControlsMachine()
    {
        await ConfigureTemperatures("50");
        await SubmitTemperature("25-fail", 25, 9);
        Assert.Equal(SpcStatus.NotTested, (await State()).Status);
        await SubmitTemperature("50", 50);
        Assert.Equal(SpcStatus.Pass, (await State()).Status);
        await SubmitTemperature("70-fail", 70, 9);
        Assert.Equal(SpcStatus.Pass, (await State()).Status);
    }
    [Fact] public async Task PartialPassDoesNotRenewButCompleteFreshRoundDoes()
    {
        await ConfigureTemperatures();
        foreach (var t in new[] { 25, 50, 70 }) await SubmitTemperature($"first-{t}", t);
        var expiry = (await State()).ExpireAt;
        clock.Now = clock.Now.AddMinutes(10);
        await SubmitTemperature("new25", 25); Assert.Equal(expiry, (await State()).ExpireAt);
        await SubmitTemperature("new50", 50); Assert.Equal(expiry, (await State()).ExpireAt);
        clock.Now = clock.Now.AddMinutes(10); await SubmitTemperature("new70", 70);
        Assert.Equal(clock.Now.UtcDateTime.AddHours(1), (await State()).ExpireAt);
    }
    [Fact] public async Task FailureRepairKeepsOriginalUnifiedExpiry()
    {
        await ConfigureTemperatures();
        foreach (var t in new[] { 25, 50, 70 }) await SubmitTemperature($"first-{t}", t);
        var expiry = (await State()).ExpireAt;
        clock.Now = clock.Now.AddMinutes(2); await SubmitTemperature("bad50", 50, 9);
        Assert.Equal(SpcStatus.Pass, (await State()).Status);
        clock.Now = clock.Now.AddMinutes(5); await SubmitTemperature("fix50", 50);
        Assert.Equal(SpcStatus.Pass, (await State()).Status); Assert.Equal(expiry, (await State()).ExpireAt);
        clock.Now = new DateTimeOffset(expiry!.Value, TimeSpan.Zero);
        Assert.Equal(SpcStatus.Expired, (await State()).Status);
    }
    [Fact] public async Task WaitingPassExpiresAndMustBeRetested()
    {
        await ConfigureTemperatures();
        await SubmitTemperature("old25", 25);
        clock.Now = clock.Now.AddHours(1);
        await SubmitTemperature("50", 50); await SubmitTemperature("70", 70);
        Assert.Equal(SpcStatus.Expired, (await State()).Status);
        await SubmitTemperature("fresh25", 25);
        Assert.Equal(SpcStatus.Pass, (await State()).Status);
    }
    [Fact] public async Task OneUploadSupportsSamePartAtMultipleTemperatures()
    {
        await ConfigureTemperatures();
        var test = await Submit(new TestInput("机台1", "all", new[] { 25m, 50m, 70m }.Select(t => new PartInput("件1", [new("阈值电流", 1.5m)], t)).ToList()));
        Assert.Equal(3, test.Parts.Count); Assert.Equal(SpcStatus.Pass, (await State()).Status);
        Assert.Equal(new[] { 25m, 50m, 70m }, TestDetails.From(test).Parts.Select(p => p.Temperature));
    }
    [Fact] public async Task TemperatureLimitsAreIndependentAndRemovalIsScoped()
    {
        await ConfigureTemperatures();
        await InScope(async sp => { await sp.GetRequiredService<RuleService>().SaveItemAsync(1, 1, 5, 6, null, "engineer", 50); return true; });
        Assert.Equal(SpcStatus.Pass, (await SubmitTemperature("25", 25)).Result);
        Assert.Equal(SpcStatus.Fail, (await SubmitTemperature("50", 50)).Result);
        await InScope(async sp => { await sp.GetRequiredService<RuleService>().RemoveItemAsync(1, 1, "engineer", 50); return true; });
        await Assert.ThrowsAsync<BusinessException>(() => SubmitTemperature("removed50", 50));
        Assert.Equal(SpcStatus.Pass, (await SubmitTemperature("still25", 25)).Result);
    }
    [Fact] public async Task ChangedRequirementsReuseResultsWithoutResettingClock()
    {
        await ConfigureTemperatures();
        await SubmitTemperature("25", 25); clock.Now = clock.Now.AddMinutes(5); await SubmitTemperature("50", 50);
        await EditTemperatures([25,50]);
        var expiry = (await State()).ExpireAt;
        Assert.Equal(SpcStatus.Pass, (await State()).Status);
        clock.Now = clock.Now.AddMinutes(10);
        await EditTemperatures([25,50]);
        Assert.Equal(expiry, (await State()).ExpireAt);
    }
    [Fact] public async Task OutOfOrderUploadsStillContributeIndependentTemperatures()
    {
        await ConfigureTemperatures("25,50");
        var early = provider.GetRequiredService<WriteCoordinator>().Capture(clock);
        clock.Now = clock.Now.AddMinutes(5); await SubmitTemperature("later50", 50);
        await SubmitTemperature("earlier25", 25, receipt: early);
        Assert.Equal(SpcStatus.Pass, (await State()).Status);
        Assert.Equal(clock.Now.UtcDateTime.AddHours(1), (await State()).ExpireAt);
        await SubmitTemperature("stale50", 50, 9, receipt: early);
        Assert.Equal(SpcStatus.Pass, (await State()).Status);
    }
    [Fact] public async Task TemperatureIsPartOfIdempotencyAndValidation()
    {
        await ConfigureTemperatures(); await SubmitTemperature("same-temp", 25);
        await Assert.ThrowsAsync<BusinessException>(() => SubmitTemperature("same-temp", 50));
        await Assert.ThrowsAsync<BusinessException>(() => SubmitTemperature("invalid", -274));
        await InScope(async sp =>
        {
            await Assert.ThrowsAsync<BusinessException>(() => sp.GetRequiredService<AssetService>().SetTemperaturesAsync(1, "25,25.0", "engineer"));
            Assert.Equal(1, await sp.GetRequiredService<SpcDbContext>().Tests.CountAsync()); return true;
        });
    }
    [Fact] public async Task EquivalentDecimalTemperaturesReplayWithoutDuplicateRules()
    {
        await ConfigureTemperatures();
        var first = await SubmitTemperature("decimal-temp", 25m);
        var replay = await SubmitTemperature("decimal-temp", 25.00m);
        Assert.Equal(first.Id, replay.Id);
        await InScope(async sp =>
        {
            await sp.GetRequiredService<RuleService>().SaveItemAsync(1, 1, 1, 2, null, "engineer", 25.00m);
            Assert.Equal(3, await sp.GetRequiredService<SpcDbContext>().RuleItems.CountAsync(x => x.StandardPartId == 1)); return true;
        });
    }
    [Fact] public async Task ExpiredUnifiedPassRequiresFreshResultsForAllTemperatures()
    {
        await ConfigureTemperatures("25,50");
        await SubmitTemperature("first25", 25); await SubmitTemperature("first50", 50);
        clock.Now = clock.Now.AddHours(1);
        await SubmitTemperature("new25", 25);
        Assert.Equal(SpcStatus.Expired, (await State()).Status);
        await SubmitTemperature("new50", 50);
        Assert.Equal(SpcStatus.Pass, (await State()).Status);
    }
}

public class TemperatureImportTests
{
    [Fact] public void LongAndWideTablesSupportMultipleTemperatures()
    {
        foreach (var rows in new List<string[]>[]
        {
            [["PartName", "Temperature", "ItemName", "Value"], ["件1", "25", "电流", "1"], ["件1", "50", "电流", "2"]],
            [["PartName", "Temperature", "电流"], ["件1", "25", "1"], ["件1", "50", "2"]]
        })
        {
            var input = FileImportService.Parse(rows, "机台1", "key", selectedTestNest: "LeftA");
            Assert.Equal(new[] { 25m, 50m }, input.StandardParts.Select(x => x.Temperature));
        }
    }
    [Theory]
    [InlineData("")]
    [InlineData("50C")]
    [InlineData("-274")]
    public void InvalidTemperatureIsRejected(string temperature) => Assert.Throws<BusinessException>(() => FileImportService.Parse(
        [["PartName", "Temperature", "电流"], ["件1", temperature, "1"]], "机台1", "key"));
}
