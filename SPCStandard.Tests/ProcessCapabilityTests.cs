using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SPCStandard.Contracts;
using SPCStandard.Data;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public partial class SpcIntegrationTests
{
    private static ProcessCapabilityQueryRequest CapabilityRequest(
        string zone = "UTC", string? product = null, string? nest = null,
        decimal? temperature = null, string? parameter = null, string? unit = null)
        => new(null, "机台1", default, zone, product, nest, temperature, parameter, unit, 2026, 1);

    private Task<ProcessCapabilityResponse> Capability(ProcessCapabilityQueryRequest? request = null)
        => InScope(sp => sp.GetRequiredService<ProcessCapabilityService>().QueryAsync(request ?? CapabilityRequest()));

    [Fact]
    public async Task CapabilityUsesMovingRangeForIndependentRowsAndReturnsFormulaMetrics()
    {
        foreach (var (value, index) in new[] { 1.1m, 1.2m, 1.3m, 1.4m }.Select((x, i) => (x, i)))
        {
            await Submit(Input($"capability-{index}", value), new SubmissionReceipt(clock.Now.AddSeconds(index).UtcDateTime, index + 1));
        }

        var card = Assert.Single((await Capability()).Cards);
        Assert.Equal(4, card.N);
        Assert.Equal(4, card.ValidCount);
        Assert.Equal(0, card.InvalidCount);
        Assert.Equal(1.25m, card.Mean);
        Assert.Equal(ProcessCapabilitySigmaMethod.MovingRange, card.SigmaMethod);
        Assert.Equal(1m, card.Lsl);
        Assert.Equal(2m, card.Usl);
        Assert.Equal(1m, card.PassRatio);
        Assert.Equal(ProcessCapabilityStatus.Calculated, card.Status);
        Assert.InRange(card.OverallSigma!.Value, 0.12909m, 0.12911m);
        Assert.InRange(card.Pp!.Value, 1.2909m, 1.2911m);
        Assert.InRange(card.Ppk!.Value, 0.6454m, 0.6456m);
        Assert.InRange(card.Cp!.Value, 1.878m, 1.881m);
        Assert.InRange(card.Cpk!.Value, 0.939m, 0.941m);
    }

    [Fact]
    public async Task CapabilityUsesPooledWithinSubgroupSigmaWhenRealSubgroupsExist()
    {
        var first = await Submit(Input("capability-subgroup-1", 1.1m));
        var second = await Submit(Input("capability-subgroup-2", 1.3m));
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            var partTests = await db.Set<SPCStandard.Models.SpcStandardPartTest>()
                .Include(x => x.Results).Where(x => x.SpcTestId == first.Id || x.SpcTestId == second.Id).ToListAsync();
            partTests[0].Results.Add(new SPCStandard.Models.SpcTestResult
            {
                ItemCode = "ITH", ItemName = "阈值电流", Unit = "mA", Actual = 1.2m,
                Lower = 1, Upper = 2, Result = SPCStandard.Models.SpcStatus.Pass, Message = "subgroup"
            });
            partTests[1].Results.Add(new SPCStandard.Models.SpcTestResult
            {
                ItemCode = "ITH", ItemName = "阈值电流", Unit = "mA", Actual = 1.4m,
                Lower = 1, Upper = 2, Result = SPCStandard.Models.SpcStatus.Pass, Message = "subgroup"
            });
            await db.SaveChangesAsync();
            return true;
        });

        var card = Assert.Single((await Capability()).Cards);
        Assert.Equal(4, card.ValidCount);
        Assert.Equal(ProcessCapabilitySigmaMethod.WithinSubgroup, card.SigmaMethod);
        Assert.InRange(card.Sigma!.Value, 0.0707m, 0.0708m);
        Assert.NotEqual(card.OverallSigma, card.Sigma);
    }

    [Fact]
    public async Task CapabilityPreservesZeroAsValidAndNullAsInvalid()
    {
        await Submit(Input("capability-zero", 0m));
        await Submit(Input("capability-null", null));

        var card = Assert.Single((await Capability()).Cards);
        Assert.Equal(2, card.N);
        Assert.Equal(1, card.ValidCount);
        Assert.Equal(1, card.InvalidCount);
        Assert.Equal(0m, card.Mean);
        Assert.Null(card.Pp);
        Assert.Null(card.Cp);
        Assert.Equal(ProcessCapabilityStatus.NotEnoughData, card.Status);
        Assert.Contains("缺失值", card.Message);
    }

    [Fact]
    public async Task CapabilityRequiresStrictRuleIdentityAndReturnsUnavailableMetrics()
    {
        await Submit(Input("capability-missing-rule", 1.5m));
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            db.RuleItems.Remove(await db.RuleItems.SingleAsync(x => x.StandardPartId == 1));
            await db.SaveChangesAsync();
            return true;
        });

        var missing = Assert.Single((await Capability()).Cards);
        Assert.Equal(ProcessCapabilityStatus.InvalidLimits, missing.Status);
        Assert.Null(missing.Lsl);
        Assert.Null(missing.Usl);
        Assert.Null(missing.Cp);
        Assert.Null(missing.Ppk);

        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            await sp.GetRequiredService<RuleService>().SaveItemAsync(1, 1, 1, 2, null, "engineer");
            var item = await db.TestItems.SingleAsync();
            item.Unit = "A";
            await db.SaveChangesAsync();
            return true;
        });
        var unitMismatch = Assert.Single((await Capability()).Cards);
        Assert.Equal(ProcessCapabilityStatus.InvalidLimits, unitMismatch.Status);
        Assert.Null(unitMismatch.Lsl);
        Assert.Contains("单位", unitMismatch.Message);
    }

    [Fact]
    public async Task CapabilityUsesSiteTimezoneLeftClosedRightOpenMonthRange()
    {
        await InScope(async sp =>
        {
            (await sp.GetRequiredService<SpcDbContext>().Sites.SingleAsync()).TimeZoneId = "China Standard Time";
            await sp.GetRequiredService<SpcDbContext>().SaveChangesAsync();
            return true;
        });
        await Submit(Input("capability-before"), new SubmissionReceipt(new DateTime(2025, 12, 31, 15, 59, 59, DateTimeKind.Utc), 1));
        await Submit(Input("capability-boundary"), new SubmissionReceipt(new DateTime(2025, 12, 31, 16, 0, 0, DateTimeKind.Utc), 2));

        var response = await Capability(CapabilityRequest("China Standard Time") with { Year = 2026, Month = 1 });
        Assert.Equal(new DateTime(2025, 12, 31, 16, 0, 0, DateTimeKind.Utc), response.Query.FromUtc);
        Assert.Equal(new DateTime(2026, 1, 31, 16, 0, 0, DateTimeKind.Utc), response.Query.ToUtcExclusive);
        Assert.Equal(1, Assert.Single(response.Cards).N);
    }
}
