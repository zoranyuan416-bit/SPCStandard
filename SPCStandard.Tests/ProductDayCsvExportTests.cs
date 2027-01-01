using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SPCStandard.Contracts;
using SPCStandard.Data;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public partial class SpcIntegrationTests
{
    [Fact]
    public async Task ProductDayXlsxOpensAndUsesTheSameSnapshotCountsAsCsv()
    {
        var test = await Submit(Input("xlsx-export"));
        var request = new ReportExportRequest(new ProductDayChartQueryRequest(
            "SN-001", "机台1", DateOnly.FromDateTime(test.ReceivedAt), "UTC"), "operator");
        var result = await InScope(async sp =>
        {
            var service = sp.GetRequiredService<ReportExportService>();
            var csv = await service.ExportProductDayAsync(request);
            var xlsx = await service.ExportProductDayXlsxAsync(request);
            return (csv, xlsx);
        });

        Assert.EndsWith(".xlsx", result.xlsx.FileName, StringComparison.Ordinal);
        Assert.Equal(result.csv.TotalPoints, result.xlsx.TotalPoints);
        Assert.Equal(result.csv.ExportedPoints, result.xlsx.ExportedPoints);
        using var workbook = new XLWorkbook(new MemoryStream(result.xlsx.Content));
        Assert.Equal(new[] { "Summary", "Cards", "ControlLimits", "Points", "RuleHits", "QueryMetadata" },
            workbook.Worksheets.Select(x => x.Name).ToArray());
        Assert.Equal("ResultId", workbook.Worksheet("Points").Cell(1, 10).GetString());
        Assert.Equal("Rule", workbook.Worksheet("RuleHits").Cell(1, 6).GetString());
    }

    [Fact]
    public async Task ProductDayExportUsesEachPointProductWhenProductFilterIsOmitted()
    {
        var partId = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            var batch = await db.Batches.SingleAsync();
            var part = new StandardPart { Code = "STD-003", Name = "件3", BatchId = batch.Id };
            db.Parts.Add(part);
            await db.SaveChangesAsync();
            await sp.GetRequiredService<RuleService>().SaveItemAsync(part.Id, 1, 5, 6, null, "engineer");
            return part.Id;
        });

        var test = await Submit(new TestInput("机台1", "three-products", [
            new PartInput("件1", [new ItemInput("阈值电流", 1.5m)]),
            new PartInput("件2", [new ItemInput("阈值电流", 3.5m)]),
            new PartInput("件3", [new ItemInput("阈值电流", 5.5m)])
        ]));
        Assert.True(partId > 0);

        var result = await Export(DateOnly.FromDateTime(test.ReceivedAt), sn: null);
        Assert.Equal(3, result.ExportedPoints);
        var lines = Encoding.UTF8.GetString(result.Content).TrimEnd('\r', '\n').Split("\r\n");
        var header = ParseCsvLine(lines[0]);
        var productIndex = Array.IndexOf(header, "Product");
        Assert.Equal(new[] { "件1", "件2", "件3" }, lines.Skip(1)
            .Select(ParseCsvLine).Select(row => row[productIndex]).ToArray());
    }

    [Fact]
    public async Task ProductDayExportUsesFullSequenceAndHardCapAtAllBoundaries()
    {
        var cases = new[]
        {
            (Date: new DateOnly(2026, 1, 1), Count: 19_999, ExpectedExported: 19_999, Truncated: false),
            (Date: new DateOnly(2026, 1, 2), Count: 20_000, ExpectedExported: 20_000, Truncated: false),
            (Date: new DateOnly(2026, 1, 3), Count: 20_001, ExpectedExported: 20_000, Truncated: true)
        };
        var seeds = new List<(DateOnly Date, long PartTestId)>();
        foreach (var item in cases)
        {
            var test = await Submit(Input($"export-{item.Date:yyyyMMdd}"), new SubmissionReceipt(
                item.Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), item.Count));
            seeds.Add((item.Date, test.Parts.Single().Id));
        }

        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            foreach (var item in cases)
            {
                var seed = seeds.Single(x => x.Date == item.Date);
                var rows = Enumerable.Range(1, item.Count - 1).Select(index => new SpcTestResult
                {
                    PartTestId = seed.PartTestId,
                    ItemCode = "ITH",
                    ItemName = "阈值电流",
                    Unit = "mA",
                    Actual = item.Count == 20_001 && index >= item.Count - 2 ? 9m : 1.5m,
                    Lower = 1,
                    Upper = 2,
                    Result = item.Count == 20_001 && index >= item.Count - 2 ? SpcStatus.Fail : SpcStatus.Pass,
                    Message = "export-boundary"
                });
                await db.Set<SpcTestResult>().AddRangeAsync(rows);
            }
            await db.SaveChangesAsync();
            return true;
        });

        foreach (var item in cases)
        {
            var result = await Export(item.Date);
            Assert.Equal(item.Count, result.TotalPoints);
            Assert.Equal(item.ExpectedExported, result.ExportedPoints);
            Assert.Equal(item.Truncated, result.Truncated);

            var lines = Encoding.UTF8.GetString(result.Content).TrimEnd('\r', '\n').Split("\r\n");
            Assert.Equal(item.ExpectedExported + 1, lines.Length);
            Assert.All(lines.Skip(1), line => Assert.Contains($",{item.Count},", line));

            if (item.Truncated)
            {
                // The last two outliers are outside the cap.  Their Rule 1 hit
                // still changes the full-sequence status on every exported row.
                var header = ParseCsvLine(lines[0]);
                var statusIndex = Array.IndexOf(header, "OverallStatus");
                Assert.True(statusIndex >= 0);
                Assert.Equal("Triggered", ParseCsvLine(lines[1])[statusIndex]);
            }
        }
    }

    [Fact]
    public async Task ProductDayExportWritesExplicitZeroMetadataAndRetainsSnMismatch()
    {
        var empty = await Export(new DateOnly(2026, 2, 1), sn: "DOES-NOT-EXIST");
        Assert.Equal((0, 0, false), (empty.TotalPoints, empty.ExportedPoints, empty.Truncated));
        var emptyLines = Encoding.UTF8.GetString(empty.Content).TrimEnd('\r', '\n').Split("\r\n");
        var emptyHeader = ParseCsvLine(emptyLines[0]);
        var emptyMetadata = ParseCsvLine(emptyLines[1]);
        Assert.Equal("0", emptyMetadata[Array.IndexOf(emptyHeader, "TotalPoints")]);
        Assert.Equal("0", emptyMetadata[Array.IndexOf(emptyHeader, "ExportedPoints")]);
        Assert.Equal("false", emptyMetadata[Array.IndexOf(emptyHeader, "Truncated")]);
        Assert.Equal("Metadata", emptyMetadata[Array.IndexOf(emptyHeader, "PointResult")]);

        var test = await Submit(Input("sn-mismatch"));
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<SpcDbContext>();
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE SpcStandardPartTest SET SerialNumberSnapshot = {0}, SerialNumberStatus = {1} WHERE Id = {2}",
                "SN-HISTORICAL", (int)ProductSerialNumberStatus.Missing, test.Parts.Single().Id);
            return true;
        });

        var mismatch = await Export(DateOnly.FromDateTime(test.ReceivedAt), sn: null);
        var lines = Encoding.UTF8.GetString(mismatch.Content).TrimEnd('\r', '\n').Split("\r\n");
        var header = ParseCsvLine(lines[0]);
        var values = ParseCsvLine(lines[1]);
        Assert.Equal("件1", values[Array.IndexOf(header, "Product")]);
        Assert.Equal("SN-HISTORICAL", values[Array.IndexOf(header, "SN")]);
        Assert.Equal("Missing", values[Array.IndexOf(header, "SNStatus")]);
        Assert.Contains("历史SN快照", values[Array.IndexOf(header, "SNMappingNote")]);
    }

    [Fact]
    public async Task ProductDayExportKeepsProcessLocalDisplayAcrossCrossYearRequestTimeZones()
    {
        var testedAtUtc = new DateTime(2026, 1, 1, 0, 30, 0, DateTimeKind.Utc);
        var receivedAtUtc = testedAtUtc.AddMinutes(1);
        await Submit(Input("cross-year-time-zone") with { TestedAt = new DateTimeOffset(testedAtUtc) },
            new SubmissionReceipt(receivedAtUtc, 301));

        var cases = new[]
        {
            (Zone: "China Standard Time", Date: new DateOnly(2026, 1, 1),
                FromUtc: new DateTime(2025, 12, 31, 16, 0, 0, DateTimeKind.Utc),
                ToUtc: new DateTime(2026, 1, 1, 16, 0, 0, DateTimeKind.Utc)),
            (Zone: "UTC", Date: new DateOnly(2026, 1, 1),
                FromUtc: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                ToUtc: new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc)),
            (Zone: "Eastern Standard Time", Date: new DateOnly(2025, 12, 31),
                FromUtc: new DateTime(2025, 12, 31, 5, 0, 0, DateTimeKind.Utc),
                ToUtc: new DateTime(2026, 1, 1, 5, 0, 0, DateTimeKind.Utc))
        };

        foreach (var item in cases)
        {
            var result = await Export(item.Date, zone: item.Zone);
            Assert.Equal((1, 1, false), (result.TotalPoints, result.ExportedPoints, result.Truncated));
            var row = CsvDataRow(result);
            Assert.Equal("件1", row["Product"]);
            Assert.Equal("SN-001", row["SN"]);
            Assert.Equal("机台1", row["Machine"]);
            Assert.Equal("测试现场", row["Site"]);
            Assert.Equal(item.Zone, row["TimeZone"]);
            Assert.Equal(ToUtcText(item.FromUtc), row["FromUtc"]);
            Assert.Equal(ToUtcText(item.ToUtc), row["ToUtc"]);
            Assert.Equal(ToUtcText(testedAtUtc), row["TestedAtUtc"]);
            Assert.Equal(ToUtcText(receivedAtUtc), row["ReceivedAtUtc"]);
            Assert.Equal(ProductDayChartTimeSource.TestedAt.ToString(), row["TimeSource"]);
            Assert.Equal(TimeZoneInfo.Local.Id, row["DisplayTimeZone"]);
            Assert.Equal(LocalText(testedAtUtc), row["TestedAtLocal"]);
        }
    }

    [Fact]
    public async Task ProductDayExportKeepsProcessLocalDisplayAcrossNewYorkDstBoundaries()
    {
        var springTestedAt = new DateTime(2026, 3, 8, 6, 30, 0, DateTimeKind.Utc);
        var springReceivedAt = springTestedAt.AddMinutes(1);
        var fallTestedAt = new DateTime(2026, 11, 1, 5, 30, 0, DateTimeKind.Utc);
        var fallReceivedAt = fallTestedAt.AddMinutes(1);
        await Submit(Input("dst-spring") with { TestedAt = new DateTimeOffset(springTestedAt) },
            new SubmissionReceipt(springReceivedAt, 302));
        await Submit(Input("dst-fall") with { TestedAt = new DateTimeOffset(fallTestedAt) },
            new SubmissionReceipt(fallReceivedAt, 303));

        var cases = new[]
        {
            (Date: new DateOnly(2026, 3, 8), TestedAt: springTestedAt, ReceivedAt: springReceivedAt,
                FromUtc: new DateTime(2026, 3, 8, 5, 0, 0, DateTimeKind.Utc),
                ToUtc: new DateTime(2026, 3, 9, 4, 0, 0, DateTimeKind.Utc)),
            (Date: new DateOnly(2026, 11, 1), TestedAt: fallTestedAt, ReceivedAt: fallReceivedAt,
                FromUtc: new DateTime(2026, 11, 1, 4, 0, 0, DateTimeKind.Utc),
                ToUtc: new DateTime(2026, 11, 2, 5, 0, 0, DateTimeKind.Utc))
        };

        foreach (var item in cases)
        {
            var result = await Export(item.Date, zone: "Eastern Standard Time");
            Assert.Equal((1, 1, false), (result.TotalPoints, result.ExportedPoints, result.Truncated));
            var row = CsvDataRow(result);
            Assert.Equal("测试现场", row["Site"]);
            Assert.Equal("Eastern Standard Time", row["TimeZone"]);
            Assert.Equal(ToUtcText(item.FromUtc), row["FromUtc"]);
            Assert.Equal(ToUtcText(item.ToUtc), row["ToUtc"]);
            Assert.Equal(ToUtcText(item.TestedAt), row["TestedAtUtc"]);
            Assert.Equal(ToUtcText(item.ReceivedAt), row["ReceivedAtUtc"]);
            Assert.Equal(ProductDayChartTimeSource.TestedAt.ToString(), row["TimeSource"]);
            Assert.Equal(TimeZoneInfo.Local.Id, row["DisplayTimeZone"]);
            Assert.Equal(LocalText(item.TestedAt), row["TestedAtLocal"]);
        }
    }

    private Task<ReportExportResult> Export(DateOnly date, string? sn = "SN-001", string zone = "UTC")
        => InScope(sp => sp.GetRequiredService<ReportExportService>().ExportProductDayAsync(
            new ReportExportRequest(new ProductDayChartQueryRequest(
                sn, "机台1", date, zone), "operator")));

    private static Dictionary<string, string> CsvDataRow(ReportExportResult result)
    {
        var lines = Encoding.UTF8.GetString(result.Content).TrimEnd('\r', '\n').Split("\r\n");
        var header = ParseCsvLine(lines[0]);
        var values = ParseCsvLine(Assert.Single(lines.Skip(1)));
        Assert.Equal(header.Length, values.Length);
        return header.Select((name, index) => (name, Value: values[index]))
            .ToDictionary(x => x.name, x => x.Value);
    }

    private static string ToUtcText(DateTime value)
        => DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);

    private static string LocalText(DateTime utc)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZoneInfo.Local)
            .ToString("O", CultureInfo.InvariantCulture);

    private static string[] ParseCsvLine(string line)
    {
        var values = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var current = line[i];
            if (current == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                    value.Append(line[++i]);
                else
                    quoted = !quoted;
            }
            else if (current == ',' && !quoted)
            {
                values.Add(value.ToString());
                value.Clear();
            }
            else
                value.Append(current);
        }
        values.Add(value.ToString());
        return values.ToArray();
    }
}
