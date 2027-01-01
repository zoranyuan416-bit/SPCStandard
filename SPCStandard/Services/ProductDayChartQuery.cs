using Microsoft.EntityFrameworkCore;
using SPCStandard.Contracts;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Services;

/// <summary>
/// Read-only, projection-only query for the product-day chart.  It never
/// includes TestUploadArtifact or mutable StandardPart metadata.
/// </summary>
public sealed class ProductDayChartQuery(SpcDbContext db, IProductDayChartRuleService rules)
{
    private readonly record struct RuleKey(int PartId, decimal Temperature, string ItemCode);
    private readonly record struct SeriesKey(int PartId, string PartName, string MachineName, string SiteName,
        string TestNest, decimal Temperature, string ItemCode, string Parameter, string Unit);

    private sealed record PointRow(
        long ResultId,
        long TestId,
        string TestNo,
        DateTime CurveTime,
        DateTime ReceivedAt,
        DateTime? TestedAt,
        ProductDayChartTimeSource TimeSource,
        string MachineName,
        string SiteName,
        string TestNest,
        decimal Temperature,
        string Parameter,
        string Unit,
        decimal? Value,
        decimal? Target,
        decimal Lower,
        decimal Upper,
        SpcStatus Result,
        int PartId,
        string ItemCode,
        string PartName,
        ProductSerialNumberStatus SerialNumberStatus,
        string? ProductSerialNumber,
        string? Message,
        int DayOrdinal = 0);

    public Task<ProductDayChartResponse> QueryAsync(ProductDayChartQueryRequest request, CancellationToken ct = default)
        => QueryCoreAsync(request, export: false, ct);

    /// <summary>
    /// Loads the complete filtered ProductDay sequence for the report
    /// snapshot. It uses the shared 20,000-point hard cap and evaluates rules
    /// against the complete filtered sequence before truncating visible rows.
    /// </summary>
    public Task<ProductDayChartResponse> QueryForExportAsync(ProductDayChartQueryRequest request,
        CancellationToken ct = default)
        => QueryCoreAsync(request, export: true, ct);

    private async Task<ProductDayChartResponse> QueryCoreAsync(ProductDayChartQueryRequest request,
        bool export, CancellationToken ct)
    {
        var isMonth = request.Year.HasValue || request.Month.HasValue;
        if (isMonth && (request.Date != default || request.Year is null or < 1 or > 9999
                || request.Month is null or < 1 or > 12))
            throw new BusinessException("请提供有效的 year 和 month，且不要同时指定 date。", 400);
        if (!isMonth && request.Date == default)
            throw new BusinessException("必须提供date站点日期（yyyy-MM-dd）。", 400);
        var date = isMonth ? new DateOnly(request.Year!.Value, request.Month!.Value, 1) : request.Date;
        var page = export ? 1 : Math.Max(1, request.Page);
        var pageSize = export ? ProductDayChartContracts.MaxPoints
            : Math.Clamp(request.PageSize, 1, ProductDayChartContracts.MaxPageSize);
        var maxPoints = export ? ProductDayChartContracts.MaxPoints
            : Math.Clamp(request.MaxPoints, 1, ProductDayChartContracts.MaxPoints);

        var requestedMachine = string.IsNullOrWhiteSpace(request.MachineName) ? null : AssetService.Name(request.MachineName);
        var machine = requestedMachine is null
            ? null
            : await db.Machines.AsNoTracking().Include(x => x.Site).SingleOrDefaultAsync(x => x.Name == requestedMachine, ct);
        if (requestedMachine is not null && machine is null) throw new BusinessException("指定机台不存在。", 404);

        var timeZoneId = string.IsNullOrWhiteSpace(request.TimeZoneId)
            ? machine?.Site.TimeZoneId
            : request.TimeZoneId.Trim();
        if (string.IsNullOrWhiteSpace(timeZoneId))
            throw new BusinessException("必须明确提供站点时区，或指定带有时区配置的机台。", 400);
        var zone = FindTimeZone(timeZoneId);
        var (from, to) = ConvertRange(date, isMonth, zone);

        var query = db.Set<SpcTestResult>().AsNoTracking();
        if (machine is not null)
            query = query.Where(x => x.PartTest.SpcTest.MachineId == machine.Id);

        var productSn = string.IsNullOrWhiteSpace(request.ProductSerialNumber)
            ? null
            : AssetService.Name(request.ProductSerialNumber);
        if (productSn is not null)
            query = query.Where(x => x.PartTest.SerialNumberStatus == ProductSerialNumberStatus.Present
                && x.PartTest.SerialNumberSnapshot == productSn);
        var productName = string.IsNullOrWhiteSpace(request.ProductName)
            ? null
            : AssetService.Name(request.ProductName);
        if (productName is not null)
            query = query.Where(x => x.PartTest.PartName == productName);

        var inRange = query.Where(x => (x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt) >= from
            && (x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt) < to);

        var take = export ? ProductDayChartContracts.MaxPoints : Math.Min(pageSize, maxPoints);
        int skip;
        try
        {
            skip = checked((page - 1) * take);
        }
        catch (OverflowException)
        {
            throw new BusinessException("分页页码超出可处理范围。", 400);
        }
        var allRows = isMonth ? await LoadMonthlyRepresentativesAsync(inRange, zone, ct)
            : await Project(inRange).ToListAsync(ct);
        var totalPoints = allRows.Count;
        var rows = export
            ? allRows.Take(ProductDayChartContracts.MaxPoints).ToList()
            : allRows.Skip(skip).Take(Math.Max(0, Math.Min(take, maxPoints - skip))).ToList();

        var fullGroups = allRows.ToLookup(GroupKey);
        var currentRules = new Dictionary<RuleKey, StandardPartRuleItem?>();
        var groups = new List<ProductDayChartGroup>();
        foreach (var group in rows.GroupBy(GroupKey))
        {
            var row = group.First();
            var controlLine = await ResolveControlLineAsync(row, currentRules, ct);
            var fullGroup = fullGroups[group.Key];
            var context = isMonth && controlLine.Status == ProductDayChartStatus.Ready
                ? await LoadContextAsync(query, row, from, zone, ct) : [];
            var summary = await rules.EvaluateAsync(new ProductDayChartRuleRequest(row.MachineName, row.SiteName,
                row.TestNest, row.Temperature, row.Parameter, row.Unit, date, zone.Id,
                context.Concat(fullGroup).Select(ToPoint).ToArray(), row.PartName, controlLine,
                isMonth ? context.Count : null), ct);
            if (isMonth)
                summary = summary with { ContextPointCount = context.Count };
            if (isMonth)
            {
                var last = fullGroup.LastOrDefault(x => x.Value.HasValue);
                var pts = last is null ? null : new ProductDayChartPts(last.DayOrdinal, summary.ValidPointCount,
                    Status: ProductDayChartStatus.Calculated, ResultId: last.ResultId, CurveTime: Utc(last.CurveTime),
                    LocalDate: LocalDate(last, zone));
                summary = summary with { Pts = pts?.Status ?? ProductDayChartStatus.NotEnoughData, PtsInfo = pts };
            }
            groups.Add(new ProductDayChartGroup(row.MachineName, row.SiteName, row.TestNest,
                row.Temperature, row.Parameter, row.Unit, group.Select(ToPoint).ToArray(), controlLine, summary,
                row.PartName, [new ProductDayChartControlLineSegment(from, to, controlLine)], summary.PtsInfo,
                summary.ValidPointCount));
        }

        var hasNext = !export && skip + rows.Count < Math.Min(totalPoints, maxPoints);
        var truncated = totalPoints > maxPoints;
        return new ProductDayChartResponse(date, zone.Id, from, to, productSn,
            new ProductDayChartPaging(page, take, totalPoints, rows.Count, hasNext, truncated, hasNext ? page + 1 : null), groups,
            productName, request.Year, request.Month);
    }

    private static SeriesKey GroupKey(PointRow row)
        => new(row.PartId, row.PartName, row.MachineName, row.SiteName, row.TestNest, row.Temperature,
            row.ItemCode, row.Parameter, row.Unit);

    private static async Task<List<PointRow>> LoadMonthlyRepresentativesAsync(IQueryable<SpcTestResult> query,
        TimeZoneInfo zone, CancellationToken ct)
    {
        // Keep only the final measurement and the raw ordinal for each local day.
        var daily = new Dictionary<(SeriesKey Group, DateOnly Day), (PointRow Last, int Count)>();
        await foreach (var row in Project(query).AsAsyncEnumerable().WithCancellation(ct))
        {
            var key = (GroupKey(row), LocalDate(row, zone));
            daily[key] = (row, daily.GetValueOrDefault(key).Count + 1);
        }
        return daily.Values.Select(day => day.Last with { DayOrdinal = day.Count })
            .OrderBy(x => x.CurveTime).ThenBy(x => x.ReceivedAt).ThenBy(x => x.TestId).ThenBy(x => x.ResultId).ToList();
    }

    private static async Task<List<PointRow>> LoadContextAsync(IQueryable<SpcTestResult> query, PointRow group,
        DateTime beforeUtc, TimeZoneInfo zone, CancellationToken ct)
    {
        var older = query.Where(x => (x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt) < beforeUtc
            && x.PartTest.StandardPartId == group.PartId && x.PartTest.PartName == group.PartName
            && x.PartTest.SpcTest.MachineName == group.MachineName && x.PartTest.SpcTest.Machine.Site.Name == group.SiteName
            && (x.PartTest.TestNestName ?? "") == group.TestNest && x.PartTest.Temperature == group.Temperature
            && x.ItemCode == group.ItemCode && x.ItemName == group.Parameter && x.Unit == group.Unit);
        var rows = new List<PointRow>();
        var seen = new HashSet<DateOnly>();
        await foreach (var row in Project(older, newestFirst: true).AsAsyncEnumerable().WithCancellation(ct))
        {
            if (!seen.Add(LocalDate(row, zone))) continue;
            rows.Add(row);
            if (rows.Count == ProductDayChartRuleService.MonthContextLength) break;
        }
        rows.Reverse();
        return rows;
    }

    private static DateOnly LocalDate(PointRow row, TimeZoneInfo zone)
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(Utc(row.CurveTime), zone));

    private static IQueryable<PointRow> Project(IQueryable<SpcTestResult> query, bool newestFirst = false)
    {
        var ordered = newestFirst
            ? query.OrderByDescending(x => x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt)
                .ThenByDescending(x => x.PartTest.SpcTest.ReceivedAt).ThenByDescending(x => x.PartTest.SpcTestId)
                .ThenByDescending(x => x.Id)
            : query.OrderBy(x => x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt)
                .ThenBy(x => x.PartTest.SpcTest.ReceivedAt).ThenBy(x => x.PartTest.SpcTestId).ThenBy(x => x.Id);
        return ordered.Select(x => new PointRow(x.Id, x.PartTest.SpcTestId, x.PartTest.SpcTest.TestNo,
            x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt, x.PartTest.SpcTest.ReceivedAt, x.PartTest.SpcTest.TestedAt,
            x.PartTest.SpcTest.TestedAt.HasValue ? ProductDayChartTimeSource.TestedAt : ProductDayChartTimeSource.ReceivedAt,
            x.PartTest.SpcTest.MachineName, x.PartTest.SpcTest.Machine.Site.Name, x.PartTest.TestNestName ?? "",
            x.PartTest.Temperature, x.ItemName, x.Unit, x.Actual, x.Target, x.Lower, x.Upper, x.Result,
            x.PartTest.StandardPartId, x.ItemCode, x.PartTest.PartName, x.PartTest.SerialNumberStatus,
            x.PartTest.SerialNumberSnapshot, x.Message));
    }

    private async Task<ProductDayChartControlLine> ResolveControlLineAsync(
        PointRow row, Dictionary<RuleKey, StandardPartRuleItem?> currentRules, CancellationToken ct)
    {
        const string source = "RuleItem";
        if (row.PartId <= 0 || new[] { row.PartName, row.MachineName, row.SiteName, row.TestNest,
                row.ItemCode, row.Parameter }.Any(string.IsNullOrWhiteSpace))
            return Unavailable(ProductDayChartStatus.InvalidLimits, "缺少标准件、测试项目或曲线分组身份，无法计算控制图。");

        var key = new RuleKey(row.PartId, row.Temperature, row.ItemCode);
        if (!currentRules.TryGetValue(key, out var rule))
        {
            rule = await db.RuleItems.AsNoTracking().Include(x => x.TestItem)
                .SingleOrDefaultAsync(x => x.StandardPartId == key.PartId && x.Temperature == key.Temperature
                    && x.TestItem.Code == key.ItemCode, ct);
            currentRules.Add(key, rule);
        }
        if (rule is null)
            return Unavailable(ProductDayChartStatus.NotConfigured, "未找到当前标准件、名义温度和测试项目对应的 RuleItem。");
        var matchKey = FormattableString.Invariant($"{rule.StandardPartId}|{rule.Temperature}|{rule.TestItemId}");
        if (!string.Equals(row.Unit, rule.TestItem.Unit, StringComparison.Ordinal))
            return Unavailable(ProductDayChartStatus.InvalidLimits, "历史测量单位与当前 RuleItem 项目单位不符。", matchKey);
        if (rule.Upper <= rule.Lower)
            return Unavailable(ProductDayChartStatus.InvalidLimits, "RuleItem 上控制限必须严格大于下控制限。", matchKey);

        try
        {
            var width = rule.Upper - rule.Lower;
            var cl = rule.Lower + width / 2m;
            var sigma = width / 6m;
            if (sigma <= 0)
                return Unavailable(ProductDayChartStatus.InvalidLimits, "RuleItem 的 sigma 无法以正数表示。", matchKey);
            return new ProductDayChartControlLine(ProductDayChartStatus.Ready, rule.Lower, rule.Upper, rule.Target,
                source, null, cl, sigma, rule.Upper, rule.Lower, cl + sigma, cl - sigma, MatchKey: matchKey,
                Upper2Sigma: cl + 2m * sigma, Lower2Sigma: cl - 2m * sigma);
        }
        catch (OverflowException)
        {
            return Unavailable(ProductDayChartStatus.InvalidLimits, "RuleItem 控制线计算发生数值溢出。", matchKey);
        }

        static ProductDayChartControlLine Unavailable(ProductDayChartStatus status, string message, string? matchKey = null)
            => new(status, null, null, null, source, message, MatchKey: matchKey);
    }

    private static ProductDayChartPoint ToPoint(PointRow row)
        => new(row.ResultId, row.TestId, row.TestNo, Utc(row.CurveTime), Utc(row.ReceivedAt), row.TestedAt is null ? null : Utc(row.TestedAt.Value),
            row.TimeSource, row.MachineName, row.SiteName, row.TestNest, row.Temperature, row.Parameter, row.Unit, row.Value,
            row.Target, row.Lower, row.Upper, row.Result, row.PartName, row.SerialNumberStatus, row.ProductSerialNumber,
            row.Message);

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static TimeZoneInfo FindTimeZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { throw new BusinessException($"不支持站点时区 {id}。", 400); }
        catch (InvalidTimeZoneException) { throw new BusinessException($"站点时区 {id} 无效。", 400); }
    }

    private static (DateTime From, DateTime To) ConvertRange(DateOnly date, bool isMonth, TimeZoneInfo zone)
    {
        if (date == DateOnly.MaxValue)
            throw new BusinessException("date必须早于9999-12-31，无法表示次日边界。", 400);

        try
        {
            var startLocal = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            var end = isMonth ? date.AddMonths(1) : date.AddDays(1);
            var endLocal = end.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(startLocal) || zone.IsInvalidTime(endLocal))
                throw new BusinessException("站点日期边界处于夏令时无效区间，无法安全查询。", 400);
            if (zone.IsAmbiguousTime(startLocal) || zone.IsAmbiguousTime(endLocal))
                throw new BusinessException("站点日期边界处于夏令时歧义区间，请使用明确的固定偏移时区。", 400);
            // ConvertTimeToUtc clamps overflow. DateTimeOffset rejects it.
            var fromUtc = new DateTimeOffset(startLocal, zone.GetUtcOffset(startLocal)).UtcDateTime;
            var toUtc = new DateTimeOffset(endLocal, zone.GetUtcOffset(endLocal)).UtcDateTime;
            if (toUtc <= fromUtc)
                throw new BusinessException("站点日期无法转换为有效的左闭右开UTC时间窗口。", 400);
            return (fromUtc, toUtc);
        }
        catch (BusinessException)
        {
            throw;
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new BusinessException("站点日期超出可表示的时间范围。", 400);
        }
        catch (OverflowException)
        {
            throw new BusinessException("站点日期转换发生溢出，无法表示UTC时间窗口。", 400);
        }
        catch (ArgumentException)
        {
            throw new BusinessException("站点日期无法转换为可表示的UTC时间窗口。", 400);
        }
    }
}
