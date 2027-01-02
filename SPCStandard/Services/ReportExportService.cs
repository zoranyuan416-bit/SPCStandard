using System.Diagnostics;
using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Contracts;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Services;

/// <summary>
/// Writes ProductDay downloads from one immutable report snapshot.  The query,
/// rule evaluation and normalization are owned by ProductDayReportSnapshotService;
/// format writers only project that snapshot and never access the database.
/// </summary>
public sealed class ReportExportService(
    ProductDayChartQuery query,
    AuditService audit,
    SpcDbContext db,
    TimeProvider clock,
    ILogger<ReportExportService> logger,
    ProductDayReportSnapshotService? snapshots = null)
{
    private static readonly string[] CsvHeader =
    [
        "Date", "Year", "Month", "TimeZone", "FromUtc", "ToUtc", "GeneratedAt",
        "TotalPoints", "ExportedPoints", "Truncated", "VisiblePoints", "Product", "SN", "SNStatus",
        "Machine", "Site", "TestNest", "Temperature", "Parameter", "Unit", "TestId", "ResultId", "TestNo",
        "CurveTimeUtc", "CurveTimeDisplay", "TestedAtLocal", "TestedAtUtc", "ReceivedAtUtc", "DisplayTimeZone", "TimeSource",
        "Value", "ValueStatus", "Result", "SpecificationTarget", "SpecificationLower", "SpecificationUpper",
        "CL", "Sigma", "ControlUCL", "ControlLCL", "Upper1Sigma", "Lower1Sigma", "Upper2Sigma", "Lower2Sigma",
        "Rule1", "Rule3", "Rule8", "PTS", "ValidPointCount", "OverallStatus", "Message", "PointResult",
        "RuleScope", "Rule1Hit", "Rule3Hit", "Rule8Hit", "PTSSequence", "PTSResultId", "PTSLocalDate",
        "ControlLineStatus", "ControlLineSource", "ControlLineVersion", "ControlLineMatchKey",
        "SegmentFromUtc", "SegmentToUtcExclusive", "SNMappingNote"
    ];

    public async Task<ReportExportResult> ExportProductDayAsync(
        ReportExportRequest request, CancellationToken ct = default)
        => await ExportAsync(request, "csv", ct);

    public async Task<ReportExportResult> ExportProductDayXlsxAsync(
        ReportExportRequest request, CancellationToken ct = default)
        => await ExportAsync(request, "xlsx", ct);

    private async Task<ReportExportResult> ExportAsync(
        ReportExportRequest request, string format, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var started = Stopwatch.GetTimestamp();
        var filterSummary = FilterSummary(request.Query);
        await TryAuditAsync("ExportStarted", request.Actor, new
        {
            Actor = request.Actor, Format = format, Filters = filterSummary,
            TotalPoints = (int?)null, ExportedPoints = (int?)null, Truncated = (bool?)null,
            Bytes = 0L, DurationMilliseconds = 0L, FailureReason = (string?)null
        });
        try
        {
            var snapshotService = snapshots ?? new ProductDayReportSnapshotService(query, clock);
            var snapshot = await snapshotService.BuildAsync(request.Query, ct);
            var content = format == "xlsx" ? BuildXlsx(snapshot) : BuildCsv(snapshot);
            var elapsed = ElapsedMilliseconds(started);
            var result = new ReportExportResult(content, FileName(snapshot, format),
                snapshot.Summary.TotalPoints, snapshot.Summary.ExportedPoints,
                snapshot.Summary.Truncated, elapsed);
            await TryAuditAsync("ExportCompleted", request.Actor, new
            {
                Actor = request.Actor, Format = format, Filters = filterSummary,
                FromUtc = snapshot.Query.FromUtc.ToString("O", CultureInfo.InvariantCulture),
                ToUtcExclusive = snapshot.Query.ToUtcExclusive.ToString("O", CultureInfo.InvariantCulture),
                TotalPoints = result.TotalPoints, ExportedPoints = result.ExportedPoints,
                Truncated = result.Truncated, Bytes = (long)content.Length,
                DurationMilliseconds = elapsed, FailureReason = (string?)null
            });
            return result;
        }
        catch (OperationCanceledException)
        {
            await AuditFailure(request, format, filterSummary, started, "Canceled");
            throw;
        }
        catch (BusinessException)
        {
            await AuditFailure(request, format, filterSummary, started, "InvalidRequest");
            throw;
        }
        catch
        {
            await AuditFailure(request, format, filterSummary, started, "ServerError");
            throw;
        }
    }

    private async Task AuditFailure(ReportExportRequest request, string format, object filters,
        long started, string reason)
        => await TryAuditAsync("ExportFailed", request.Actor, new
        {
            Actor = request.Actor, Format = format, Filters = filters, TotalPoints = (int?)null,
            ExportedPoints = 0, Truncated = false, Bytes = 0L,
            DurationMilliseconds = ElapsedMilliseconds(started), FailureReason = reason
        });

    private static byte[] BuildCsv(ProductDayReportSnapshot snapshot)
    {
        using var stream = new MemoryStream();
        using (var writer = new StreamWriter(stream, new UTF8Encoding(true), 16 * 1024, leaveOpen: true))
        {
            WriteRow(writer, CsvHeader);
            var points = snapshot.Cards.SelectMany(card => card.Points.Select(point => (card, point)))
                .OrderBy(x => x.point.CurveTime).ThenBy(x => x.point.ReceivedAt)
                .ThenBy(x => x.point.TestId).ThenBy(x => x.point.ResultId).ToArray();
            if (points.Length == 0)
                WriteRow(writer, EmptyCsvRow(snapshot));
            foreach (var (card, point) in points)
                WriteRow(writer, CsvRow(snapshot, card, point));
            writer.Flush();
        }
        return stream.ToArray();
    }

    private static string?[] EmptyCsvRow(ProductDayReportSnapshot snapshot)
    {
        var row = new string?[CsvHeader.Length];
        row[0] = Text(snapshot.Query.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        row[1] = Number(snapshot.Query.Year); row[2] = Number(snapshot.Query.Month);
        row[3] = Text(snapshot.Query.RequestTimeZone); row[4] = Date(snapshot.Query.FromUtc);
        row[5] = Date(snapshot.Query.ToUtcExclusive); row[6] = Date(snapshot.Query.GeneratedAtUtc);
        row[7] = Number(snapshot.Summary.TotalPoints); row[8] = Number(snapshot.Summary.ExportedPoints);
        row[9] = Text(snapshot.Summary.Truncated ? "true" : "false"); row[10] = Number(snapshot.Summary.VisiblePoints);
        row[Array.IndexOf(CsvHeader, "OverallStatus")] = Text(snapshot.Summary.Status.ToString());
        row[Array.IndexOf(CsvHeader, "PointResult")] = Text("Metadata");
        row[Array.IndexOf(CsvHeader, "RuleScope")] = Text("Report");
        row[Array.IndexOf(CsvHeader, "SNMappingNote")] = Text(snapshot.Summary.NoDataReason);
        return row;
    }

    private static string?[] CsvRow(ProductDayReportSnapshot snapshot, ProductDayReportCard card,
        ProductDayChartPoint point)
    {
        var rules = card.Rules;
        var line = card.ControlLine;
        var hit1 = rules.Rule1Hits.Any(x => x.ResultId == point.ResultId);
        var hit3 = rules.Rule3Hits.Any(x => x.ResultId == point.ResultId);
        var hit8 = rules.Rule8Hits.Any(x => x.ResultId == point.ResultId);
        var segment = card.ControlSegments.FirstOrDefault(x => point.CurveTime >= x.FromUtc &&
            (!x.ToUtcExclusive.HasValue || point.CurveTime < x.ToUtcExclusive.Value)) ?? card.ControlSegments.FirstOrDefault();
        // ProductDay CSV historically uses the process display zone.  Keep it
        // deterministic within this request and expose the chosen zone column.
        var zone = TimeZoneInfo.Local;
        var message = snapshot.Summary.Truncated
            ? JoinMessage(point.Message, "导出超过20,000点，结果被截断；规则状态基于完整匹配序列。")
            : point.Message ?? rules.Message ?? line.Message;
        return
        [
            Text(snapshot.Query.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), Number(snapshot.Query.Year),
            Number(snapshot.Query.Month), Text(snapshot.Query.RequestTimeZone), Date(snapshot.Query.FromUtc),
            Date(snapshot.Query.ToUtcExclusive), Date(snapshot.Query.GeneratedAtUtc), Number(snapshot.Summary.TotalPoints),
            Number(snapshot.Summary.ExportedPoints), Text(snapshot.Summary.Truncated ? "true" : "false"), Number(snapshot.Summary.VisiblePoints),
            Text(card.Key.Product), Text(point.ProductSerialNumber), Text(point.SerialNumberStatus.ToString()),
            Text(point.MachineName), Text(point.SiteName), Text(point.TestNest), Number(point.Temperature), Text(point.Parameter),
            Text(point.Unit), Number(point.TestId), Number(point.ResultId), Text(point.TestNo), Date(point.CurveTime),
            Display(point.CurveTime, zone), Display(point.TestedAt, zone), Date(point.TestedAt), Date(point.ReceivedAt), Text(zone.Id), Text(point.TimeSource.ToString()),
            Number(point.Value), Text(point.Value.HasValue ? "Present" : "Missing"), Text(point.Result.ToString()),
            Number(card.Specification.Target), Number(card.Specification.Lower), Number(card.Specification.Upper), Number(line.CL),
            Number(line.Sigma), Number(line.UCL), Number(line.LCL), Number(line.Upper1Sigma), Number(line.Lower1Sigma),
            Number(line.Upper2Sigma), Number(line.Lower2Sigma), Text(rules.Rule1.ToString()), Text(rules.Rule3.ToString()),
            Text(rules.Rule8.ToString()), Text(rules.Pts.ToString()), Number(rules.ValidPointCount), Text(rules.OverallStatus.ToString()),
            Text(message), Text(point.Result.ToString()), Text("Group (repeated per point)"), Text(hit1 ? "true" : "false"),
            Text(hit3 ? "true" : "false"), Text(hit8 ? "true" : "false"), Number(rules.PtsInfo?.Sequence),
            Number(rules.PtsInfo?.ResultId), Text(rules.PtsInfo?.LocalDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            Text(line.Status.ToString()), Text(line.Source), Text(line.Version), Text(line.MatchKey),
            Date(segment?.FromUtc), Date(segment?.ToUtcExclusive), Text(SerialNumberMappingNote(point))
        ];
    }

    private static byte[] BuildXlsx(ProductDayReportSnapshot snapshot)
    {
        using var workbook = new XLWorkbook();
        AddSummary(workbook, snapshot);
        AddCards(workbook, snapshot);
        AddControlLimits(workbook, snapshot);
        AddPoints(workbook, snapshot);
        AddRuleHits(workbook, snapshot);
        AddMetadata(workbook, snapshot);
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void AddSummary(XLWorkbook workbook, ProductDayReportSnapshot snapshot)
    {
        var sheet = workbook.Worksheets.Add("Summary");
        var rows = new List<(string Key, string? Value)>
        {
            ("SchemaVersion", snapshot.SchemaVersion), ("Date", snapshot.Query.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("Year", Number(snapshot.Query.Year)), ("Month", Number(snapshot.Query.Month)),
            ("RequestTimeZone", snapshot.Query.RequestTimeZone), ("DisplayTimeZone", snapshot.Query.DisplayTimeZone),
            ("SiteTimeZone", snapshot.Query.SiteTimeZone), ("FromUtc", Date(snapshot.Query.FromUtc)),
            ("ToUtcExclusive", Date(snapshot.Query.ToUtcExclusive)), ("GeneratedAtUtc", Date(snapshot.Query.GeneratedAtUtc)),
            ("TotalPoints", Number(snapshot.Summary.TotalPoints)), ("ExportedPoints", Number(snapshot.Summary.ExportedPoints)),
            ("VisiblePoints", Number(snapshot.Summary.VisiblePoints)), ("Truncated", snapshot.Summary.Truncated ? "true" : "false"),
            ("CardCount", Number(snapshot.Summary.CardCount)), ("GroupCount", Number(snapshot.Summary.GroupCount)),
            ("ParameterCount", Number(snapshot.Summary.ParameterCount)), ("Status", snapshot.Summary.Status.ToString()),
            ("NoDataReason", snapshot.Summary.NoDataReason), ("Products", string.Join(", ", snapshot.Summary.Products)),
            ("Testers", string.Join(", ", snapshot.Summary.Testers)), ("Sites", string.Join(", ", snapshot.Summary.Sites)),
            ("TestNests", string.Join(", ", snapshot.Summary.TestNests)), ("Parameters", string.Join(", ", snapshot.Summary.Parameters)),
            ("Units", string.Join(", ", snapshot.Summary.Units))
        };
        WriteKeyValueSheet(sheet, rows);
    }

    private static void AddCards(XLWorkbook workbook, ProductDayReportSnapshot snapshot)
    {
        var sheet = workbook.Worksheets.Add("Cards");
        var headers = new[] { "Product", "Machine", "Site", "Nest", "Temperature", "Parameter", "Unit",
            "SpecificationLower", "SpecificationTarget", "SpecificationUpper", "ControlStatus", "LCL", "CL", "UCL", "Sigma",
            "Upper1Sigma", "Lower1Sigma", "Upper2Sigma", "Lower2Sigma", "Source", "Version", "EffectiveFromUtc", "EffectiveToUtc",
            "MatchKey", "Message", "Rule1", "Rule3", "Rule8", "PTS", "OverallStatus", "RuleMessage" };
        WriteHeader(sheet, headers);
        var row = 2;
        foreach (var card in snapshot.Cards)
        {
            var line = card.ControlLine; var rules = card.Rules;
            var values = new object?[] { card.Key.Product, card.Key.TesterMachine, card.Key.Site, card.Key.TestNest, card.Key.Temperature,
                card.Key.Parameter, card.Key.Unit, card.Specification.Lower, card.Specification.Target, card.Specification.Upper,
                line.Status.ToString(), line.LCL, line.CL, line.UCL, line.Sigma, line.Upper1Sigma, line.Lower1Sigma, line.Upper2Sigma,
                line.Lower2Sigma, line.Source, line.Version, line.EffectiveFromUtc, line.EffectiveToUtc, line.MatchKey, line.Message,
                rules.Rule1.ToString(), rules.Rule3.ToString(), rules.Rule8.ToString(), rules.Pts.ToString(), rules.OverallStatus.ToString(), rules.Message };
            WriteValues(sheet, row++, values);
        }
        FinishTable(sheet, headers.Length, row - 1);
    }

    private static void AddControlLimits(XLWorkbook workbook, ProductDayReportSnapshot snapshot)
    {
        var sheet = workbook.Worksheets.Add("ControlLimits");
        var headers = new[] { "Product", "Machine", "Site", "Nest", "Temperature", "Parameter", "Unit",
            "SpecificationLower", "SpecificationTarget", "SpecificationUpper", "Status", "LCL", "CL", "UCL", "Sigma",
            "Upper1Sigma", "Lower1Sigma", "Upper2Sigma", "Lower2Sigma", "Source", "Version", "EffectiveFromUtc",
            "EffectiveToUtc", "MatchKey", "Message", "SegmentFromUtc", "SegmentToUtcExclusive" };
        WriteHeader(sheet, headers);
        var row = 2;
        foreach (var card in snapshot.Cards)
        {
            var segments = card.ControlSegments.Count == 0
                ? [new ProductDayChartControlLineSegment(snapshot.Query.FromUtc, snapshot.Query.ToUtcExclusive, new ProductDayChartControlLine(
                    card.ControlLine.Status, card.Specification.Lower, card.Specification.Upper, card.Specification.Target,
                    card.ControlLine.Source, card.ControlLine.Message, card.ControlLine.CL, card.ControlLine.Sigma,
                    card.ControlLine.UCL, card.ControlLine.LCL, card.ControlLine.Upper1Sigma, card.ControlLine.Lower1Sigma,
                    card.ControlLine.Version, card.ControlLine.EffectiveFromUtc, card.ControlLine.EffectiveToUtc, card.ControlLine.MatchKey,
                    card.ControlLine.Upper2Sigma, card.ControlLine.Lower2Sigma))]
                : card.ControlSegments;
            foreach (var segment in segments)
                WriteValues(sheet, row++, [card.Key.Product, card.Key.TesterMachine, card.Key.Site, card.Key.TestNest, card.Key.Temperature,
                    card.Key.Parameter, card.Key.Unit, card.Specification.Lower, card.Specification.Target, card.Specification.Upper,
                    segment.ControlLine.Status.ToString(), segment.ControlLine.LCL, segment.ControlLine.CL, segment.ControlLine.UCL,
                    segment.ControlLine.Sigma, segment.ControlLine.Upper1Sigma, segment.ControlLine.Lower1Sigma,
                    segment.ControlLine.Upper2Sigma, segment.ControlLine.Lower2Sigma, segment.ControlLine.Source, segment.ControlLine.Version,
                    segment.ControlLine.EffectiveFromUtc, segment.ControlLine.EffectiveToUtc, segment.ControlLine.MatchKey,
                    segment.ControlLine.Message, Date(segment.FromUtc), Date(segment.ToUtcExclusive)]);
        }
        FinishTable(sheet, headers.Length, row - 1);
    }

    private static void AddPoints(XLWorkbook workbook, ProductDayReportSnapshot snapshot)
    {
        var sheet = workbook.Worksheets.Add("Points");
        var headers = new[] { "Product", "SN", "SNStatus", "Machine", "Site", "Nest", "Temperature", "Parameter", "Unit", "ResultId",
            "TestId", "TestNo", "CurveTimeUtc", "CurveTimeDisplay", "ReceivedAtUtc", "TimeSource", "Value", "Result", "SpecificationLower",
            "SpecificationTarget", "SpecificationUpper", "Rule1", "Rule3", "Rule8", "PTS", "OverallStatus", "Message" };
        WriteHeader(sheet, headers);
        var row = 2;
        foreach (var card in snapshot.Cards)
            foreach (var point in card.Points)
            {
                var zone = FindDisplayZone(snapshot.Query.DisplayTimeZone);
                WriteValues(sheet, row++, [card.Key.Product, point.ProductSerialNumber, point.SerialNumberStatus.ToString(), point.MachineName,
                    point.SiteName, point.TestNest, point.Temperature, point.Parameter, point.Unit, point.ResultId, point.TestId, point.TestNo,
                    Date(point.CurveTime), Display(point.CurveTime, zone), Date(point.ReceivedAt), point.TimeSource.ToString(), point.Value,
                    point.Result.ToString(), card.Specification.Lower, card.Specification.Target, card.Specification.Upper,
                    card.Rules.Rule1.ToString(), card.Rules.Rule3.ToString(), card.Rules.Rule8.ToString(), card.Rules.Pts.ToString(),
                    card.Rules.OverallStatus.ToString(), point.Message ?? card.Rules.Message]);
            }
        FinishTable(sheet, headers.Length, row - 1);
    }

    private static void AddRuleHits(XLWorkbook workbook, ProductDayReportSnapshot snapshot)
    {
        var sheet = workbook.Worksheets.Add("RuleHits");
        var headers = new[] { "Product", "Machine", "Site", "Nest", "Parameter", "Rule", "Status", "OverallStatus", "Message",
            "ResultId", "Sequence", "CurveTimeUtc", "BaselineVersion", "IsEndPoint" };
        WriteHeader(sheet, headers);
        var row = 2;
        foreach (var card in snapshot.Cards)
        {
            foreach (var (name, status, hits, end) in new[] {
                ("Rule1", card.Rules.Rule1, card.Rules.Rule1Hits, card.Rules.Rule1HitEnd),
                ("Rule3", card.Rules.Rule3, card.Rules.Rule3Hits, card.Rules.Rule3HitEnd),
                ("Rule8", card.Rules.Rule8, card.Rules.Rule8Hits, card.Rules.Rule8HitEnd) })
                foreach (var hit in hits)
                    WriteValues(sheet, row++, [card.Key.Product, card.Key.TesterMachine, card.Key.Site, card.Key.TestNest, card.Key.Parameter,
                        name, status.ToString(), card.Rules.OverallStatus.ToString(), card.Rules.Message, hit.ResultId, hit.Sequence,
                        Date(hit.CurveTime), hit.BaselineVersion, end?.ResultId == hit.ResultId ? "true" : "false"]);
            if (card.Rules.Rule1Hits.Count + card.Rules.Rule3Hits.Count + card.Rules.Rule8Hits.Count == 0)
                WriteValues(sheet, row++, [card.Key.Product, card.Key.TesterMachine, card.Key.Site, card.Key.TestNest, card.Key.Parameter,
                    "", card.Rules.Status.ToString(), card.Rules.OverallStatus.ToString(), card.Rules.Message, null, null, null, null, "false"]);
        }
        FinishTable(sheet, headers.Length, row - 1);
    }

    private static void AddMetadata(XLWorkbook workbook, ProductDayReportSnapshot snapshot)
    {
        var sheet = workbook.Worksheets.Add("QueryMetadata");
        WriteKeyValueSheet(sheet, [
            ("SchemaVersion", snapshot.SchemaVersion), ("FilterFingerprint", snapshot.Query.FilterFingerprint),
            ("CalculationVersion", snapshot.Query.CalculationVersion), ("RequestTimeZone", snapshot.Query.RequestTimeZone),
            ("DisplayTimeZone", snapshot.Query.DisplayTimeZone), ("SiteTimeZone", snapshot.Query.SiteTimeZone),
            ("FromUtc", Date(snapshot.Query.FromUtc)), ("ToUtcExclusive", Date(snapshot.Query.ToUtcExclusive)),
            ("CompleteCalculationFromUtc", Date(snapshot.Query.CompleteCalculationFromUtc)),
            ("CompleteCalculationToUtcExclusive", Date(snapshot.Query.CompleteCalculationToUtcExclusive)),
            ("CompletePointCount", Number(snapshot.Query.CompletePointCount)), ("GeneratedAtUtc", Date(snapshot.Query.GeneratedAtUtc)),
            ("Date", snapshot.Query.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("Year", Number(snapshot.Query.Year)),
            ("Month", Number(snapshot.Query.Month)), ("ProductSerialNumber", snapshot.Query.Filters.ProductSerialNumber),
            ("ProductName", snapshot.Query.Filters.ProductName), ("MachineName", snapshot.Query.Filters.MachineName),
            ("Page", Number(snapshot.Query.Filters.Page)), ("PageSize", Number(snapshot.Query.Filters.PageSize)),
            ("MaxPoints", Number(snapshot.Query.Filters.MaxPoints))
        ]);
    }

    private static void WriteKeyValueSheet(IXLWorksheet sheet, IEnumerable<(string Key, string? Value)> rows)
    {
        WriteHeader(sheet, ["Key", "Value"]);
        var row = 2;
        foreach (var item in rows) WriteValues(sheet, row++, [item.Key, item.Value]);
        FinishTable(sheet, 2, row - 1);
    }

    private static void WriteHeader(IXLWorksheet sheet, IReadOnlyList<string> headers)
    {
        for (var i = 0; i < headers.Count; i++) sheet.Cell(1, i + 1).Value = headers[i];
        var header = sheet.Range(1, 1, 1, headers.Count);
        header.Style.Font.Bold = true; header.Style.Fill.BackgroundColor = XLColor.LightBlue;
        header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.SheetView.FreezeRows(1);
    }

    private static void WriteValues(IXLWorksheet sheet, int row, IReadOnlyList<object?> values)
    {
        for (var i = 0; i < values.Count; i++)
        {
            var cell = sheet.Cell(row, i + 1);
            var value = values[i];
            if (value is null) continue;
            if (value is DateTime date) cell.Value = DateTime.SpecifyKind(date, DateTimeKind.Utc);
            else if (value is decimal number) cell.Value = (double)number;
            else if (value is int integer) cell.Value = integer;
            else if (value is long longNumber) cell.Value = longNumber;
            else cell.Value = Text(value.ToString()) ?? string.Empty;
            if (value is DateTime) cell.Style.NumberFormat.Format = "yyyy-mm-dd hh:mm:ss.000";
        }
    }

    private static void FinishTable(IXLWorksheet sheet, int columnCount, int lastRow)
    {
        if (lastRow >= 1) sheet.Range(1, 1, lastRow, columnCount).SetAutoFilter();
        sheet.Columns(1, columnCount).AdjustToContents(1, Math.Min(lastRow, 200));
        foreach (var column in sheet.Columns(1, columnCount)) column.Width = Math.Min(48, Math.Max(10, column.Width));
    }

    private async Task TryAuditAsync(string action, string actor, object details)
    {
        try
        {
            audit.Add(actor, action, details); await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            foreach (var entry in db.ChangeTracker.Entries<AuditLog>().Where(x => x.State == EntityState.Added)) entry.State = EntityState.Detached;
            logger.LogError(ex, "Report export audit event {Action} could not be persisted.", action);
        }
    }

    private static object FilterSummary(ProductDayChartQueryRequest request) => new
    {
        Date = request.Date == default ? null : request.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        request.Year, request.Month, ProductName = NormalizeFilter(request.ProductName), SN = NormalizeFilter(request.ProductSerialNumber),
        Tester = NormalizeFilter(request.MachineName), TimeZone = NormalizeFilter(request.TimeZoneId), MaxPoints = ProductDayChartContracts.MaxPoints
    };

    private static string FileName(ProductDayReportSnapshot snapshot, string format)
    {
        var scope = snapshot.Query.Year.HasValue && snapshot.Query.Month.HasValue
            ? $"{snapshot.Query.Year.Value:D4}-{snapshot.Query.Month.Value:D2}"
            : snapshot.Query.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "report";
        var extension = format == "xlsx" ? "xlsx" : "csv";
        return $"product-day-{SafeFilePart(scope)}-{snapshot.Query.GeneratedAtUtc:yyyyMMddTHHmmssZ}.{extension}";
    }

    private static string SafeFilePart(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var result = new string(value.Select(x => invalid.Contains(x) ? '_' : x).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(result) ? "report" : result;
    }

    private static TimeZoneInfo FindDisplayZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch { return TimeZoneInfo.Utc; }
    }

    private static string? Display(DateTime? value, TimeZoneInfo zone)
        => value.HasValue ? TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(value.Value, DateTimeKind.Utc), TimeSpan.Zero), zone).ToString("O", CultureInfo.InvariantCulture) : null;
    private static string? Date(DateTime? value) => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture) : null;
    private static string? Number(object? value) => value is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : value?.ToString();
    private static string? Text(string? value)
    {
        if (value is null) return null;
        var first = value.TrimStart(' ', '\t', '\r', '\n');
        return first.Length > 0 && first[0] is '=' or '+' or '-' or '@' ? "'" + value : value;
    }
    private static string? JoinMessage(string? left, string right) => string.IsNullOrWhiteSpace(left) ? right : $"{left}；{right}";
    private static string? NormalizeFilter(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static long ElapsedMilliseconds(long start) => (long)Math.Max(0, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    private static string? SerialNumberMappingNote(ProductDayChartPoint point)
    {
        var hasSnapshot = !string.IsNullOrWhiteSpace(point.ProductSerialNumber);
        if (point.SerialNumberStatus == ProductSerialNumberStatus.Present && !hasSnapshot) return "Present状态但历史SN快照为空；原始状态已保留。";
        if (point.SerialNumberStatus != ProductSerialNumberStatus.Present && hasSnapshot) return $"历史SN快照为{point.SerialNumberStatus}状态但含值；原始快照已保留。";
        return null;
    }
    private static void WriteRow(TextWriter writer, IEnumerable<string?> values)
    {
        var first = true;
        foreach (var value in values)
        {
            if (!first) writer.Write(','); first = false;
            if (value is null) continue;
            var escaped = value.Replace("\"", "\"\"");
            if (value.IndexOfAny([',', '"', '\r', '\n']) >= 0) writer.Write('"' + escaped + '"'); else writer.Write(escaped);
        }
        writer.Write("\r\n");
    }
}
