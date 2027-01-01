using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Contracts;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Services;

/// <summary>
/// Creates in-memory report files from the ProductDay read model.  It does not
/// read upload artifacts and never writes a temporary report file to disk.
/// </summary>
public sealed class ReportExportService(
    ProductDayChartQuery query,
    AuditService audit,
    SpcDbContext db,
    TimeProvider clock,
    ILogger<ReportExportService> logger)
{
    private static readonly string[] Header =
    [
        "Date", "Year", "Month", "TimeZone", "FromUtc", "ToUtc", "GeneratedAt",
        "TotalPoints", "ExportedPoints", "Truncated", "Product", "SN", "SNStatus",
        "Machine", "Site", "TestNest", "Temperature", "Parameter", "Unit", "TestId",
        "ResultId", "TestNo", "TestedAtLocal", "TestedAtUtc", "DisplayTimeZone", "TimeSource",
        "ReceivedAtUtc", "Value", "ValueStatus", "Target", "SpecificationLower",
        "SpecificationUpper", "CL", "Sigma", "ControlUCL", "ControlLCL", "Upper1Sigma",
        "Lower1Sigma", "Rule1", "Rule3", "Rule8", "PTS", "validPointCount", "OverallStatus",
        "Message", "PointResult", "RuleScope", "Rule1Hit", "Rule3Hit", "Rule8Hit", "PTSSequence",
        "PTSResultId", "PTSLocalDate", "ControlLineStatus", "ControlLineSource", "ControlLineVersion",
        "ControlLineMatchKey", "SegmentFromUtc", "SegmentToUtcExclusive", "SNMappingNote"
    ];

    public async Task<ReportExportResult> ExportProductDayAsync(
        ReportExportRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var startedTimestamp = Stopwatch.GetTimestamp();
        var filterSummary = FilterSummary(request.Query);

        // Audit failures are isolated from report generation.  A failed audit
        // is logged and does not turn a valid download into an opaque 500; the
        // failure itself is represented by the absence of that audit event and
        // the server log entry.
        await TryAuditAsync("ExportStarted", request.Actor, new
        {
            Actor = request.Actor,
            Format = "csv",
            Filters = filterSummary,
            TotalPoints = (int?)null,
            ExportedPoints = (int?)null,
            Truncated = (bool?)null,
            Bytes = 0L,
            DurationMilliseconds = 0L,
            FailureReason = (string?)null
        });

        try
        {
            // This path computes rules against the complete filtered sequence,
            // then applies the hard ProductDay 20,000-point cap.  It never
            // reuses the chart's presentation page/pageSize values.
            var response = await query.QueryForExportAsync(request.Query, ct);
            var generatedAt = clock.GetUtcNow().UtcDateTime;
            var content = BuildCsv(response, generatedAt);
            var elapsed = ElapsedMilliseconds(startedTimestamp);
            var exportedPoints = response.Paging.ReturnedPoints;
            var fileName = FileName(response, generatedAt);
            var serialNumberMappingIssues = response.Groups.SelectMany(x => x.Points)
                .Count(HasSerialNumberMappingIssue);

            await TryAuditAsync("ExportCompleted", request.Actor, new
            {
                Actor = request.Actor,
                Format = "csv",
                Filters = filterSummary,
                FromUtc = response.FromUtc.ToString("O", CultureInfo.InvariantCulture),
                ToUtcExclusive = response.ToUtcExclusive.ToString("O", CultureInfo.InvariantCulture),
                TotalPoints = response.Paging.TotalPoints,
                ExportedPoints = exportedPoints,
                Truncated = response.Paging.Truncated,
                SerialNumberMappingIssues = serialNumberMappingIssues,
                SerialNumberMappingExplanation = serialNumberMappingIssues > 0
                    ? "历史SN快照与SNStatus不一致；导出保留原始投影并在SNMappingNote列说明。"
                    : null,
                Bytes = (long)content.Length,
                DurationMilliseconds = elapsed,
                FailureReason = (string?)null
            });
            return new ReportExportResult(content, fileName, response.Paging.TotalPoints,
                exportedPoints, response.Paging.Truncated, elapsed);
        }
        catch (OperationCanceledException)
        {
            await TryAuditAsync("ExportFailed", request.Actor, new
            {
                Actor = request.Actor,
                Format = "csv",
                Filters = filterSummary,
                TotalPoints = (int?)null,
                ExportedPoints = 0,
                Truncated = false,
                Bytes = 0L,
                DurationMilliseconds = ElapsedMilliseconds(startedTimestamp),
                FailureReason = "Canceled"
            });
            throw;
        }
        catch (BusinessException)
        {
            await TryAuditAsync("ExportFailed", request.Actor, new
            {
                Actor = request.Actor,
                Format = "csv",
                Filters = filterSummary,
                TotalPoints = (int?)null,
                ExportedPoints = 0,
                Truncated = false,
                Bytes = 0L,
                DurationMilliseconds = ElapsedMilliseconds(startedTimestamp),
                FailureReason = "InvalidRequest"
            });
            throw;
        }
        catch (Exception)
        {
            // Deliberately keep implementation/database details out of both
            // the audit record and the API response.
            await TryAuditAsync("ExportFailed", request.Actor, new
            {
                Actor = request.Actor,
                Format = "csv",
                Filters = filterSummary,
                TotalPoints = (int?)null,
                ExportedPoints = 0,
                Truncated = false,
                Bytes = 0L,
                DurationMilliseconds = ElapsedMilliseconds(startedTimestamp),
                FailureReason = "ServerError"
            });
            throw;
        }
    }

    private static byte[] BuildCsv(ProductDayChartResponse response, DateTime generatedAt)
    {
        using var stream = new MemoryStream();
        using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), 16 * 1024,
                   leaveOpen: true))
        {
            WriteRow(writer, Header);
            // The request time zone defines the query window only.  TestedAtLocal
            // is intentionally rendered in the time zone of the running process;
            // keep the request zone visible in the TimeZone metadata column.
            var displayZone = TimeZoneInfo.Local;
            if (response.Paging.ReturnedPoints == 0)
                WriteMetadataRow(writer, response, generatedAt);
            // ProductDay's query order is CurveTime, ReceivedAt, TestId, then
            // ResultId.  Reapply it after attaching group-level rule data so a
            // multi-group export remains a stable point sequence.
            var orderedPoints = response.Groups
                .SelectMany(group => group.Points.Select(point => (Group: group, Point: point)))
                .OrderBy(x => x.Point.CurveTime)
                .ThenBy(x => x.Point.ReceivedAt)
                .ThenBy(x => x.Point.TestId)
                .ThenBy(x => x.Point.ResultId);
            foreach (var entry in orderedPoints)
            {
                var group = entry.Group;
                var segment = group.ControlLineSegments?.FirstOrDefault();
                var point = entry.Point;
                var rule1Hit = group.Rules.Rule1Hits?.Any(x => x.ResultId == point.ResultId) == true;
                var rule3Hit = group.Rules.Rule3Hits?.Any(x => x.ResultId == point.ResultId) == true;
                var rule8Hit = group.Rules.Rule8Hits?.Any(x => x.ResultId == point.ResultId) == true;
                var pts = group.Rules.PtsInfo;
                var groupStatus = group.Rules.OverallStatus.ToString();
                // The summary was evaluated over the complete group before
                // the export cap.  Keep that result visible in truncated
                // files and explain the cap in the message column.
                var reportStatus = groupStatus;
                const string truncationMessage = "导出超过20,000点，结果被截断；规则状态基于完整匹配序列。";
                var message = response.Paging.Truncated
                    ? string.IsNullOrWhiteSpace(point.Message) ? truncationMessage : $"{point.Message}；{truncationMessage}"
                    : string.IsNullOrWhiteSpace(point.Message) ? group.Rules.Message ?? group.ControlLine.Message : point.Message;
                WriteRow(writer,
                [
                    Text(response.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    Number(response.Year), Number(response.Month), Text(response.TimeZoneId),
                    Date(response.FromUtc), Date(response.ToUtcExclusive), Date(generatedAt),
                    Number(response.Paging.TotalPoints), Number(response.Paging.ReturnedPoints),
                    Text(response.Paging.Truncated ? "true" : "false"), Text(group.ProductName),
                    Text(point.ProductSerialNumber), Text(point.SerialNumberStatus.ToString()),
                    Text(point.MachineName), Text(point.SiteName), Text(point.TestNest), Number(point.Temperature),
                    Text(point.Parameter), Text(point.Unit), Number(point.TestId), Number(point.ResultId),
                    Text(point.TestNo), LocalTestedAt(point.TestedAt, displayZone), Date(point.TestedAt),
                    Text(displayZone.Id), Text(point.TimeSource.ToString()), Date(point.ReceivedAt),
                    Number(point.Value), Text(point.Value.HasValue ? "Present" : "Missing"), Number(point.Target),
                    Number(point.Lower), Number(point.Upper), Number(group.ControlLine.CL), Number(group.ControlLine.Sigma),
                    Number(group.ControlLine.UCL), Number(group.ControlLine.LCL), Number(group.ControlLine.Upper1Sigma),
                    Number(group.ControlLine.Lower1Sigma), Text(group.Rules.Rule1.ToString()), Text(group.Rules.Rule3.ToString()),
                    Text(group.Rules.Rule8.ToString()), Text(group.Rules.Pts.ToString()), Number(group.Rules.ValidPointCount),
                    Text(reportStatus), Text(message), Text(point.Result.ToString()), Text("Group (repeated per point)"),
                    Text(rule1Hit ? "true" : "false"), Text(rule3Hit ? "true" : "false"), Text(rule8Hit ? "true" : "false"),
                    Number(pts?.Sequence), Number(pts?.ResultId), Text(pts?.LocalDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    Text(group.ControlLine.Status.ToString()), Text(group.ControlLine.Source), Text(group.ControlLine.Version),
                    Text(group.ControlLine.MatchKey), Date(segment?.FromUtc), Date(segment?.ToUtcExclusive),
                    Text(SerialNumberMappingNote(point))
                ]);
            }
            writer.Flush();
        }
        return stream.ToArray();
    }

    private static void WriteMetadataRow(TextWriter writer, ProductDayChartResponse response, DateTime generatedAt)
    {
        var values = new string?[Header.Length];
        values[0] = Text(response.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        values[1] = Number(response.Year);
        values[2] = Number(response.Month);
        values[3] = Text(response.TimeZoneId);
        values[4] = Date(response.FromUtc);
        values[5] = Date(response.ToUtcExclusive);
        values[6] = Date(generatedAt);
        values[7] = Number(response.Paging.TotalPoints);
        values[8] = Number(response.Paging.ReturnedPoints);
        values[9] = Text(response.Paging.Truncated ? "true" : "false");
        values[10] = Text(response.ProductName);
        values[44] = Text("无匹配点；此行为仅包含导出元数据。");
        values[45] = Text("Metadata");
        WriteRow(writer, values);
    }

    private async Task TryAuditAsync(string action, string actor, object details)
    {
        try
        {
            audit.Add(actor, action, details);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            foreach (var entry in db.ChangeTracker.Entries<AuditLog>().Where(x => x.State == EntityState.Added))
                entry.State = EntityState.Detached;
            logger.LogError(ex, "Report export audit event {Action} could not be persisted.", action);
        }
    }

    private static object FilterSummary(ProductDayChartQueryRequest request) => new
    {
        Date = request.Date == default ? null : request.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        request.Year,
        request.Month,
        ProductName = NormalizeFilter(request.ProductName),
        SN = NormalizeFilter(request.ProductSerialNumber),
        Tester = NormalizeFilter(request.MachineName),
        TimeZone = NormalizeFilter(request.TimeZoneId),
        MaxPoints = ProductDayChartContracts.MaxPoints
    };

    private static string? NormalizeFilter(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string FileName(ProductDayChartResponse response, DateTime generatedAt)
    {
        var scope = response.Year.HasValue && response.Month.HasValue
            ? $"{response.Year.Value:D4}-{response.Month.Value:D2}"
            : response.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return $"product-day-{scope}-{generatedAt:yyyyMMddTHHmmssZ}.csv";
    }

    private static long ElapsedMilliseconds(long start) => (long)Math.Max(0, Stopwatch.GetElapsedTime(start).TotalMilliseconds);

    private static string? Number(object? value)
        => value is IFormattable formattable
            ? formattable.ToString(null, CultureInfo.InvariantCulture)
            : value?.ToString();

    private static string? Date(DateTime? value)
        => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture) : null;

    private static string? LocalTestedAt(DateTime? testedAt, TimeZoneInfo zone)
        => testedAt.HasValue ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(testedAt.Value, DateTimeKind.Utc), zone)
            .ToString("O", CultureInfo.InvariantCulture) : null;

    private static string? Text(string? value)
    {
        if (value is null) return null;
        var firstNonWhitespace = value.TrimStart(' ', '\t', '\r', '\n');
        return firstNonWhitespace.Length > 0 && firstNonWhitespace[0] is '=' or '+' or '-' or '@'
            ? "'" + value : value;
    }

    private static bool HasSerialNumberMappingIssue(ProductDayChartPoint point)
        => SerialNumberMappingNote(point) is not null;

    private static string? SerialNumberMappingNote(ProductDayChartPoint point)
    {
        var hasSnapshot = !string.IsNullOrWhiteSpace(point.ProductSerialNumber);
        if (point.SerialNumberStatus == ProductSerialNumberStatus.Present && !hasSnapshot)
            return "Present状态但历史SN快照为空；原始状态已保留。";
        if (point.SerialNumberStatus != ProductSerialNumberStatus.Present && hasSnapshot)
            return $"历史SN快照为{point.SerialNumberStatus}状态但含值；原始快照已保留。";
        return null;
    }

    private static void WriteRow(TextWriter writer, IEnumerable<string?> values)
    {
        var first = true;
        foreach (var value in values)
        {
            if (!first) writer.Write(',');
            first = false;
            if (value is null) continue;
            if (value.IndexOfAny([',', '"', '\r', '\n']) >= 0)
                writer.Write('"' + value.Replace("\"", "\"\"") + '"');
            else writer.Write(value);
        }
        writer.Write("\r\n");
    }
}
