using Microsoft.EntityFrameworkCore;
using SPCStandard.Contracts;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Services;

/// <summary>
/// Computes ProductDay process capability from immutable measurement rows.
/// Pp/Ppk use the sample standard deviation of every valid value. Cp/Cpk use
/// pooled within-subgroup sigma when at least two real SpcTestId subgroups have
/// at least two values each; otherwise they use mean moving range / d2 (1.128).
/// Missing limits, zero sigma, or insufficient samples leave the affected
/// metrics null and explain the reason in the card response.
/// </summary>
public sealed class ProcessCapabilityService(SpcDbContext db)
{
    private sealed record Measurement(
        long ResultId,
        long TestId,
        string TestNo,
        DateTime CurveTime,
        DateTime ReceivedAt,
        DateTime? TestedAt,
        string MachineName,
        string SiteName,
        string TestNest,
        decimal Temperature,
        string ProductName,
        int StandardPartId,
        string ItemCode,
        string Parameter,
        string Unit,
        decimal? Value,
        decimal? Target,
        decimal? Lower,
        decimal? Upper,
        SpcStatus Result);

    private readonly record struct CardKey(
        string ProductName,
        int StandardPartId,
        string MachineName,
        string SiteName,
        string TestNest,
        decimal Temperature,
        string Parameter,
        string ItemCode,
        string Unit);

    private readonly record struct RuleKey(int StandardPartId, decimal Temperature, string ItemCode);

    public async Task<ProcessCapabilityResponse> QueryAsync(
        ProcessCapabilityQueryRequest request,
        CancellationToken ct = default)
    {
        var isMonth = request.Year.HasValue || request.Month.HasValue;
        if (isMonth && (request.Date != default || request.Year is null or < 1 or > 9999
                || request.Month is null or < 1 or > 12))
            throw new BusinessException("请提供有效的 year 和 month，且不要同时指定 date。", 400);
        if (!isMonth && request.Date == default)
            throw new BusinessException("必须提供date站点日期（yyyy-MM-dd）。", 400);

        var date = isMonth ? new DateOnly(request.Year!.Value, request.Month!.Value, 1) : request.Date;
        var requestedMachine = Normalize(request.MachineName);
        var machine = requestedMachine is null
            ? null
            : await db.Machines.AsNoTracking().Include(x => x.Site)
                .SingleOrDefaultAsync(x => x.Name == requestedMachine, ct);
        if (requestedMachine is not null && machine is null)
            throw new BusinessException("指定机台不存在。", 404);

        var timeZoneId = string.IsNullOrWhiteSpace(request.TimeZoneId)
            ? machine?.Site.TimeZoneId
            : request.TimeZoneId.Trim();
        if (string.IsNullOrWhiteSpace(timeZoneId))
            throw new BusinessException("必须明确提供站点时区，或指定带有时区配置的机台。", 400);
        var zone = FindTimeZone(timeZoneId);
        var (from, to) = ConvertRange(date, isMonth, zone);

        var productSn = Normalize(request.ProductSerialNumber);
        var productName = Normalize(request.ProductName);
        var testNest = Normalize(request.TestNest);
        var parameter = Normalize(request.Parameter);
        var unit = Normalize(request.Unit);

        var query = db.Set<SpcTestResult>().AsNoTracking();
        if (machine is not null)
            query = query.Where(x => x.PartTest.SpcTest.MachineId == machine.Id);
        if (productSn is not null)
            query = query.Where(x => x.PartTest.SerialNumberStatus == ProductSerialNumberStatus.Present
                && x.PartTest.SerialNumberSnapshot == productSn);
        if (productName is not null)
            query = query.Where(x => x.PartTest.PartName == productName);
        if (testNest is not null)
            query = query.Where(x => (x.PartTest.TestNestName ?? "") == testNest);
        if (request.Temperature.HasValue)
            query = query.Where(x => x.PartTest.Temperature == request.Temperature.Value);
        if (parameter is not null)
            query = query.Where(x => x.ItemName == parameter);
        if (unit is not null)
            query = query.Where(x => x.Unit == unit);

        var inRange = query.Where(x => (x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt) >= from
            && (x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt) < to);
        var totalRows = await inRange.CountAsync(ct);
        var rows = await Project(inRange).Take(ProcessCapabilityContracts.MaxPoints + 1).ToListAsync(ct);
        var truncated = rows.Count > ProcessCapabilityContracts.MaxPoints;
        if (truncated)
            rows = rows.Take(ProcessCapabilityContracts.MaxPoints).ToList();

        var summary = new ProcessCapabilityQuerySummary(
            isMonth ? null : date,
            isMonth ? request.Year : null,
            isMonth ? request.Month : null,
            zone.Id,
            from,
            to,
            productSn,
            productName,
            requestedMachine,
            testNest,
            request.Temperature,
            parameter,
            unit,
            totalRows,
            rows.Count,
            truncated,
            totalRows == 0 ? "没有找到符合条件的测量记录。" : truncated
                ? $"匹配记录超过 {ProcessCapabilityContracts.MaxPoints} 条，统计卡片标记为数据截断。"
                : null);

        if (rows.Count == 0)
            return new ProcessCapabilityResponse(summary, []);

        var ruleKeys = rows.Select(x => new RuleKey(x.StandardPartId, x.Temperature, x.ItemCode)).Distinct().ToArray();
        var partIds = ruleKeys.Select(x => x.StandardPartId).Distinct().ToArray();
        var itemCodes = ruleKeys.Select(x => x.ItemCode).Distinct(StringComparer.Ordinal).ToArray();
        var rules = await db.RuleItems.AsNoTracking().Include(x => x.TestItem)
            .Where(x => partIds.Contains(x.StandardPartId) && itemCodes.Contains(x.TestItem.Code))
            .ToListAsync(ct);
        var ruleMap = rules.GroupBy(x => new RuleKey(x.StandardPartId, x.Temperature, x.TestItem.Code))
            .ToDictionary(x => x.Key, x => x.ToList());

        var cards = new List<ProcessCapabilityCard>();
        foreach (var grouped in rows.GroupBy(ToKey))
        {
            var ordered = grouped.OrderBy(x => x.CurveTime).ThenBy(x => x.ReceivedAt)
                .ThenBy(x => x.TestId).ThenBy(x => x.ResultId).ToArray();
            ruleMap.TryGetValue(new RuleKey(grouped.Key.StandardPartId, grouped.Key.Temperature, grouped.Key.ItemCode), out var candidates);
            cards.Add(BuildCard(grouped.Key, ordered, candidates, truncated));
        }

        return new ProcessCapabilityResponse(summary,
            cards.OrderBy(x => x.MachineName, StringComparer.Ordinal)
                .ThenBy(x => x.ProductName, StringComparer.Ordinal)
                .ThenBy(x => x.TestNest, StringComparer.Ordinal)
                .ThenBy(x => x.Temperature)
                .ThenBy(x => x.Parameter, StringComparer.Ordinal).ToArray());
    }

    private static ProcessCapabilityCard BuildCard(
        CardKey key,
        IReadOnlyList<Measurement> rows,
        IReadOnlyList<StandardPartRuleItem>? candidates,
        bool truncated)
    {
        var trend = rows.Select(ToTrendPoint).ToArray();
        var valid = rows.Where(x => x.Value.HasValue).Select(x => x.Value!.Value).ToArray();
        var invalidCount = rows.Count - valid.Length;
        var distribution = BuildDistribution(valid);
        var rule = candidates?.Count == 1 ? candidates[0] : null;
        decimal? target = null;
        decimal? lsl = null;
        decimal? usl = null;
        string? message = null;
        var status = ProcessCapabilityStatus.Calculated;

        if (truncated)
        {
            status = ProcessCapabilityStatus.Truncated;
            message = $"结果超过 {ProcessCapabilityContracts.MaxPoints} 条上限，统计值不可用。请缩小查询范围。";
        }
        else if (candidates is null || candidates.Count == 0)
        {
            status = ProcessCapabilityStatus.InvalidLimits;
            message = "未找到与标准件、温度和项目代码完全匹配的 RuleItem，LSL/USL 不可用。";
        }
        else if (candidates.Count != 1 || rule is null
            || !string.Equals(rule.TestItem.Name, key.Parameter, StringComparison.Ordinal)
            || !string.Equals(rule.TestItem.Unit, key.Unit, StringComparison.Ordinal))
        {
            status = ProcessCapabilityStatus.InvalidLimits;
            message = "标准件、温度、参数或单位与 RuleItem 不严格匹配，LSL/USL 不可用。";
        }
        else if (rule.Upper <= rule.Lower)
        {
            status = ProcessCapabilityStatus.InvalidLimits;
            message = "RuleItem 的 USL 必须严格大于 LSL。";
        }
        else
        {
            target = rule.Target;
            lsl = rule.Lower;
            usl = rule.Upper;
        }

        decimal? mean = null;
        decimal? overallSigma = null;
        decimal? sigma = null;
        ProcessCapabilitySigmaMethod? sigmaMethod = null;
        decimal? cp = null, cpk = null, pp = null, ppk = null, passRatio = null;
        var reasons = new List<string>();

        if (truncated)
        {
            return new ProcessCapabilityCard(
                key.ProductName, key.StandardPartId, key.MachineName, key.SiteName, key.TestNest,
                key.Temperature, key.Parameter, key.ItemCode, key.Unit, rows.Count, valid.Length,
                invalidCount, null, null, null, null, target, lsl, usl, null, null, null, null,
                null, ProcessCapabilityStatus.Truncated, message, trend, distribution);
        }

        if (valid.Length == 0)
        {
            status = status == ProcessCapabilityStatus.Calculated ? ProcessCapabilityStatus.NoData : status;
            reasons.Add("没有有效数值；缺失值计入 invalid，不按零计算。");
        }
        else
        {
            if (invalidCount > 0)
                reasons.Add($"包含 {invalidCount} 个无效或缺失值；这些值不按零计算。");
            mean = ToDecimal(valid.Average(ToDouble));
            if (!mean.HasValue)
                reasons.Add("平均值超出可表示的数值范围。");
            if (valid.Length < ProcessCapabilityContracts.MinimumSamples)
                reasons.Add($"有效样本数 {valid.Length} 少于 {ProcessCapabilityContracts.MinimumSamples}，无法计算样本 sigma。 ");
            else
            {
                overallSigma = SampleSigma(valid);
                if (!overallSigma.HasValue || overallSigma <= 0)
                    reasons.Add("总体样本 sigma 必须为正数。");
                var within = WithinSubgroupSigma(rows);
                if (within.HasValue)
                {
                    sigma = within;
                    sigmaMethod = ProcessCapabilitySigmaMethod.WithinSubgroup;
                }
                else
                {
                    sigma = MovingRangeSigma(rows);
                    if (sigma.HasValue)
                        sigmaMethod = ProcessCapabilitySigmaMethod.MovingRange;
                    else
                        reasons.Add("没有足够连续有效值估计 within sigma 或 moving range sigma。");
                }
            }

            if (lsl.HasValue && usl.HasValue && mean.HasValue)
            {
                try
                {
                    passRatio = valid.Count(value => value >= lsl.Value && value <= usl.Value) / (decimal)valid.Length;
                    if (overallSigma is > 0)
                    {
                        pp = SafeMetric((usl.Value - lsl.Value) / (6m * overallSigma.Value));
                        ppk = SafeMetric(Math.Min((usl.Value - mean.Value) / (3m * overallSigma.Value),
                            (mean.Value - lsl.Value) / (3m * overallSigma.Value)));
                    }
                    if (sigma is > 0)
                    {
                        cp = SafeMetric((usl.Value - lsl.Value) / (6m * sigma.Value));
                        cpk = SafeMetric(Math.Min((usl.Value - mean.Value) / (3m * sigma.Value),
                            (mean.Value - lsl.Value) / (3m * sigma.Value)));
                    }
                }
                catch (OverflowException)
                {
                    reasons.Add("限值或 sigma 超出可表示的数值范围，能力指数不可用。");
                }
                if (pp is null || ppk is null)
                    reasons.Add("Pp/Ppk 需要正的总体样本 sigma。");
                if (cp is null || cpk is null)
                    reasons.Add("Cp/Cpk 需要正的 within sigma。");
            }
            else if (status == ProcessCapabilityStatus.Calculated)
            {
                reasons.Add("缺少严格匹配的 LSL/USL，能力指数不可用。");
            }
        }

        if (status == ProcessCapabilityStatus.Calculated && valid.Length < ProcessCapabilityContracts.MinimumSamples)
            status = ProcessCapabilityStatus.NotEnoughData;
        if (status == ProcessCapabilityStatus.Calculated && (pp is null || cp is null))
            status = ProcessCapabilityStatus.Unavailable;
        if (message is not null && reasons.Count > 0)
            message += " " + string.Join(" ", reasons.Distinct());
        else if (message is null && reasons.Count > 0)
            message = string.Join(" ", reasons.Distinct());

        return new ProcessCapabilityCard(
            key.ProductName, key.StandardPartId, key.MachineName, key.SiteName, key.TestNest,
            key.Temperature, key.Parameter, key.ItemCode, key.Unit, rows.Count, valid.Length,
            invalidCount, mean, sigma, sigmaMethod, overallSigma, target, lsl, usl, cp, cpk,
            pp, ppk, passRatio, status, message, trend, distribution);
    }

    private static CardKey ToKey(Measurement x)
        => new(x.ProductName, x.StandardPartId, x.MachineName, x.SiteName, x.TestNest,
            x.Temperature, x.Parameter, x.ItemCode, x.Unit);

    private static ProcessCapabilityTrendPoint ToTrendPoint(Measurement x)
        => new(x.ResultId, x.TestId, x.TestNo, Utc(x.CurveTime), Utc(x.ReceivedAt),
            x.TestedAt.HasValue ? Utc(x.TestedAt.Value) : null, x.Value, x.Target, x.Lower,
            x.Upper, x.Result);

    private static IQueryable<Measurement> Project(IQueryable<SpcTestResult> query)
        => query.OrderBy(x => x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt)
            .ThenBy(x => x.PartTest.SpcTest.ReceivedAt).ThenBy(x => x.PartTest.SpcTestId).ThenBy(x => x.Id)
            .Select(x => new Measurement(x.Id, x.PartTest.SpcTestId, x.PartTest.SpcTest.TestNo,
                x.PartTest.SpcTest.TestedAt ?? x.PartTest.SpcTest.ReceivedAt, x.PartTest.SpcTest.ReceivedAt,
                x.PartTest.SpcTest.TestedAt, x.PartTest.SpcTest.MachineName, x.PartTest.SpcTest.Machine.Site.Name,
                x.PartTest.TestNestName ?? "", x.PartTest.Temperature, x.PartTest.PartName,
                x.PartTest.StandardPartId, x.ItemCode, x.ItemName, x.Unit, x.Actual, x.Target,
                x.Lower, x.Upper, x.Result));

    private static decimal? SampleSigma(IReadOnlyList<decimal> values)
    {
        if (values.Count < ProcessCapabilityContracts.MinimumSamples) return null;
        var mean = values.Average(ToDouble);
        var sum = values.Sum(x => Math.Pow(ToDouble(x) - mean, 2));
        return ToDecimal(Math.Sqrt(sum / (values.Count - 1)));
    }

    private static decimal? WithinSubgroupSigma(IReadOnlyList<Measurement> rows)
    {
        var groups = rows.Where(x => x.Value.HasValue).GroupBy(x => x.TestId)
            .Select(x => x.Select(y => y.Value!.Value).ToArray())
            .Where(x => x.Length >= 2).ToArray();
        if (groups.Length < 2) return null;
        var denominator = groups.Sum(x => x.Length - 1);
        if (denominator <= 0) return null;
        var sum = groups.Sum(values =>
        {
            var mean = values.Average(ToDouble);
            return values.Sum(x => Math.Pow(ToDouble(x) - mean, 2));
        });
        return ToDecimal(Math.Sqrt(sum / denominator));
    }

    private static decimal? MovingRangeSigma(IReadOnlyList<Measurement> rows)
    {
        var ranges = new List<double>();
        double? previous = null;
        foreach (var row in rows)
        {
            if (!row.Value.HasValue)
            {
                previous = null;
                continue;
            }
            var current = ToDouble(row.Value.Value);
            if (previous.HasValue) ranges.Add(Math.Abs(current - previous.Value));
            previous = current;
        }
        if (ranges.Count == 0) return null;
        var sigma = ranges.Average() / ProcessCapabilityContracts.MovingRangeD2;
        return ToDecimal(sigma);
    }

    private static IReadOnlyList<ProcessCapabilityDistributionBin> BuildDistribution(IReadOnlyList<decimal> values)
    {
        if (values.Count == 0) return [];
        var min = values.Min();
        var max = values.Max();
        if (min == max) return [new ProcessCapabilityDistributionBin(min, max, values.Count)];
        decimal width;
        try { width = (max - min) / 10m; }
        catch (OverflowException) { return []; }
        var bins = new int[10];
        foreach (var value in values)
        {
            var index = (int)Math.Floor((value - min) / width);
            bins[Math.Clamp(index, 0, 9)]++;
        }
        return Enumerable.Range(0, 10).Select(i => new ProcessCapabilityDistributionBin(
            min + width * i, i == 9 ? max : min + width * (i + 1), bins[i])).ToArray();
    }

    private static decimal? SafeMetric(decimal value) => value;

    private static decimal? ToDecimal(double value)
    {
        if (!double.IsFinite(value) || value > (double)decimal.MaxValue || value < (double)decimal.MinValue)
            return null;
        try { return (decimal)value; }
        catch (OverflowException) { return null; }
    }

    private static double ToDouble(decimal value) => (double)value;
    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : AssetService.Name(value);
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
            var fromUtc = new DateTimeOffset(startLocal, zone.GetUtcOffset(startLocal)).UtcDateTime;
            var toUtc = new DateTimeOffset(endLocal, zone.GetUtcOffset(endLocal)).UtcDateTime;
            if (toUtc <= fromUtc)
                throw new BusinessException("站点日期无法转换为有效的左闭右开UTC时间窗口。", 400);
            return (fromUtc, toUtc);
        }
        catch (BusinessException) { throw; }
        catch (ArgumentOutOfRangeException) { throw new BusinessException("站点日期超出可表示的时间范围。", 400); }
        catch (OverflowException) { throw new BusinessException("站点日期转换发生溢出，无法表示UTC时间窗口。", 400); }
        catch (ArgumentException) { throw new BusinessException("站点日期无法转换为可表示的UTC时间窗口。", 400); }
    }
}
