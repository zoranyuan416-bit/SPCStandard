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

    private static ProductDayChartQuery ChartQuery(IServiceProvider sp)
        => sp.GetRequiredService<ProductDayChartQuery>();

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
    public async Task TesterNestTemperatureAndParameterSequencesRemainIndependent()
    {
        await InScope(async sp =>
        {
            var assets = sp.GetRequiredService<AssetService>();
            await assets.SaveTestNestAsync(1, 0, "RightA", true, [25, 50], [], "engineer");
            var db = sp.GetRequiredService<SpcDbContext>();
            var item = new SpcTestItem { Code = "P2", Name = "P2", Unit = "mA" };
            db.TestItems.Add(item);
            await db.SaveChangesAsync();
            var rules = sp.GetRequiredService<RuleService>();
            await rules.SaveItemAsync(1, 1, 2, 3, null, "engineer", 50);
            await rules.SaveItemAsync(1, item.Id, 0, 3, null, "engineer");
            return true;
        });
        await Submit(new TestInput("机台1", "two-dimensions", [
            new PartInput("件1", [new ItemInput("阈值电流", 1.1m), new ItemInput("P2", 0.4m)], 25, "LeftA"),
            new PartInput("件1", [new ItemInput("阈值电流", 1.2m), new ItemInput("P2", 0.5m)], 25, "RightA"),
            new PartInput("件1", [new ItemInput("阈值电流", 2.5m)], 50, "RightA")
        ]));
        await Submit(new TestInput("机台2", "other-tester", [
            new PartInput("件1", [new ItemInput("阈值电流", 1.3m), new ItemInput("P2", 0.6m)], 25, "LeftA")
        ]));
        var response = await InScope(sp => ChartQuery(sp).QueryAsync(ChartRequest(machine: null)));
        Assert.Equal(7, response.Groups.Count);
        Assert.All(response.Groups, x =>
        {
            Assert.Single(x.Points);
            Assert.Equal(1, x.Pts!.Sequence);
            Assert.Equal(ProductDayChartOverallStatus.NotEnoughData, x.Rules.OverallStatus);
        });
        var shared = response.Groups.Where(x => x.Temperature == 25 && x.Parameter == "阈值电流").ToArray();
        Assert.Equal(3, shared.Length);
        Assert.All(shared, x => Assert.Equal(shared[0].ControlLine, x.ControlLine));
        Assert.Equal(3m, Assert.Single(response.Groups, x => x.Temperature == 50).ControlLine.UCL);
        Assert.All(response.Groups.Where(x => x.Parameter == "P2"), x => Assert.Equal(0m, x.ControlLine.LCL));
    }

    [Fact]
    public async Task MissingActualIsRetainedAsNullBreakpoint()
    {
        await Submit(Input("null-value", null));
        var response = await InScope(sp => ChartQuery(sp).QueryAsync(ChartRequest()));
        Assert.Null(Assert.Single(Assert.Single(response.Groups).Points).Value);
    }

    [Theory]
    [InlineData("missing", ProductDayChartStatus.NotConfigured, "未找到")]
    [InlineData("unit", ProductDayChartStatus.InvalidLimits, "单位")]
    [InlineData("inverted", ProductDayChartStatus.InvalidLimits, "上控制限")]
    [InlineData("equal", ProductDayChartStatus.InvalidLimits, "上控制限")]
    [InlineData("identity", ProductDayChartStatus.InvalidLimits, "身份")]
    public async Task InvalidRuleItemDoesNotFallBack(string issue, ProductDayChartStatus status, string reason)
    {
        await Submit(Input("unavailable"));
        var response = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            db.ProductDayChartBaselines.Add(SyntheticBaseline("previous", clock.Now.AddDays(-1).UtcDateTime, null));
            var rule = await db.RuleItems.Include(x => x.TestItem).SingleAsync(x => x.StandardPartId == 1);
            switch (issue)
            {
                case "missing": db.RuleItems.Remove(rule); break;
                case "unit": rule.TestItem.Unit = "MA"; break;
                case "inverted": rule.Upper = rule.Lower - 1; break;
                case "equal": rule.Upper = rule.Lower; break;
                case "identity": await db.Database.ExecuteSqlRawAsync("UPDATE SpcTestResult SET ItemCode = ''"); break;
            }
            await db.SaveChangesAsync();
            var service = new ProductDayChartRuleService(new ProductDayChartBaselineProvider(db));
            return await new ProductDayChartQuery(db, service).QueryAsync(ChartRequest());
        });
        var group = Assert.Single(response.Groups);
        Assert.Equal(status, group.ControlLine.Status);
        Assert.Null(group.ControlLine.UCL);
        Assert.Contains(reason, group.Rules.Message);
        Assert.Equal(ProductDayChartOverallStatus.NotEnoughData, group.Rules.OverallStatus);
        Assert.Equal(1, group.Pts!.Sequence);
    }

    [Theory]
    [InlineData(2026, 2, 28)]
    [InlineData(2028, 2, 29)]
    [InlineData(2026, 4, 30)]
    [InlineData(2026, 12, 31)]
    public async Task CalendarMonthUsesActualMonthLengthAndSiteTimezone(int year, int month, int days)
    {
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            (await db.Sites.SingleAsync()).TimeZoneId = "China Standard Time";
            await db.SaveChangesAsync();
            return true;
        });
        var start = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-8);
        var end = start.AddDays(days);
        await Submit(Input("pre-month"), new SubmissionReceipt(start.AddSeconds(-1), 1));
        var first = await Submit(Input("first-month"), new SubmissionReceipt(start, 2));
        var last = await Submit(Input("last-month") with { TestedAt = end.AddSeconds(-1) }, new SubmissionReceipt(end, 3));
        await Submit(Input("post-month"), new SubmissionReceipt(end, 4));

        var request = ChartRequest(zone: "") with { Date = default, Year = year, Month = month };
        var response = await InScope(sp => ChartQuery(sp).QueryAsync(request));
        Assert.Equal((start, end), (response.FromUtc, response.ToUtcExclusive));
        var points = Assert.Single(response.Groups).Points;
        Assert.Equal(new[] { first.Id, last.Id }, points.Select(x => x.TestId));
        Assert.Equal(ProductDayChartTimeSource.ReceivedAt, points[0].TimeSource);
        Assert.Equal(ProductDayChartTimeSource.TestedAt, points[1].TimeSource);
        Assert.Null(points[0].TestedAt);
        Assert.Equal(end, points[1].ReceivedAt);
        Assert.Equal(end.AddSeconds(-1), points[1].CurveTime);
    }

    [Fact]
    public async Task CalendarMonthConvertsBothBoundariesAcrossDst()
    {
        var response = await InScope(sp => ChartQuery(sp).QueryAsync(ChartRequest(zone: "Eastern Standard Time")
            with { Date = default, Year = 2026, Month = 3 }));
        Assert.Equal(new DateTime(2026, 3, 1, 5, 0, 0, DateTimeKind.Utc), response.FromUtc);
        Assert.Equal(new DateTime(2026, 4, 1, 4, 0, 0, DateTimeKind.Utc), response.ToUtcExclusive);
    }

    [Fact]
    public async Task MonthUsesCrossMonthContextWithoutCountingOrReportingPriorPoints()
    {
        await InScope(async sp =>
        {
            await sp.GetRequiredService<RuleService>().SaveItemAsync(1, 1, 7, 13, null, "engineer");
            return true;
        });
        var january = new DateTime(2026, 1, 12, 8, 0, 0, DateTimeKind.Utc);
        // Nine prior representatives, with empty calendar days between them.
        for (var i = 0; i < 9; i++)
            await Submit(Input($"context-{i}", 6.5m + i / 5m), new SubmissionReceipt(january.AddDays(i * 2), 10 + i));
        var february = new DateTime(2026, 2, 1, 8, 0, 0, DateTimeKind.Utc);
        var first = await Submit(Input("first-target", 8.4m), new SubmissionReceipt(february, 30));
        var second = await Submit(Input("second-target", 8.6m), new SubmissionReceipt(february.AddDays(2), 31));
        await Submit(Input("isolated-tester", 8.7m, machine: "机台2"), new SubmissionReceipt(february.AddDays(4), 32));

        var request = ChartRequest(machine: null, pageSize: 1, maxPoints: 1) with { Date = default, Year = 2026, Month = 2 };
        var response = await InScope(sp => ChartQuery(sp).QueryAsync(request));
        Assert.Equal(new ProductDayChartPaging(1, 1, 3, 1, false, true, null), response.Paging);
        var group = Assert.Single(response.Groups);
        Assert.Equal(first.Id, Assert.Single(group.Points).TestId);
        Assert.Equal(2, group.ValidPointCount);
        Assert.Empty(group.Rules.Rule1Hits!); // The earlier outliers are context only.
        Assert.Equal(ProductDayChartOverallStatus.Triggered, group.Rules.OverallStatus);
        foreach (var hits in new[] { group.Rules.Rule3Hits!, group.Rules.Rule8Hits! })
        {
            Assert.Equal(new[] { 1, 2 }, hits.Select(hit => hit.Sequence));
            Assert.Equal(new[] { first, second }.Select(x => x.Parts.Single().Results.Single().Id), hits.Select(hit => hit.ResultId));
            Assert.All(hits, hit => Assert.InRange(hit.CurveTime, response.FromUtc, response.ToUtcExclusive.AddTicks(-1)));
        }
        Assert.Equal(1, group.Pts!.Sequence);
        Assert.Equal(new DateOnly(2026, 2, 3), group.Pts.LocalDate);
        Assert.Equal(second.Parts.Single().Results.Single().Id, group.Pts.ResultId);
        Assert.Equal(group.Pts, group.Rules.PtsInfo);
        Assert.Equal(ProductDayChartStatus.Calculated, group.Rules.Pts);

        var lastPage = await InScope(sp => ChartQuery(sp).QueryAsync(request with { Page = 3, MaxPoints = 3 }));
        var isolated = Assert.Single(lastPage.Groups);
        Assert.Equal("机台2", isolated.MachineName);
        Assert.Equal(group.ControlLine, isolated.ControlLine);
        Assert.Equal(ProductDayChartOverallStatus.NotEnoughData, isolated.Rules.OverallStatus);
        Assert.Empty(isolated.Rules.Rule8Hits!);

        var daily = await InScope(sp => ChartQuery(sp).QueryAsync(ChartRequest(new DateOnly(2026, 2, 1))));
        var dailyGroup = Assert.Single(daily.Groups);
        Assert.Equal(1, dailyGroup.Pts!.Sequence);
        Assert.Empty(dailyGroup.Rules.Rule8Hits!);
    }

    [Fact]
    public async Task MonthKeepsLastNullAtLocalDayBoundaryAndBreaksTheWindow()
    {
        var utcBoundary = new DateTime(2026, 2, 1, 16, 0, 0, DateTimeKind.Utc);
        await Submit(Input("prior-local-day", 1.8m), new SubmissionReceipt(utcBoundary.AddSeconds(-1), 1));
        await Submit(Input("earlier-receipt", 1.8m) with { TestedAt = utcBoundary }, new SubmissionReceipt(utcBoundary, 2));
        await Submit(Input("earlier-id", 1.8m) with { TestedAt = utcBoundary }, new SubmissionReceipt(utcBoundary.AddSeconds(1), 3));
        var last = await Submit(Input("final-null", null) with { TestedAt = utcBoundary }, new SubmissionReceipt(utcBoundary.AddSeconds(1), 4));
        for (var i = 1; i <= 6; i++)
            await Submit(Input($"following-{i}", 1.8m), new SubmissionReceipt(utcBoundary.AddDays(i), 4 + i));

        var request = ChartRequest(zone: "China Standard Time") with { Date = default, Year = 2026, Month = 2 };
        var response = await InScope(sp => ChartQuery(sp).QueryAsync(request));
        var group = Assert.Single(response.Groups);
        Assert.Equal(8, response.Paging.TotalPoints);
        Assert.Equal(7, group.ValidPointCount);
        Assert.Equal(last.Id, group.Points[1].TestId);
        Assert.Null(group.Points[1].Value);
        Assert.Empty(group.Rules.Rule8Hits!);
        Assert.Equal(ProductDayChartStatus.NotEnoughData, group.Rules.Rule8);
        Assert.Equal(ProductDayChartOverallStatus.NotEnoughData, group.Rules.OverallStatus);

        var daily = await InScope(sp => ChartQuery(sp).QueryAsync(ChartRequest(new DateOnly(2026, 2, 2), zone: "China Standard Time")));
        var day = Assert.Single(daily.Groups);
        Assert.Equal(3, day.Points.Count);
        Assert.Equal(2, day.Pts!.Sequence);
    }

    [Fact]
    public async Task MonthlyPtsUsesLastEffectiveDaysRawOrdinalEvenAfterPagination()
    {
        var at = new DateTime(2026, 2, 8, 16, 0, 0, DateTimeKind.Utc);
        await Submit(Input("earliest-day"), new SubmissionReceipt(at.AddDays(-1), 1));
        await Submit(Input("same-time-a"), new SubmissionReceipt(at, 2));
        await Submit(Input("same-time-null", null), new SubmissionReceipt(at, 3));
        var lastValid = await Submit(Input("same-time-final"), new SubmissionReceipt(at, 4));
        await Submit(Input("final-day-earlier"), new SubmissionReceipt(at.AddDays(1), 5));
        var lastNull = await Submit(Input("final-day-null", null), new SubmissionReceipt(at.AddDays(1).AddSeconds(1), 6));

        var request = ChartRequest(zone: "China Standard Time", pageSize: 1) with { Date = default, Year = 2026, Month = 2 };
        var capped = await InScope(sp => ChartQuery(sp).QueryAsync(request with { MaxPoints = 1 }));
        var lastPage = await InScope(sp => ChartQuery(sp).QueryAsync(request with { Page = 3 }));
        var firstGroup = Assert.Single(capped.Groups);
        var lastGroup = Assert.Single(lastPage.Groups);
        Assert.Equal(firstGroup.Pts, lastGroup.Pts);
        Assert.True(capped.Paging.Truncated);
        Assert.Equal(3, lastPage.Paging.TotalPoints);
        Assert.Equal(2, lastGroup.ValidPointCount);
        Assert.Equal(lastNull.Id, Assert.Single(lastGroup.Points).TestId);
        Assert.Null(lastGroup.Points[0].Value);
        Assert.Equal(3, lastGroup.Pts!.Sequence);
        Assert.Equal(lastValid.Parts.Single().Results.Single().Id, lastGroup.Pts.ResultId);
        Assert.Equal(at, lastGroup.Pts.CurveTime);
        Assert.Equal(new DateOnly(2026, 2, 9), lastGroup.Pts.LocalDate);
    }

    [Fact]
    public async Task MonthlyPtsIsNullWhenOnlyContextOrNonRepresentativePointsAreValid()
    {
        var at = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        await Submit(Input("valid-context", 9m), new SubmissionReceipt(at.AddDays(-1), 1));
        await Submit(Input("month-earlier"), new SubmissionReceipt(at, 2));
        await Submit(Input("month-null", null), new SubmissionReceipt(at.AddSeconds(1), 3));
        var response = await InScope(sp => ChartQuery(sp).QueryAsync(ChartRequest()
            with { Date = default, Year = 2026, Month = 2 }));
        var group = Assert.Single(response.Groups);
        Assert.Null(Assert.Single(group.Points).Value);
        Assert.Equal(0, group.ValidPointCount);
        Assert.Null(group.Pts);
        Assert.Null(group.Rules.PtsInfo);
        Assert.Equal(ProductDayChartStatus.NotEnoughData, group.Rules.Pts);
        Assert.Equal(ProductDayChartOverallStatus.NotEnoughData, group.Rules.OverallStatus);
        Assert.Empty(group.Rules.Rule1Hits!);
    }

    [Fact]
    public async Task CurrentRuleUpdatesHistoricalChartUsingStableIdentityAndKeepsSnapshots()
    {
        await Submit(Input("historical"));
        var request = ChartRequest() with { ProductName = "件1" };
        var before = await InScope(sp => ChartQuery(sp).QueryAsync(request));
        var oldLine = Assert.Single(before.Groups).ControlLine;
        Assert.Equal(2m, oldLine.UCL);
        Assert.Equal(1m / 6m, oldLine.Sigma);

        var after = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            var rule = await db.RuleItems.Include(x => x.StandardPart).Include(x => x.TestItem)
                .SingleAsync(x => x.StandardPartId == 1);
            rule.StandardPart.Name = "改名标准件";
            rule.TestItem.Name = "改名项目";
            rule.Lower = 7m;
            rule.Upper = 13m;
            rule.Target = 11.5m;
            await db.SaveChangesAsync();
            return await ChartQuery(sp).QueryAsync(request);
        });
        var group = Assert.Single(after.Groups);
        var line = group.ControlLine;
        Assert.Equal("RuleItem", line.Source);
        Assert.Equal(oldLine.MatchKey, line.MatchKey);
        Assert.Null(line.Version);
        Assert.Null(line.EffectiveFromUtc);
        Assert.Equal((7m, 13m, 11.5m, 10m, 1m), (line.LCL, line.UCL, line.Target, line.CL, line.Sigma));
        Assert.Equal((9m, 11m, 8m, 12m), (line.Lower1Sigma, line.Upper1Sigma, line.Lower2Sigma, line.Upper2Sigma));
        var point = Assert.Single(group.Points);
        Assert.Equal(("件1", "阈值电流", SpcStatus.Pass), (point.PartName, point.Parameter, point.Result));
        Assert.Equal((1m, 2m, (decimal?)null), (point.Lower, point.Upper, point.Target));
        Assert.Equal(ProductDayChartOverallStatus.Triggered, group.Rules.OverallStatus);
        Assert.Equal(ProductDayChartStatus.NotEnoughData, group.Rules.Rule3);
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

        var monthlyRequest = request with { Date = default, Year = 2026, Month = 1 };
        var monthlyLast = await InScope(sp => ChartQuery(sp).QueryAsync(monthlyRequest));
        var monthlyBeyondLimit = await InScope(sp => ChartQuery(sp).QueryAsync(monthlyRequest with { Page = 2 }));
        Assert.Equal(new ProductDayChartPaging(1, 2_000, 1, 1, false, false, null), monthlyLast.Paging);
        Assert.Empty(monthlyBeyondLimit.Groups);
        var monthlyGroup = Assert.Single(monthlyLast.Groups);
        Assert.Equal("RuleItem", monthlyGroup.ControlLine.Source);
        Assert.Equal(ProductDayChartOverallStatus.NotEnoughData, monthlyGroup.Rules.OverallStatus);
        Assert.Equal(totalPoints, monthlyGroup.Pts!.Sequence);
        Assert.Equal(1, monthlyGroup.ValidPointCount);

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
            await sp.GetRequiredService<RuleService>().SaveItemAsync(1, 1, 7, 13, null, "engineer");
            return await ChartQuery(sp).QueryAsync(ChartRequest(pageSize: 2, maxPoints: 2));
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
        Assert.Equal(ProductDayChartOverallStatus.Triggered, group.Rules.OverallStatus);
        Assert.True(response.Paging.Truncated);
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

}
