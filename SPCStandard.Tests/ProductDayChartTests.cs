using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text.Json;
using SPCStandard.Contracts;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public partial class SpcIntegrationTests
{
    private static readonly DateOnly BaselineDay = new(2026, 1, 1);

    private ProductDayChartQuery ChartQuery(IServiceProvider sp, IProductDayChartBaselineProvider? baseline = null)
        => baseline is null
            ? sp.GetRequiredService<ProductDayChartQuery>()
            : new ProductDayChartQuery(sp.GetRequiredService<SpcDbContext>(), baseline,
                new NotConfiguredProductDayChartRuleService());

    private static ProductDayChartQueryRequest ChartRequest(DateOnly? date = null, string? sn = "SN-001", string? machine = "机台1", string zone = "UTC", int page = 1, int pageSize = ProductDayChartContracts.DefaultPageSize, int maxPoints = ProductDayChartContracts.MaxPoints)
        => new(sn, machine, date ?? new DateOnly(2026, 1, 1), zone, page, pageSize, maxPoints);

    [Fact]
    public async Task ProductSnIsSnapshottedAndDoesNotFollowAssetEdits()
    {
        var test = await Submit(Input("snapshot"));
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            var part = await db.Parts.SingleAsync(x => x.Name == "件1");
            part.SerialNumber = "SN-CHANGED";
            await db.SaveChangesAsync();
            return true;
        });

        var response = await InScope(sp => ChartQuery(sp).QueryAsync(ChartRequest(DateOnly.FromDateTime(test.ReceivedAt))));
        var point = Assert.Single(Assert.Single(response.Groups).Points);
        Assert.Equal("SN-001", point.ProductSerialNumber);
        Assert.Equal(ProductSerialNumberStatus.Present, point.SerialNumberStatus);
    }

    [Fact]
    public async Task LegacyRowsExposeUnavailableSnStatus()
    {
        var test = await Submit(Input("legacy"));
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            await db.Database.ExecuteSqlRawAsync("UPDATE SpcStandardPartTest SET SerialNumberSnapshot = NULL, SerialNumberStatus = 0 WHERE Id = {0}", test.Parts.Single().Id);
            return true;
        });

        var response = await InScope(sp => ChartQuery(sp).QueryAsync(ChartRequest(sn: null)));
        var point = Assert.Single(Assert.Single(response.Groups).Points);
        Assert.Null(point.ProductSerialNumber);
        Assert.Equal(ProductSerialNumberStatus.Unavailable, point.SerialNumberStatus);
    }

    [Fact]
    public async Task SiteTimezoneUsesLeftClosedRightOpenUtcBoundaries()
    {
        var before = await Submit(Input("before"), new SubmissionReceipt(new DateTime(2026, 1, 1, 15, 59, 59, DateTimeKind.Utc), 100));
        var boundary = await Submit(Input("boundary"), new SubmissionReceipt(new DateTime(2026, 1, 1, 16, 0, 0, DateTimeKind.Utc), 101));
        var response = await InScope(sp => ChartQuery(sp).QueryAsync(ChartRequest(new DateOnly(2026, 1, 2), zone: "China Standard Time")));
        var point = Assert.Single(Assert.Single(response.Groups).Points);
        Assert.Equal(boundary.Id, point.TestId);
        Assert.NotEqual(before.Id, point.TestId);
        Assert.Equal(new DateTime(2026, 1, 1, 16, 0, 0, DateTimeKind.Utc), response.FromUtc);
        Assert.Equal(new DateTime(2026, 1, 2, 16, 0, 0, DateTimeKind.Utc), response.ToUtcExclusive);
    }

    [Fact]
    public async Task DuplicatePointsUseStableTimeReceiptAndIdOrdering()
    {
        var first = await Submit(Input("duplicate-a"), new SubmissionReceipt(clock.Now.UtcDateTime, 200));
        var second = await Submit(Input("duplicate-b"), new SubmissionReceipt(clock.Now.UtcDateTime, 201));
        var response = await InScope(sp => ChartQuery(sp).QueryAsync(ChartRequest()));
        var points = Assert.Single(response.Groups).Points;
        Assert.Equal(2, points.Count);
        Assert.Equal(new[] { first.Id, second.Id }, points.Select(x => x.TestId));
    }

    [Fact]
    public async Task TemperatureAndNestRemainSeparateGroups()
    {
        await InScope(async sp =>
        {
            var assets = sp.GetRequiredService<AssetService>();
            await assets.SaveTestNestAsync(1, 0, "RightA", true, [50], [], "engineer");
            await sp.GetRequiredService<RuleService>().SaveItemAsync(1, 1, 1, 2, null, "engineer", 50);
            return true;
        });
        await Submit(new TestInput("机台1", "two-dimensions", [
            new PartInput("件1", [new ItemInput("阈值电流", 1.5m)], 25, "LeftA"),
            new PartInput("件1", [new ItemInput("阈值电流", 1.5m)], 50, "RightA")
        ]));
        var response = await InScope(sp => ChartQuery(sp).QueryAsync(ChartRequest()));
        Assert.Equal(2, response.Groups.Count);
        Assert.Contains(response.Groups, x => x.Temperature == 25 && x.TestNest == "LeftA");
        Assert.Contains(response.Groups, x => x.Temperature == 50 && x.TestNest == "RightA");
    }

    [Fact]
    public async Task MissingActualIsRetainedAsNullBreakpoint()
    {
        await Submit(Input("null-value", null));
        var response = await InScope(sp => ChartQuery(sp).QueryAsync(ChartRequest()));
        Assert.Null(Assert.Single(Assert.Single(response.Groups).Points).Value);
    }

    [Fact]
    public async Task BaselineStatusesAreExplicitForNotConfiguredNotEnoughAndInvalidLimits()
    {
        await Submit(Input("baseline"));
        var request = ChartRequest();
        foreach (var expected in new[] { ProductDayChartStatus.NotConfigured, ProductDayChartStatus.NotEnoughData, ProductDayChartStatus.InvalidLimits })
        {
            var result = expected switch
            {
                ProductDayChartStatus.NotEnoughData => new ProductDayChartBaselineResult(ProductDayChartStatus.Ready, 1, 2, MinimumSamples: 2),
                ProductDayChartStatus.InvalidLimits => new ProductDayChartBaselineResult(ProductDayChartStatus.Ready, 2, 1),
                _ => new ProductDayChartBaselineResult(ProductDayChartStatus.NotConfigured)
            };
            var provider = new FixedBaselineProvider(result);
            var response = await InScope(sp => ChartQuery(sp, provider).QueryAsync(request));
            Assert.Equal(expected, Assert.Single(response.Groups).ControlLine.Status);
        }
    }

    [Theory]
    [InlineData(1, 5, 10, 5, null, false)]
    [InlineData(1, 2, 10, 2, 2, false)]
    [InlineData(3, 2, 10, 1, null, false)]
    [InlineData(1, 1, 1, 1, null, true)]
    [InlineData(2, 2, 3, 1, null, true)]
    public async Task PagingDistinguishesReadablePagesFromTruncation(
        int page, int pageSize, int maxPoints, int returnedPoints, int? nextPage, bool truncated)
    {
        for (var i = 1; i <= 5; i++)
        {
            await Submit(Input($"page-{i}"));
            clock.Now = clock.Now.AddSeconds(1);
        }

        var request = ChartRequest(page: page, pageSize: pageSize, maxPoints: maxPoints) with { ProductName = "件1" };
        var response = await InScope(sp => ChartQuery(sp).QueryAsync(request));
        Assert.Equal(new ProductDayChartPaging(page, pageSize, 5, returnedPoints, nextPage.HasValue, truncated, nextPage), response.Paging);
        Assert.Equal(returnedPoints, Assert.Single(response.Groups).Points.Count);
    }

    [Fact]
    public async Task ProductAndSnFiltersAreAppliedBeforePagingAndKeepSameSnProductsSeparate()
    {
        var part2Id = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            var batch = await db.Batches.SingleAsync();
            var part = new StandardPart { Code = "STD-003", Name = "件3", SerialNumber = "SN-SHARED", BatchId = batch.Id };
            db.Parts.Add(part);
            await db.SaveChangesAsync();
            await sp.GetRequiredService<RuleService>().SaveItemAsync(part.Id, 1, 1, 2, null, "engineer");
            return part.Id;
        });

        var partOne = await Submit(new TestInput("机台1", "same-sn-part-one",
            [new PartInput("件1", [new ItemInput("阈值电流", 1.5m)], 25, "LeftA", "SN-SHARED")]));
        clock.Now = clock.Now.AddSeconds(1);
        var partTwo = await Submit(new TestInput("机台1", "same-sn-part-two",
            [new PartInput("件3", [new ItemInput("阈值电流", 1.6m)], 25, "LeftA", "SN-SHARED")]));

        var first = await InScope(sp => ChartQuery(sp).QueryAsync(
            ChartRequest(sn: "SN-SHARED", pageSize: 1) with { ProductName = "件1" }));
        var second = await InScope(sp => ChartQuery(sp).QueryAsync(
            ChartRequest(sn: "SN-SHARED", pageSize: 1) with { ProductName = "件3" }));

        var firstPoint = Assert.Single(Assert.Single(first.Groups).Points);
        var secondPoint = Assert.Single(Assert.Single(second.Groups).Points);
        Assert.Equal(partOne.Id, firstPoint.TestId);
        Assert.Equal(partTwo.Id, secondPoint.TestId);
        Assert.Equal("件1", firstPoint.PartName);
        Assert.Equal("件3", secondPoint.PartName);
        Assert.Equal(1, first.Paging.TotalPoints);
        Assert.Equal(1, second.Paging.TotalPoints);
        Assert.False(first.Paging.HasNextPage);
        Assert.False(second.Paging.HasNextPage);
        Assert.Equal("件1", first.ProductName);
        Assert.Equal("件3", second.ProductName);
        Assert.Equal(part2Id, await InScope(sp => sp.GetRequiredService<SpcDbContext>().Parts.Where(x => x.Name == "件3").Select(x => x.Id).SingleAsync()));
    }

    [Theory]
    [InlineData(20_000, false)]
    [InlineData(20_001, true)]
    public async Task LargeFilteredResultCountsAllMatchesAndStopsAtMaxPoints(int totalPoints, bool truncated)
    {
        var seed = await Submit(Input("large-filtered"));
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            var partTestId = await db.Set<SpcStandardPartTest>().Where(x => x.SpcTestId == seed.Id).Select(x => x.Id).SingleAsync();
            var extra = Enumerable.Range(0, totalPoints - 1)
                .Select(_ => new SpcTestResult
                {
                    PartTestId = partTestId,
                    ItemCode = "ITH",
                    ItemName = "阈值电流",
                    Unit = "mA",
                    Actual = 1.5m,
                    Lower = 1,
                    Upper = 2,
                    Result = SpcStatus.Pass,
                    Message = "范围内"
                });
            await db.Set<SpcTestResult>().AddRangeAsync(extra);
            await db.SaveChangesAsync();
            return true;
        });

        // Both points fall outside the unfiltered cap and match only one of the two filters.
        clock.Now = clock.Now.AddSeconds(1);
        var tail = await Submit(new TestInput("机台1", "tail", [
            new PartInput("件1", [new ItemInput("阈值电流", 1.5m)], 25, "LeftA", "SN-OTHER"),
            new PartInput("件2", [new ItemInput("阈值电流", 3.5m)], 25, "LeftA", "SN-001")
        ]));

        var request = ChartRequest(pageSize: 2_000, maxPoints: 20_000) with { ProductName = "件1" };
        var first = await InScope(sp => ChartQuery(sp).QueryAsync(request));
        var last = await InScope(sp => ChartQuery(sp).QueryAsync(request with { Page = 10 }));
        var beyondLimit = await InScope(sp => ChartQuery(sp).QueryAsync(request with { Page = 11 }));

        Assert.Equal(new ProductDayChartPaging(1, 2_000, totalPoints, 2_000, true, truncated, 2), first.Paging);
        Assert.Equal(new ProductDayChartPaging(10, 2_000, totalPoints, 2_000, false, truncated, null), last.Paging);
        Assert.Equal(new ProductDayChartPaging(11, 2_000, totalPoints, 0, false, truncated, null), beyondLimit.Paging);
        Assert.Empty(beyondLimit.Groups);
        foreach (var response in new[] { first, last })
        {
            var points = Assert.Single(response.Groups).Points;
            Assert.Equal(2_000, points.Count);
            Assert.All(points, point =>
            {
                Assert.Equal("件1", point.PartName);
                Assert.Equal("SN-001", point.ProductSerialNumber);
            });
        }

        foreach (var (product, sn) in new[] { ("件1", "SN-OTHER"), ("件2", "SN-001") })
        {
            var tailRequest = request with { ProductName = product, ProductSerialNumber = sn };
            var response = await InScope(sp => ChartQuery(sp).QueryAsync(tailRequest));
            Assert.Equal(new ProductDayChartPaging(1, 2_000, 1, 1, false, false, null), response.Paging);
            var tailPoint = Assert.Single(Assert.Single(response.Groups).Points);
            Assert.Equal(tail.Id, tailPoint.TestId);
            Assert.Equal(product, tailPoint.PartName);
            Assert.Equal(sn, tailPoint.ProductSerialNumber);
        }
    }

    [Fact]
    public async Task LegacyJsonHashWithoutSerialNumberRemainsIdempotentAfterMigration()
    {
        var input = Input("legacy-json-hash");
        var original = await Submit(input);
        var legacyHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            MachineName = "机台1",
            RequestId = "legacy-json-hash",
            StandardParts = new[]
            {
                new
                {
                    PartName = "件1",
                    Results = new[] { new ItemInput("阈值电流", 1.5m) },
                    Temperature = 25m,
                    TestNest = "LeftA"
                }
            },
            TestedAt = (DateTimeOffset?)null
        })));
        await InScope(async sp =>
        {
            await sp.GetRequiredService<SpcDbContext>().Database.ExecuteSqlRawAsync(
                "UPDATE Tests SET PayloadHash = {0} WHERE Id = {1}", legacyHash, original.Id);
            return true;
        });

        var replay = await Submit(input with { StandardParts = [input.StandardParts[0] with { TestNest = "LeftA" }] });
        Assert.Equal(original.Id, replay.Id);
    }

    [Fact]
    public async Task NewSerialNumberIsPartOfIdempotencyAndDifferentSnConflicts()
    {
        var input = new TestInput("机台1", "new-json-sn", [
            new PartInput("件1", [new ItemInput("阈值电流", 1.5m)], 25, "LeftA", "SN-A")]);
        var first = await Submit(input);
        var replay = await Submit(input);
        Assert.Equal(first.Id, replay.Id);

        var changed = input with
        {
            StandardParts = [input.StandardParts[0] with { SerialNumber = "SN-B" }]
        };
        var error = await Assert.ThrowsAsync<BusinessException>(() => Submit(changed));
        Assert.Equal(409, error.Status);
    }

    [Fact]
    public async Task MaxDateCannotCreateAnUnrepresentableNextDayWindow()
    {
        var error = await Assert.ThrowsAsync<BusinessException>(() => InScope(sp => ChartQuery(sp).QueryAsync(
            ChartRequest(DateOnly.MaxValue))));
        Assert.Equal(400, error.Status);
        Assert.Contains("次日", error.Message);
    }

    [Fact]
    public async Task DatabaseBaselineMatchesFullKeyAndDerivesControlLines()
    {
        var baseline = new ProductDayChartBaseline
        {
            ProductName = "件1",
            TesterName = "机台1",
            SiteName = "测试现场",
            TestNest = "LeftA",
            Temperature = 25,
            Parameter = "阈值电流",
            Unit = "mA",
            CL = 10,
            Sigma = 1,
            MinimumSamples = 1,
            Version = "synthetic-v1",
            Source = "synthetic-test",
            EffectiveFromUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var result = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            db.ProductDayChartBaselines.Add(baseline);
            await db.SaveChangesAsync();
            return await new ProductDayChartBaselineProvider(db).GetAsync(new ProductDayChartBaselineRequest(
                "机台1", "测试现场", "LeftA", 25, "阈值电流", "mA", BaselineDay, "UTC", [10], "件1",
                new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        });

        Assert.Equal(ProductDayChartStatus.Ready, result.Status);
        Assert.Equal(10, result.CL);
        Assert.Equal(1, result.Sigma);
        Assert.Equal(13, result.UCL);
        Assert.Equal(7, result.LCL);
        Assert.Equal(11, result.Upper1Sigma);
        Assert.Equal(9, result.Lower1Sigma);
        Assert.Equal("synthetic-v1", result.Version);
    }

    [Fact]
    public async Task BaselineConflictAndEffectiveSwitchAreExplicit()
    {
        var switchAt = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var result = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            db.ProductDayChartBaselines.AddRange(
                SyntheticBaseline("v1", new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), switchAt),
                SyntheticBaseline("v2", switchAt, null));
            await db.SaveChangesAsync();
            var provider = new ProductDayChartBaselineProvider(db);
            var before = await provider.GetAsync(RequestAt(switchAt.AddTicks(-1)));
            var after = await provider.GetAsync(RequestAt(switchAt));
            return (before, after);
        });

        Assert.Equal("v1", result.before.Version);
        Assert.Equal("v2", result.after.Version);
        Assert.Equal(switchAt, result.after.EffectiveFromUtc);
    }

    [Fact]
    public async Task BaselineMaintenanceRejectsOverlappingVersions()
    {
        await InScope(async sp =>
        {
            var service = new ProductDayChartBaselineService(sp.GetRequiredService<SpcDbContext>(), clock);
            await service.AddAsync(SyntheticBaseline("v1", new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)), "engineer");
            var error = await Assert.ThrowsAsync<BusinessException>(() => service.AddAsync(
                SyntheticBaseline("v2", new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc), null), "engineer"));
            Assert.Equal(409, error.Status);
            return true;
        });
    }

    [Fact]
    public async Task ProductDayQueryUsesFullDayForRulesWhenPageIsSmaller()
    {
        foreach (var value in new[] { 6m, 6m, 6m, 6m, 14m, 14m, 14m, 14m })
        {
            await Submit(Input($"rule-{value}-{clock.Now.Ticks}", value));
            clock.Now = clock.Now.AddMinutes(1);
        }
        var response = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            db.ProductDayChartBaselines.Add(SyntheticBaseline("synthetic-v1",
                new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), null));
            await db.SaveChangesAsync();
            var provider = new ProductDayChartBaselineProvider(db);
            return await new ProductDayChartQuery(db, provider, new ProductDayChartRuleService(provider))
                .QueryAsync(ChartRequest(pageSize: 2, maxPoints: 20_000));
        });

        var group = Assert.Single(response.Groups);
        Assert.Equal(2, group.Points.Count);
        Assert.Equal(10, group.ControlLine.CL);
        Assert.Equal(13, group.ControlLine.UCL);
        Assert.Equal(9, group.ControlLine.Lower1Sigma);
        Assert.Equal(8, group.ValidPointCount);
        Assert.Equal(8, group.Pts!.Sequence);
        Assert.Single(group.Rules.Rule8Hits!);
        Assert.Equal(8, group.Rules.Rule8HitEnd!.Sequence);
        Assert.Equal(10, group.ControlLineSegments!.Single().ControlLine.CL);
    }

    private static ProductDayChartBaseline SyntheticBaseline(string version, DateTime from, DateTime? to)
        => new()
        {
            ProductName = "件1", TesterName = "机台1", SiteName = "测试现场", TestNest = "LeftA",
            Temperature = 25, Parameter = "阈值电流", Unit = "mA", CL = 10, Sigma = 1,
            MinimumSamples = 1, Version = version, Source = "synthetic-test", EffectiveFromUtc = from,
            EffectiveToUtc = to
        };

    private static ProductDayChartBaselineRequest RequestAt(DateTime at)
        => new("机台1", "测试现场", "LeftA", 25, "阈值电流", "mA", BaselineDay, "UTC", [10], "件1", at);

    private sealed class FixedBaselineProvider(ProductDayChartBaselineResult result) : IProductDayChartBaselineProvider
    {
        public Task<ProductDayChartBaselineResult> GetAsync(ProductDayChartBaselineRequest request, CancellationToken ct = default)
            => Task.FromResult(result);
    }
}
