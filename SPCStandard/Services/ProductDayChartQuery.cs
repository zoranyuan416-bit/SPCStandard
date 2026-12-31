using Microsoft.EntityFrameworkCore;
using SPCStandard.Contracts;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Services;

/// <summary>
/// Read-only, projection-only query for the product-day chart.  It never
/// includes TestUploadArtifact or mutable StandardPart metadata.
/// </summary>
public sealed class ProductDayChartQuery(
    SpcDbContext db,
    IProductDayChartBaselineProvider baselines,
    IProductDayChartRuleService rules)
{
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
        string PartName,
        ProductSerialNumberStatus SerialNumberStatus,
        string? ProductSerialNumber);

    public async Task<ProductDayChartResponse> QueryAsync(ProductDayChartQueryRequest request, CancellationToken ct = default)
    {
        if (request.Date == default) throw new BusinessException("必须提供站点日期。", 400);
        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, ProductDayChartContracts.MaxPageSize);
        var maxPoints = Math.Clamp(request.MaxPoints, 1, ProductDayChartContracts.MaxPoints);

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
        var (fromUtc, toUtc) = ConvertDay(request.Date, zone);
        var from = DateTime.SpecifyKind(fromUtc.UtcDateTime, DateTimeKind.Utc);
        var to = DateTime.SpecifyKind(toUtc.UtcDateTime, DateTimeKind.Utc);

        var query = db.Set<SpcTestResult>().AsNoTracking()
            .Where(x => (x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt) >= from
                && (x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt) < to);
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

        // Keep this projection intentionally flat.  In particular, it does
        // not include Artifact or StandardPart.SerialNumber.
        // Order by scalar entity fields before constructing the internal
        // projection.  EF Core cannot translate ordering by a custom record
        // constructor, while this form remains SQL-side and index-friendly.
        var ordered = query
            .OrderBy(x => x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt)
            .ThenBy(x => x.PartTest.SpcTest.ReceivedAt)
            .ThenBy(x => x.PartTest.SpcTest.Id)
            .ThenBy(x => x.Id);
        var projected = ordered.Select(x => new PointRow(
            x.Id,
            x.PartTest.SpcTestId,
            x.PartTest.SpcTest.TestNo,
            x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt,
            x.PartTest.SpcTest.ReceivedAt,
            x.PartTest.SpcTest.TestedAt,
            x.PartTest.SpcTest.TestedAt.HasValue ? ProductDayChartTimeSource.TestedAt : ProductDayChartTimeSource.ReceivedAt,
            x.PartTest.SpcTest.MachineName,
            x.PartTest.SpcTest.Machine.Site.Name,
            x.PartTest.TestNestName ?? "",
            x.PartTest.Temperature,
            x.ItemName,
            x.Unit,
            x.Actual,
            x.Target,
            x.Lower,
            x.Upper,
            x.Result,
            x.PartTest.PartName,
            x.PartTest.SerialNumberStatus,
            x.PartTest.SerialNumberSnapshot));

        // Load the complete filtered day once.  The returned page is only a
        // presentation slice; control lines, rules and PTS must always use
        // the complete stable day sequence.
        var allRows = (await projected.ToListAsync(ct))
            .OrderBy(x => x.CurveTime)
            .ThenBy(x => x.ReceivedAt)
            .ThenBy(x => x.TestId)
            .ThenBy(x => x.ResultId)
            .ToArray();
        var totalPoints = allRows.Length;
        var take = Math.Min(pageSize, maxPoints);
        int skip;
        try
        {
            skip = checked((page - 1) * take);
        }
        catch (OverflowException)
        {
            throw new BusinessException("分页页码超出可处理范围。", 400);
        }
        var rows = skip >= maxPoints
            ? []
            : allRows.Skip(skip).Take(Math.Min(take, maxPoints - skip)).ToArray();

        var points = rows.Select(ToPoint).ToArray();
        var allPoints = allRows.Select(ToPoint).ToArray();
        var groups = new List<ProductDayChartGroup>();
        foreach (var group in points.GroupBy(x => new
        {
            x.PartName, x.MachineName, x.SiteName, x.TestNest, x.Temperature, x.Parameter, x.Unit
        }))
        {
            var groupPoints = group.OrderBy(x => x.CurveTime).ThenBy(x => x.ReceivedAt).ThenBy(x => x.TestId).ThenBy(x => x.ResultId).ToArray();
            var fullGroupPoints = allPoints.Where(x => x.PartName == group.Key.PartName
                    && x.MachineName == group.Key.MachineName
                    && x.SiteName == group.Key.SiteName
                    && x.TestNest == group.Key.TestNest
                    && x.Temperature == group.Key.Temperature
                    && x.Parameter == group.Key.Parameter
                    && x.Unit == group.Key.Unit)
                .OrderBy(x => x.CurveTime).ThenBy(x => x.ReceivedAt).ThenBy(x => x.TestId).ThenBy(x => x.ResultId)
                .ToArray();
            var values = fullGroupPoints.Where(x => x.Value.HasValue).Select(x => x.Value!.Value).ToArray();
            var baselineInfo = await BuildControlLineAsync(request, zone, group.Key.PartName,
                group.Key.MachineName, group.Key.SiteName, group.Key.TestNest, group.Key.Temperature,
                group.Key.Parameter, group.Key.Unit, fullGroupPoints, values, ct);
            var controlLine = baselineInfo.ControlLine;
            var ruleSummary = await rules.EvaluateAsync(new ProductDayChartRuleRequest(group.Key.MachineName, group.Key.SiteName,
                group.Key.TestNest, group.Key.Temperature, group.Key.Parameter, group.Key.Unit, request.Date, zone.Id,
                fullGroupPoints, group.Key.PartName), ct);
            groups.Add(new ProductDayChartGroup(group.Key.MachineName, group.Key.SiteName, group.Key.TestNest,
                group.Key.Temperature, group.Key.Parameter, group.Key.Unit, groupPoints, controlLine, ruleSummary,
                group.Key.PartName, baselineInfo.Segments, ruleSummary.PtsInfo, ruleSummary.ValidPointCount));
        }

        var hasNext = skip + rows.Length < Math.Min(totalPoints, maxPoints);
        var truncated = totalPoints > maxPoints;
        return new ProductDayChartResponse(request.Date, zone.Id, from, to, productSn,
            new ProductDayChartPaging(page, take, totalPoints, rows.Length, hasNext, truncated, hasNext ? page + 1 : null), groups,
            productName);
    }

    private static ProductDayChartPoint ToPoint(PointRow row)
        => new(row.ResultId, row.TestId, row.TestNo, Utc(row.CurveTime), Utc(row.ReceivedAt), row.TestedAt is null ? null : Utc(row.TestedAt.Value),
            row.TimeSource, row.MachineName, row.SiteName, row.TestNest, row.Temperature, row.Parameter, row.Unit, row.Value,
            row.Target, row.Lower, row.Upper, row.Result, row.PartName, row.SerialNumberStatus, row.ProductSerialNumber);

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private async Task<(ProductDayChartControlLine ControlLine, IReadOnlyList<ProductDayChartControlLineSegment> Segments)> BuildControlLineAsync(
        ProductDayChartQueryRequest request,
        TimeZoneInfo zone,
        string productName,
        string machineName,
        string siteName,
        string testNest,
        decimal temperature,
        string parameter,
        string unit,
        IReadOnlyList<ProductDayChartPoint> points,
        IReadOnlyList<decimal> values,
        CancellationToken ct)
    {
        var resolved = new List<(ProductDayChartPoint Point, ProductDayChartBaselineResult Result)>();
        foreach (var point in points)
        {
            var baseline = await baselines.GetAsync(new ProductDayChartBaselineRequest(
                machineName, siteName, testNest, temperature, parameter, unit, request.Date, zone.Id, values,
                productName, point.CurveTime), ct);
            resolved.Add((point, baseline));
        }

        if (resolved.Count == 0)
        {
            var baseline = await baselines.GetAsync(new ProductDayChartBaselineRequest(
                machineName, siteName, testNest, temperature, parameter, unit, request.Date, zone.Id, values,
                productName), ct);
            resolved.Add((new ProductDayChartPoint(0, 0, "", DateTime.SpecifyKind(request.Date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc),
                DateTime.SpecifyKind(request.Date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc), null,
                ProductDayChartTimeSource.ReceivedAt, machineName, siteName, testNest, temperature, parameter, unit,
                null, null, null, null, SpcStatus.NotTested, productName, ProductSerialNumberStatus.Unavailable, null), baseline));
        }

        var segments = new List<ProductDayChartControlLineSegment>();
        var segmentStart = 0;
        for (var index = 1; index <= resolved.Count; index++)
        {
            if (index != resolved.Count && SameBaseline(resolved[segmentStart].Result, resolved[index].Result))
                continue;
            var first = resolved[segmentStart];
            var last = resolved[index - 1];
            var line = ToControlLine(first.Result, values.Count);
            var from = first.Result.EffectiveFromUtc ?? first.Point.CurveTime;
            var to = first.Result.EffectiveToUtc;
            if (to is null && index < resolved.Count)
                to = resolved[index].Result.EffectiveFromUtc ?? resolved[index].Point.CurveTime;
            segments.Add(new ProductDayChartControlLineSegment(from, to, line));
            segmentStart = index;
        }

        var selected = segments[^1].ControlLine;
        if (segments.Any(x => x.ControlLine.Status == ProductDayChartStatus.InvalidLimits))
            selected = selected with
            {
                Status = ProductDayChartStatus.InvalidLimits,
                Lower = null,
                Upper = null,
                CL = null,
                Sigma = null,
                UCL = null,
                LCL = null,
                Upper1Sigma = null,
                Lower1Sigma = null,
                Message = AppendMessage(selected.Message, "日内至少一个控制图基线无效，不能显示正常控制线。")
            };
        else if (segments.Any(x => x.ControlLine.Status == ProductDayChartStatus.NotConfigured))
            selected = selected with
            {
                Status = ProductDayChartStatus.NotConfigured,
                Lower = null,
                Upper = null,
                CL = null,
                Sigma = null,
                UCL = null,
                LCL = null,
                Upper1Sigma = null,
                Lower1Sigma = null,
                Message = AppendMessage(selected.Message, "日内至少一个控制图基线未配置。")
            };
        else if (segments.Any(x => x.ControlLine.Status == ProductDayChartStatus.NotEnoughData))
            selected = selected with
            {
                Status = ProductDayChartStatus.NotEnoughData,
                Message = AppendMessage(selected.Message, "日内至少一个控制图基线样本不足。")
            };
        if (segments.Count > 1)
            selected = selected with { Message = AppendMessage(selected.Message, "日内存在多个控制图基线版本，规则窗口已按版本切断。") };
        return (selected, segments);
    }

    private static ProductDayChartControlLine ToControlLine(ProductDayChartBaselineResult result, int valueCount)
    {
        if (result.Status is ProductDayChartStatus.Ready or ProductDayChartStatus.Calculated
            && result.CL.HasValue && result.Sigma.HasValue)
        {
            if (result.Sigma <= 0 || string.IsNullOrWhiteSpace(result.Version)
                || string.IsNullOrWhiteSpace(result.Source) || !result.EffectiveFromUtc.HasValue
                || result.EffectiveFromUtc == default)
                return new ProductDayChartControlLine(ProductDayChartStatus.InvalidLimits, null, null, null,
                    result.Source, "控制图基线缺少可追溯版本、生效时间、来源或正 sigma。", result.CL, result.Sigma,
                    result.UCL, result.LCL, result.Upper1Sigma, result.Lower1Sigma, result.Version,
                    result.EffectiveFromUtc, result.EffectiveToUtc, result.MatchKey);
            try
            {
                var ucl = checked(result.CL.Value + 3m * result.Sigma.Value);
                var lcl = checked(result.CL.Value - 3m * result.Sigma.Value);
                var upper1 = checked(result.CL.Value + result.Sigma.Value);
                var lower1 = checked(result.CL.Value - result.Sigma.Value);
                if ((result.UCL.HasValue && result.UCL != ucl) || (result.LCL.HasValue && result.LCL != lcl)
                    || (result.Upper1Sigma.HasValue && result.Upper1Sigma != upper1)
                    || (result.Lower1Sigma.HasValue && result.Lower1Sigma != lower1)
                    || (result.Lower.HasValue && result.Lower != lcl)
                    || (result.Upper.HasValue && result.Upper != ucl))
                    return new ProductDayChartControlLine(ProductDayChartStatus.InvalidLimits, null, null, null,
                        result.Source, "控制线不是由 CL±3sigma 和 CL±1sigma 派生。", result.CL, result.Sigma,
                        null, null, null, null, result.Version, result.EffectiveFromUtc, result.EffectiveToUtc, result.MatchKey);
                if (result.MinimumSamples > valueCount)
                    return new ProductDayChartControlLine(ProductDayChartStatus.NotEnoughData, null, null, null,
                        result.Source, "样本数量不足以计算控制线。", result.CL, result.Sigma, ucl, lcl, upper1, lower1,
                        result.Version, result.EffectiveFromUtc, result.EffectiveToUtc, result.MatchKey);
                return new ProductDayChartControlLine(result.Status, lcl, ucl, result.Target, result.Source, result.Message,
                    result.CL, result.Sigma, ucl, lcl, upper1, lower1, result.Version, result.EffectiveFromUtc,
                    result.EffectiveToUtc, result.MatchKey);
            }
            catch (OverflowException)
            {
                return new ProductDayChartControlLine(ProductDayChartStatus.InvalidLimits, null, null, null,
                    result.Source, "控制图控制线计算发生数值溢出。", result.CL, result.Sigma, null, null, null, null,
                    result.Version, result.EffectiveFromUtc, result.EffectiveToUtc, result.MatchKey);
            }
        }
        if (result.Lower.HasValue && result.Upper.HasValue && result.Lower.Value > result.Upper.Value)
            return new ProductDayChartControlLine(ProductDayChartStatus.InvalidLimits, null, null, null, result.Source,
                "控制线上下限倒置。", result.CL, result.Sigma, result.UCL, result.LCL, result.Upper1Sigma,
                result.Lower1Sigma, result.Version, result.EffectiveFromUtc, result.EffectiveToUtc, result.MatchKey);
        if (result.Status == ProductDayChartStatus.Ready && result.MinimumSamples > valueCount)
            return new ProductDayChartControlLine(ProductDayChartStatus.NotEnoughData, null, null, null, result.Source,
                "样本数量不足以计算控制线。", result.CL, result.Sigma, result.UCL, result.LCL, result.Upper1Sigma,
                result.Lower1Sigma, result.Version, result.EffectiveFromUtc, result.EffectiveToUtc, result.MatchKey);
        if (result.Status is ProductDayChartStatus.Ready or ProductDayChartStatus.Calculated)
            return new ProductDayChartControlLine(ProductDayChartStatus.InvalidLimits, null, null, null, result.Source,
                "控制图基线缺少 CL 和正 sigma，不能用业务上下限冒充控制线。", result.CL, result.Sigma,
                result.UCL, result.LCL, result.Upper1Sigma, result.Lower1Sigma, result.Version,
                result.EffectiveFromUtc, result.EffectiveToUtc, result.MatchKey);
        return new ProductDayChartControlLine(result.Status, result.Lower, result.Upper, result.Target, result.Source,
            result.Message, result.CL, result.Sigma, result.UCL, result.LCL, result.Upper1Sigma, result.Lower1Sigma,
            result.Version, result.EffectiveFromUtc, result.EffectiveToUtc, result.MatchKey);
    }

    private static bool SameBaseline(ProductDayChartBaselineResult left, ProductDayChartBaselineResult right)
        => string.Equals(left.Version, right.Version, StringComparison.Ordinal)
            && string.Equals(left.Source, right.Source, StringComparison.Ordinal)
            && left.EffectiveFromUtc == right.EffectiveFromUtc
            && left.EffectiveToUtc == right.EffectiveToUtc;

    private static string AppendMessage(string? current, string addition)
        => string.IsNullOrWhiteSpace(current) ? addition : $"{current} {addition}";

    private static TimeZoneInfo FindTimeZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { throw new BusinessException($"不支持站点时区 {id}。", 400); }
        catch (InvalidTimeZoneException) { throw new BusinessException($"站点时区 {id} 无效。", 400); }
    }

    private static (DateTimeOffset From, DateTimeOffset To) ConvertDay(DateOnly date, TimeZoneInfo zone)
    {
        if (date == DateOnly.MaxValue)
            throw new BusinessException("date必须早于9999-12-31，无法表示次日边界。", 400);

        try
        {
            var startLocal = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            var endLocal = date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(startLocal) || zone.IsInvalidTime(endLocal))
                throw new BusinessException("站点日期边界处于夏令时无效区间，无法安全查询。", 400);
            if (zone.IsAmbiguousTime(startLocal) || zone.IsAmbiguousTime(endLocal))
                throw new BusinessException("站点日期边界处于夏令时歧义区间，请使用明确的固定偏移时区。", 400);
            var fromUtc = TimeZoneInfo.ConvertTimeToUtc(startLocal, zone);
            var toUtc = TimeZoneInfo.ConvertTimeToUtc(endLocal, zone);
            if (toUtc <= fromUtc)
                throw new BusinessException("站点日期无法转换为有效的左闭右开UTC时间窗口。", 400);
            return (new DateTimeOffset(fromUtc, TimeSpan.Zero), new DateTimeOffset(toUtc, TimeSpan.Zero));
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
