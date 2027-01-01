using Microsoft.Extensions.DependencyInjection;
using SPCStandard.Contracts;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public partial class SpcIntegrationTests
{
    [Fact]
    public async Task ReportSnapshotSplitsMultipleResultsFromOneTestByParameterAndUnit()
    {
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            var item = new SpcTestItem { Code = "P2", Name = "第二参数", Unit = "V" };
            db.TestItems.Add(item);
            await db.SaveChangesAsync();
            await sp.GetRequiredService<RuleService>().SaveItemAsync(1, item.Id, 0, 3, null, "engineer");
            return true;
        });

        var test = await Submit(new TestInput("机台1", "multi-result-report", [
            new PartInput("件1", [new ItemInput("阈值电流", 1.5m), new ItemInput("第二参数", 1.2m)])]));

        var snapshot = await InScope(sp => new ProductDayReportSnapshotService(
            ChartQuery(sp), sp.GetRequiredService<TimeProvider>()).BuildAsync(
                ChartRequest(date: DateOnly.FromDateTime(test.ReceivedAt))));

        Assert.Equal(ProductDayReportContracts.SchemaVersion, snapshot.SchemaVersion);
        Assert.Equal(2, snapshot.Cards.Count);
        Assert.Equal(2, snapshot.Summary.TotalPoints);
        Assert.Equal(2, snapshot.Summary.VisiblePoints);
        Assert.Equal(new[] { "第二参数", "阈值电流" }, snapshot.Cards.Select(x => x.Key.Parameter));
        Assert.All(snapshot.Cards, card =>
        {
            var point = Assert.Single(card.Points);
            Assert.Equal(test.Id, point.TestId);
            Assert.Equal(point.Lower, card.Specification.Lower);
            Assert.Equal(point.Upper, card.Specification.Upper);
            Assert.Equal(point.Lower, card.ControlLine.LCL);
            Assert.Equal(point.Upper, card.ControlLine.UCL);
            Assert.Equal(1, card.Rules.ValidPointCount);
            Assert.Equal(ProductDayChartOverallStatus.NotEnoughData, card.Rules.OverallStatus);
        });
    }

    [Fact]
    public async Task EmptyReportSnapshotHasExplicitNoDataSummaryAndQueryMetadata()
    {
        var snapshot = await InScope(sp => new ProductDayReportSnapshotService(
            ChartQuery(sp), sp.GetRequiredService<TimeProvider>()).BuildAsync(
                ChartRequest(new DateOnly(2030, 2, 1))));

        Assert.Empty(snapshot.Cards);
        Assert.Equal(0, snapshot.Summary.TotalPoints);
        Assert.Equal(0, snapshot.Summary.ExportedPoints);
        Assert.Equal(0, snapshot.Summary.VisiblePoints);
        Assert.False(snapshot.Summary.Truncated);
        Assert.Equal(ProductDayReportStatus.NoData, snapshot.Summary.Status);
        Assert.Equal("NoMatchingPoints", snapshot.Summary.NoDataReason);
        Assert.Equal(new DateOnly(2030, 2, 1), snapshot.Query.Date);
        Assert.Equal("UTC", snapshot.Query.RequestTimeZone);
        Assert.Equal(new DateTime(2030, 2, 1), snapshot.Query.FromUtc);
        Assert.Equal(new DateTime(2030, 2, 2), snapshot.Query.ToUtcExclusive);
    }

    [Fact]
    public async Task ReportSnapshotKeepsRuleHitsAndSpecificationSeparate()
    {
        await InScope(async sp =>
        {
            await sp.GetRequiredService<RuleService>().SaveItemAsync(1, 1, 1, 2, null, "engineer");
            return true;
        });
        await Submit(Input("report-pass-a", 1.5m));
        await Submit(Input("report-pass-b", 1.6m));

        var snapshot = await InScope(sp => new ProductDayReportSnapshotService(
            ChartQuery(sp), sp.GetRequiredService<TimeProvider>()).BuildAsync(ChartRequest()));

        var card = Assert.Single(snapshot.Cards);
        Assert.Equal(1m, card.Specification.Lower);
        Assert.Equal(2m, card.Specification.Upper);
        Assert.Equal(1m, card.ControlLine.LCL);
        Assert.Equal(2m, card.ControlLine.UCL);
        Assert.Equal(2, card.Rules.ValidPointCount);
        Assert.Equal(2, card.Rules.Coverage.VisiblePointCount);
        Assert.Equal(new[] { card.Points[0].ResultId, card.Points[1].ResultId },
            card.Points.Select(x => x.ResultId));
    }
}
