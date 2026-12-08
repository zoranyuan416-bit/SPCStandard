using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public partial class SpcIntegrationTests
{
    [Fact] public async Task AllFourNestsMustPassAndDisablingIsMachineScoped()
    {
        await InScope(async sp =>
        {
            await sp.GetRequiredService<AssetService>().CreateAsync("Machine", "四载台机", 1, "", "engineer", [25]); return true;
        });
        foreach (var nest in new[] { "LeftA", "LeftB", "RightA" })
        {
            await Submit(new TestInput("四载台机", nest, [new PartInput("件1", [new("阈值电流", 1.5m)], 25, nest)]));
            Assert.Equal(SpcStatus.NotTested, (await State("四载台机")).Status);
        }
        await Submit(new TestInput("四载台机", "RightB", [new PartInput("件1", [new("阈值电流", 1.5m)], 25, "RightB")]));
        Assert.Equal(SpcStatus.Pass, (await State("四载台机")).Status);
        var expiry = (await State("四载台机")).ExpireAt;
        await Submit(new TestInput("四载台机", "fail", [new PartInput("件1", [new("阈值电流", 9)], 25, "RightB")]));
        Assert.Equal(SpcStatus.Pass, (await State("四载台机")).Status);
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>(); var n = await db.TestNests.Include(x => x.Machine).SingleAsync(x => x.Machine.Name == "四载台机" && x.Name == "RightB");
            await sp.GetRequiredService<AssetService>().SaveTestNestAsync(n.MachineId, n.Id, n.Name, false, [25], [], "engineer"); return true;
        });
        Assert.Equal(SpcStatus.Pass, (await State("四载台机")).Status);
        Assert.Equal(expiry, (await State("四载台机")).ExpireAt);
        Assert.Equal(SpcStatus.NotTested, (await State("机台1")).Status);
    }
    [Fact] public async Task NestRenameKeepsIdentityAndHistoricalName()
    {
        var test = await Submit(Input("before-rename"));
        await InScope(async sp =>
        {
            var n = await sp.GetRequiredService<SpcDbContext>().TestNests.SingleAsync(x => x.MachineId == 1);
            await sp.GetRequiredService<AssetService>().SaveTestNestAsync(1, n.Id, "Renamed", true, [25], [], "engineer"); return true;
        });
        Assert.Equal(SpcStatus.Pass, (await State()).Status);
        Assert.Equal("LeftA", test.Parts.Single().TestNestName);
        Assert.Equal("Renamed", (await State()).Temperatures.Single().TestNest);
        await Assert.ThrowsAsync<BusinessException>(() => Submit(Input("old-name")));
    }
    [Fact] public async Task NestsHaveIndependentTemperaturesAndMissingNestIsRejected()
    {
        await InScope(async sp =>
        {
            await sp.GetRequiredService<RuleService>().SaveItemAsync(1, 1, 1, 2, null, "engineer", 85);
            await sp.GetRequiredService<AssetService>().SaveTestNestAsync(1, 0, "Extra", true, [85], [], "engineer"); return true;
        });
        await Submit(Input("left25")); Assert.Equal(SpcStatus.NotTested, (await State()).Status);
        await Submit(new TestInput("机台1", "extra85", [new PartInput("件1", [new("阈值电流", 1.5m)], 85, "Extra")]));
        Assert.Equal(SpcStatus.Pass, (await State()).Status);
        await Assert.ThrowsAsync<BusinessException>(() => InScope(sp => sp.GetRequiredService<SpcTestService>().SubmitAsync(Input("missing"), "operator", [1], "test.json", "JSON")));
    }
    [Fact] public async Task XmlUsesEndTimeAndALatePassWithinTheWindowCounts()
    {
        async Task<SpcTest> Xml(string key, DateTimeOffset tested, decimal value) => await InScope(sp => sp.GetRequiredService<SpcTestService>().SubmitAsync(
            new TestInput("机台1", key, [new PartInput("件1", [new("阈值电流", value)], 25, "LeftA")], tested), "collector", Encoding.UTF8.GetBytes(key), "test.xml", "XML"));
        var old = await Xml("expired", clock.Now.AddHours(-2), 1.5m);
        Assert.Equal(clock.Now.AddHours(-1).UtcDateTime, old.ExpireAt);
        Assert.Equal(SpcStatus.NotTested, (await State()).Status);
        var recent = await Xml("recent", clock.Now.AddMinutes(-10), 1.5m);
        Assert.Equal(clock.Now.AddMinutes(50).UtcDateTime, (await State()).ExpireAt);
        await Xml("fail", clock.Now.AddMinutes(-5), 9);
        Assert.Equal(SpcStatus.Fail, (await State()).Status);
        await Xml("older-pass", clock.Now.AddMinutes(-8), 1.5m);
        Assert.Equal(SpcStatus.Pass, (await State()).Status);
        var replay = await Xml("recent", clock.Now.AddMinutes(-10), 1.5m);
        Assert.Equal(recent.Id, replay.Id); Assert.Equal(SpcStatus.Pass, (await State()).Status);
    }
    [Fact] public async Task XmlParserAndCollectorArchiveAndDeduplicate()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"spc-xml-{Guid.NewGuid():N}"); Directory.CreateDirectory(directory);
        try
        {
            var xml = $"<Results><Result endDateTime=\"{clock.Now:O}\"><Header Teststation=\"机台1\" Serialnumber=\"件1\" Lotnumber=\"SPC\"/><HeaderMisc><Item Description=\"TestNest\">LeftA</Item></HeaderMisc><TestStep Temperature=\"25\"><Data Name=\"阈值电流\" Value=\"1.5\" DataType=\"Numeric\" SpecMin=\"99\"/><Data Name=\"Ignored\" DataType=\"Array\" Value=\"1,2\"/></TestStep></Result></Results>";
            async Task Process(string file, string text)
            {
                var path = Path.Combine(directory, file); await File.WriteAllTextAsync(path, text);
                await InScope(async sp =>
                {
                    var db = sp.GetRequiredService<SpcDbContext>();
                    var collector = new XmlCollectionService(db, new XmlImportService(db), sp.GetRequiredService<SpcTestService>(), sp.GetRequiredService<WriteCoordinator>(), sp.GetRequiredService<AuditService>(), clock);
                    await collector.ProcessAsync(path, directory); return true;
                });
                Assert.False(File.Exists(path));
            }
            await Process("one.xml", xml); await Process("duplicate.xml", xml);
            await Process("bad.xml", "<!DOCTYPE Results [<!ENTITY x SYSTEM 'file:///secret'>]><Results>&x;</Results>");
            await Process("wrong-lot.xml", xml.Replace("Lotnumber=\"SPC\"", "Lotnumber=\"PROD\""));
            Assert.Equal(2, Directory.GetFiles(Path.Combine(directory, "Success")).Length);
            Assert.Equal(2, Directory.GetFiles(Path.Combine(directory, "Failed")).Length);
            await InScope(async sp =>
            {
                var db = sp.GetRequiredService<SpcDbContext>();
                Assert.Single(await db.Tests.ToListAsync()); Assert.Equal(3, await db.XmlCollectionRecords.CountAsync());
                Assert.Contains(await db.XmlCollectionRecords.ToListAsync(), x => x.Error == "XML Lotnumber必须为SPC。");
                Assert.Single(await db.Set<SpcTestResult>().ToListAsync()); return true;
            });
            Assert.Equal(SpcStatus.Pass, (await State()).Status);
        }
        finally { Directory.Delete(directory, true); }
    }
    [Fact] public async Task DisableAllNestsIsExemptAndReenableDoesNotRenew()
    {
        await Submit(Input("pass")); var expiry = (await State()).ExpireAt;
        async Task Toggle(bool enabled) => await InScope(async sp =>
        {
            var n = await sp.GetRequiredService<SpcDbContext>().TestNests.SingleAsync(x => x.MachineId == 1);
            await sp.GetRequiredService<AssetService>().SaveTestNestAsync(1, n.Id, n.Name, enabled, [25], [], "engineer"); return true;
        });
        await Toggle(false); Assert.Equal(SpcStatus.Exempt, (await State()).Status);
        clock.Now = clock.Now.AddMinutes(5); await Toggle(true);
        Assert.Equal(SpcStatus.Pass, (await State()).Status); Assert.Equal(expiry, (await State()).ExpireAt);
    }
    [Fact] public void CsvRequiresNestAndSeparatesSamePartAcrossNests()
    {
        Assert.Throws<BusinessException>(() => FileImportService.Parse([["PartName","电流"],["件","1"]], "机", "missing"));
        List<string[]> rows = [["PartName","TestNest","Temperature","电流"], ["件","LeftA","25","1"], ["件","RightA","25","2"]];
        var input = FileImportService.Parse(rows, "机", "two"); Assert.Equal(2, input.StandardParts.Count);
        Assert.Throws<BusinessException>(() => FileImportService.Parse(rows, "机", "mismatch", selectedTestNest: "LeftA"));
    }
    [Fact] public async Task CollectorWaitsForStableFileAndIgnoresSubdirectories()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"spc-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(directory, "nested"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "bad.xml"), "<Results/>");
            await File.WriteAllTextAsync(Path.Combine(directory, "nested", "ignored.xml"), "<Results/>");
            await InScope(async sp =>
            {
                var db = sp.GetRequiredService<SpcDbContext>();
                db.XmlCollectionSettings.Add(new XmlCollectionSettings { DirectoryPath = directory, IsEnabled = true }); await db.SaveChangesAsync(); return true;
            });
            using var worker = new XmlCollectionWorker(provider.GetRequiredService<IServiceScopeFactory>(), clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<XmlCollectionWorker>.Instance);
            await worker.ScanAsync(); Assert.True(File.Exists(Path.Combine(directory, "bad.xml")));
            await worker.ScanAsync(); Assert.False(File.Exists(Path.Combine(directory, "bad.xml")));
            Assert.True(File.Exists(Path.Combine(directory, "nested", "ignored.xml")));
            Assert.Single(Directory.GetFiles(Path.Combine(directory, "Failed")));
        }
        finally { Directory.Delete(directory, true); }
    }
}
