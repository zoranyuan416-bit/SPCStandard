using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public partial class SpcIntegrationTests
{
    [Theory]
    [InlineData("Machine")]
    [InlineData("Batch")]
    [InlineData("Part")]
    [InlineData("Item")]
    public async Task AssetsNeedOnlyNamesAndRejectDuplicateNames(string kind)
    {
        await InScope(async sp =>
        {
            var assets = sp.GetRequiredService<AssetService>();
            await assets.CreateAsync(kind, " 新建中文名称 ", 1, "", "engineer");
            var error = await Assert.ThrowsAsync<BusinessException>(() => assets.CreateAsync(kind, "新建中文名称", 1, "", "engineer"));
            Assert.Equal(409, error.Status); return true;
        });
    }
    [Fact] public async Task DuplicateRenameIsRejected()
    {
        await InScope(async sp =>
        {
            var error = await Assert.ThrowsAsync<BusinessException>(() => sp.GetRequiredService<AssetService>().EditAsync("Machine:1", "机台2", "", "engineer"));
            Assert.Equal(409, error.Status); Assert.Equal("机台1", (await sp.GetRequiredService<SpcDbContext>().Machines.FindAsync(1))!.Name); return true;
        });
    }
    [Fact] public async Task NamesMatchExactlyAndLegacyCodesAreNotAccepted()
    {
        var test = await Submit(new TestInput(" 机台1 ", "trim", [new(" 件1 ", [new(" 阈值电流 ", 1.5m)])]));
        Assert.Equal(SpcStatus.Pass, test.Result); Assert.Equal("机台1", test.MachineName); Assert.Equal("件1", test.Parts.Single().PartName);
        await Assert.ThrowsAsync<BusinessException>(() => Submit(Input("code-machine", machine: "M001")));
        await Assert.ThrowsAsync<BusinessException>(() => Submit(new TestInput("机台1", "code-part", [new("STD-001", [new("阈值电流", 1.5m)])])));
        await Assert.ThrowsAsync<BusinessException>(() => Submit(new TestInput("机台1", "code-item", [new("件1", [new("ITH", 1.5m)])])));
    }
    [Fact] public async Task RenamedAssetsUseCurrentNamesAndHistoryKeepsOldNames()
    {
        var first = await Submit(Input("before-rename"));
        await InScope(async sp =>
        {
            var assets = sp.GetRequiredService<AssetService>();
            await assets.EditAsync("Machine:1", "新机台", "", "engineer");
            await assets.EditAsync("Part:1", "新标准件", "", "engineer");
            await assets.EditAsync("Item:1", "新项目", "A", "engineer"); return true;
        });
        var next = await Submit(new TestInput("新机台", "renamed", [new("新标准件", [new("新项目", 1.5m)])]));
        Assert.Equal(SpcStatus.Pass, next.Result); Assert.Equal("新项目", next.Parts.Single().Results.Single().ItemName);
        Assert.Equal("A", next.Parts.Single().Results.Single().Unit);
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            var old = await db.Tests.Include(x => x.Parts).ThenInclude(x => x.Results).SingleAsync(x => x.Id == first.Id);
            Assert.Equal("机台1", old.MachineName); Assert.Equal("件1", old.Parts.Single().PartName);
            Assert.Equal("阈值电流", old.Parts.Single().Results.Single().ItemName);
            Assert.Equal(2, await TestQueries.Filter(db, "新机台", "新标准件", null, null, null).CountAsync()); return true;
        });
    }
    [Fact] public async Task RemovingLastItemPreservesPassAndHistoryButBlocksNewTestsUntilSaved()
    {
        var first = await Submit(Input("before-remove"));
        await InScope(async sp => { await sp.GetRequiredService<RuleService>().RemoveItemAsync(1, 1, "engineer"); return true; });
        Assert.Equal(first.Id, (await State()).LastTestId); Assert.Equal(first.ExpireAt, (await State()).ExpireAt);
        Assert.Equal(SpcStatus.Pass, (await State()).Status);
        await Assert.ThrowsAsync<BusinessException>(() => Submit(Input("empty")));
        Assert.Equal(first.Id, (await Submit(Input("before-remove"))).Id);
        Assert.Equal(SpcStatus.Pass, (await Submit(new TestInput("机台2", "other", [new("件2", [new("阈值电流", 3.5m)])]))).Result);
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            Assert.True((await db.TestItems.FindAsync(1))!.IsActive);
            var old = await db.Tests.Include(x => x.Parts).ThenInclude(x => x.Results).SingleAsync(x => x.Id == first.Id);
            Assert.Equal(1, old.Parts.Single().Results.Single().Lower);
            await sp.GetRequiredService<RuleService>().SaveItemAsync(1, 1, 5, 6, null, "engineer"); return true;
        });
        Assert.Equal(SpcStatus.Pass, (await Submit(Input("restored", 5.5m))).Result);
    }
    [Fact] public async Task GlobalRemovalAndRestoreRequireExplicitRuleAddition()
    {
        var first = await Submit(Input("before-global"));
        await InScope(async sp =>
        {
            var rules = sp.GetRequiredService<RuleService>(); var db = sp.GetRequiredService<SpcDbContext>();
            await rules.SetTestItemActiveAsync(1, false, "engineer");
            Assert.Empty(await db.RuleItems.ToListAsync());
            await Assert.ThrowsAsync<BusinessException>(() => rules.SaveItemAsync(1, 1, 1, 2, null, "engineer"));
            await rules.SetTestItemActiveAsync(1, true, "engineer");
            Assert.Empty(await db.RuleItems.ToListAsync());
            await rules.SaveItemAsync(1, 1, 1, 2, null, "engineer"); return true;
        });
        Assert.Equal(first.ExpireAt, (await State()).ExpireAt);
        Assert.Equal(SpcStatus.Pass, (await Submit(Input("resumed"))).Result);
        await Assert.ThrowsAsync<BusinessException>(() => Submit(new TestInput("机台1", "other-empty", [new("件2", [new("阈值电流", 3.5m)])])));
    }
    [Fact] public async Task GlobalRemovalKeepsUnrelatedLimitsAndEditsApplyImmediately()
    {
        await InScope(async sp =>
        {
            var rules = sp.GetRequiredService<RuleService>(); var db = sp.GetRequiredService<SpcDbContext>();
            await sp.GetRequiredService<AssetService>().CreateAsync("Item", "波长", 0, "nm", "engineer");
            await rules.SaveItemAsync(1, 2, 1500, 1600, 1550, "engineer");
            await rules.SaveItemAsync(2, 2, 1500, 1600, 1550, "engineer");
            await rules.SaveItemAsync(1, 2, 1510, 1590, 1550, "engineer");
            await rules.SetTestItemActiveAsync(1, false, "engineer");
            Assert.Equal(2, await db.RuleItems.CountAsync());
            Assert.Equal(1510, (await db.RuleItems.SingleAsync(x => x.StandardPartId == 1)).Lower);
            Assert.Equal(1500, (await db.RuleItems.SingleAsync(x => x.StandardPartId == 2)).Lower); return true;
        });
        Assert.Equal(SpcStatus.Pass, (await Submit(new TestInput("机台1", "wave", [new("件1", [new("波长", 1550)])]))).Result);
        Assert.Equal(SpcStatus.Fail, (await Submit(new TestInput("机台1", "missing", [new("件1", [])]))).Result);
    }
    [Theory]
    [InlineData(3, 2, null)]
    [InlineData(1, 2, 3)]
    public async Task InvalidLimitsDoNotChangeCurrentRule(int lower, int upper, int? target)
    {
        await InScope(async sp =>
        {
            await Assert.ThrowsAsync<BusinessException>(() => sp.GetRequiredService<RuleService>().SaveItemAsync(1, 1, lower, upper, target, "engineer"));
            Assert.Equal(1, (await sp.GetRequiredService<SpcDbContext>().RuleItems.SingleAsync(x => x.StandardPartId == 1)).Lower); return true;
        });
    }
    [Fact] public async Task ConcurrentSavesKeepOneRulePerPartAndItem()
    {
        async Task<bool> Save(decimal lower) => await InScope(async sp => { await sp.GetRequiredService<RuleService>().SaveItemAsync(1, 1, lower, lower + 1, null, "engineer"); return true; });
        await Task.WhenAll(Save(10), Save(20));
        await InScope(async sp =>
        {
            var rule = await sp.GetRequiredService<SpcDbContext>().RuleItems.SingleAsync(x => x.StandardPartId == 1);
            Assert.Contains(rule.Lower, new[] { 10m, 20m }); Assert.Equal(rule.Lower + 1, rule.Upper); return true;
        });
    }
    [Fact] public async Task ResultSnapshotsCannotBeEditedOrDeleted()
    {
        await Submit(Input("immutable-result"));
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>(); var result = await db.Set<SpcTestResult>().SingleAsync(); result.Lower = 0;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync()); return true;
        });
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>(); db.Set<SpcTestResult>().Remove(await db.Set<SpcTestResult>().SingleAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync()); return true;
        });
    }
}
