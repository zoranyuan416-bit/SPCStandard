using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Contracts;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Services;

/// <summary>
/// Database-backed provider for frozen control-chart baselines.  Values from
/// the queried day are only supplied for minimum-sample validation; they are
/// never used to calculate CL or sigma.
/// </summary>
public sealed class ProductDayChartBaselineProvider(SpcDbContext db) : IProductDayChartBaselineProvider
{
    private readonly Dictionary<string, Task<List<ProductDayChartBaseline>>> keyCache = [];

    public async Task<ProductDayChartBaselineResult> GetAsync(
        ProductDayChartBaselineRequest request,
        CancellationToken ct = default)
    {
        if (request.Date == default)
            return Invalid("基线请求缺少站点日期。");

        if (new[]
            {
                request.ProductName, request.MachineName, request.SiteName,
                request.TestNest, request.Parameter, request.Unit
            }.Any(string.IsNullOrWhiteSpace))
            return Invalid("基线匹配键不完整，产品、Tester、载台、参数和单位均必须提供。");

        DateTime? atUtc = request.AtUtc.HasValue
            ? DateTime.SpecifyKind(request.AtUtc.Value, DateTimeKind.Utc)
            : null;
        DateTime fromUtc;
        DateTime toUtc;
        if (atUtc.HasValue)
        {
            fromUtc = atUtc.Value;
            toUtc = atUtc.Value.AddTicks(1);
        }
        else
        {
            try
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById(request.TimeZoneId);
                if (request.Date == DateOnly.MaxValue)
                    return Invalid("基线请求日期无法表示次日边界。");
                var start = request.Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
                var end = request.Date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
                if (zone.IsInvalidTime(start) || zone.IsInvalidTime(end) ||
                    zone.IsAmbiguousTime(start) || zone.IsAmbiguousTime(end))
                    return Invalid("基线请求的站点日期边界无法安全转换为UTC。");
                fromUtc = TimeZoneInfo.ConvertTimeToUtc(start, zone);
                toUtc = TimeZoneInfo.ConvertTimeToUtc(end, zone);
            }
            catch (TimeZoneNotFoundException)
            {
                return Invalid($"不支持基线请求时区 {request.TimeZoneId}。");
            }
            catch (InvalidTimeZoneException)
            {
                return Invalid($"基线请求时区 {request.TimeZoneId} 无效。");
            }
        }

        var key = MatchKey(request);
        if (!keyCache.TryGetValue(key, out var cached))
        {
            cached = db.ProductDayChartBaselines.AsNoTracking()
                .Where(x => x.ProductName == request.ProductName!.Trim()
                    && x.TesterName == request.MachineName.Trim()
                    && x.SiteName == request.SiteName.Trim()
                    && x.TestNest == request.TestNest.Trim()
                    && x.Temperature == request.Temperature
                    && x.Parameter == request.Parameter.Trim()
                    && x.Unit == request.Unit.Trim())
                .ToListAsync(ct);
            keyCache[key] = cached;
        }
        var allForKey = await cached;

        // EffectiveToUtc is an exclusive boundary.  For a point, the tiny
        // interval also handles an exact EffectiveFromUtc match correctly.
        var matches = atUtc.HasValue
            ? allForKey.Where(x => x.EffectiveFromUtc <= fromUtc
                && (x.EffectiveToUtc == null || x.EffectiveToUtc > fromUtc)).ToList()
            : allForKey.Where(x => x.EffectiveFromUtc < toUtc
                && (x.EffectiveToUtc == null || x.EffectiveToUtc > fromUtc)).ToList();

        if (matches.Count == 0)
            return new ProductDayChartBaselineResult(ProductDayChartStatus.NotConfigured,
                Message: "未找到与产品、Tester、载台、温度、参数、单位和生效范围完全匹配的控制图基线。");
        if (matches.Count > 1)
            return Invalid("控制图基线存在生效范围冲突，无法选择唯一版本。", matches);

        var baseline = matches[0];
        if (string.IsNullOrWhiteSpace(baseline.Version) || string.IsNullOrWhiteSpace(baseline.Source))
            return Invalid("控制图基线缺少版本或来源，无法追溯。", baseline);
        if (baseline.Sigma <= 0 || baseline.MinimumSamples <= 0)
            return Invalid("控制图基线的 sigma 和最小样本数必须为正数。", baseline);
        if (baseline.EffectiveFromUtc == default
            || (baseline.EffectiveToUtc.HasValue && baseline.EffectiveToUtc <= baseline.EffectiveFromUtc))
            return Invalid("控制图基线生效范围无效。", baseline);

        try
        {
            var cl = baseline.CL;
            var sigma = baseline.Sigma;
            var ucl = checked(cl + 3m * sigma);
            var lcl = checked(cl - 3m * sigma);
            var upper1 = checked(cl + sigma);
            var lower1 = checked(cl - sigma);
            var source = baseline.Source.Trim();
            return new ProductDayChartBaselineResult(
                ProductDayChartStatus.Ready,
                Lower: lcl,
                Upper: ucl,
                Target: null,
                Source: source,
                Message: null,
                MinimumSamples: baseline.MinimumSamples,
                CL: cl,
                Sigma: sigma,
                UCL: ucl,
                LCL: lcl,
                Upper1Sigma: upper1,
                Lower1Sigma: lower1,
                Version: baseline.Version.Trim(),
                EffectiveFromUtc: Utc(baseline.EffectiveFromUtc),
                EffectiveToUtc: baseline.EffectiveToUtc is null ? null : Utc(baseline.EffectiveToUtc.Value),
                MatchKey: key);
        }
        catch (OverflowException)
        {
            return Invalid("控制图基线计算控制线时发生数值溢出。", baseline);
        }
    }

    private static ProductDayChartBaselineResult Invalid(string message, params object[] _)
        => new(ProductDayChartStatus.InvalidLimits, Message: message);

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static string MatchKey(ProductDayChartBaselineRequest request)
        => string.Join("|", request.ProductName!.Trim(), request.MachineName.Trim(), request.SiteName.Trim(),
            request.TestNest.Trim(), request.Temperature.ToString(CultureInfo.InvariantCulture),
            request.Parameter.Trim(), request.Unit.Trim());
}

/// <summary>
/// Safe provider retained for callers that explicitly need an unconfigured
/// seam (for example, a deployment that has not installed baseline data).
/// </summary>
public sealed class NotConfiguredProductDayChartBaselineProvider : IProductDayChartBaselineProvider
{
    public Task<ProductDayChartBaselineResult> GetAsync(ProductDayChartBaselineRequest request, CancellationToken ct = default)
        => Task.FromResult(new ProductDayChartBaselineResult(ProductDayChartStatus.NotConfigured, Message: "未配置控制图基线。"));
}

/// <summary>
/// Evaluates the three requested rules against immutable, time-effective
/// baselines.  A missing value or a baseline version change breaks every
/// multi-point window; equality breaks Rule 3 as required by the strict
/// definition.
/// </summary>
public sealed class ProductDayChartRuleService(IProductDayChartBaselineProvider baselines) : IProductDayChartRuleService
{
    private const int Rule3Window = 6;
    private const int Rule8Window = 8;
    internal const int MonthContextLength = Rule8Window - 1;

    private sealed record EvaluatedPoint(
        ProductDayChartPoint Point,
        int Sequence,
        ProductDayChartBaselineResult Baseline);

    public async Task<ProductDayChartRuleSummary> EvaluateAsync(
        ProductDayChartRuleRequest request,
        CancellationToken ct = default)
    {
        if (request.Points.Count == 0)
            return EmptySummary("没有可评估的日内点位。");
        if (request.ControlLine is null && new[]
            {
                request.ProductName, request.MachineName, request.SiteName,
                request.TestNest, request.Parameter, request.Unit
            }.Any(string.IsNullOrWhiteSpace))
            return InvalidSummary("规则匹配键不完整，不能计算规则。");

        var points = request.Points
            .OrderBy(x => x.CurveTime)
            .ThenBy(x => x.ReceivedAt)
            .ThenBy(x => x.TestId)
            .ThenBy(x => x.ResultId)
            .ToArray();
        var firstInRange = request.ContextPointCount.GetValueOrDefault();
        var values = points.Skip(firstInRange).Where(x => x.Value.HasValue).Select(x => x.Value!.Value).ToArray();
        var current = request.ControlLine is { } line
            ? new ProductDayChartBaselineResult(line.Status, Source: line.Source, Message: line.Message,
                CL: line.CL, Sigma: line.Sigma, UCL: line.UCL, LCL: line.LCL,
                Upper1Sigma: line.Upper1Sigma, Lower1Sigma: line.Lower1Sigma, Version: line.Version)
            : null;
        var evaluated = new List<EvaluatedPoint>();
        var baselineStates = new List<ProductDayChartBaselineResult>();
        var baselineByResultId = new Dictionary<long, ProductDayChartBaselineResult>();

        foreach (var (point, index) in points.Select((point, index) => (point, index)))
        {
            if (!point.Value.HasValue)
                continue;
            var baseline = current ?? await ResolveAsync(request, values, point.CurveTime, ct);
            baselineStates.Add(baseline);
            baselineByResultId[point.ResultId] = baseline;
            if (index >= firstInRange)
                evaluated.Add(new EvaluatedPoint(point, index - firstInRange + 1, baseline));
        }

        // Resolve a baseline for an all-null day as well, so the caller can
        // distinguish a configured but data-insufficient chart from an
        // unconfigured chart.
        if (baselineStates.Count == 0)
        {
            var baseline = current ?? await ResolveAsync(request, values, points[0].CurveTime, ct);
            baselineStates.Add(baseline);
        }

        var baselineState = AggregateBaselineState(baselineStates);
        var pts = request.ContextPointCount.HasValue ? null : BuildPts(points);
        var ptsStatus = pts?.Status ?? ProductDayChartStatus.NotCalculated;
        if (baselineState == ProductDayChartStatus.InvalidLimits)
            return new ProductDayChartRuleSummary(
                Rule1: ProductDayChartStatus.InvalidLimits,
                Rule3: ProductDayChartStatus.InvalidLimits,
                Rule8: ProductDayChartStatus.InvalidLimits,
                Pts: ptsStatus,
                Status: ProductDayChartStatus.InvalidLimits,
                Message: current?.Message ?? "控制图基线无效，规则未判定。",
                PtsInfo: pts,
                ValidPointCount: values.Length,
                Rule1Hits: [], Rule3Hits: [], Rule8Hits: []);
        if (baselineState == ProductDayChartStatus.NotConfigured)
            return new ProductDayChartRuleSummary(
                Rule1: ProductDayChartStatus.NotConfigured,
                Rule3: ProductDayChartStatus.NotConfigured,
                Rule8: ProductDayChartStatus.NotConfigured,
                Pts: ptsStatus,
                Status: ProductDayChartStatus.NotCalculated,
                Message: current?.Message ?? "未配置可追溯控制图基线，规则未计算。",
                PtsInfo: pts,
                ValidPointCount: values.Length,
                Rule1Hits: [], Rule3Hits: [], Rule8Hits: []);
        if (baselineState != ProductDayChartStatus.Ready && baselineState != ProductDayChartStatus.Calculated)
            return new ProductDayChartRuleSummary(
                Rule1: baselineState,
                Rule3: baselineState,
                Rule8: baselineState,
                Pts: ptsStatus,
                Status: baselineState,
                Message: "控制图基线暂不可计算规则。",
                PtsInfo: pts,
                ValidPointCount: values.Length,
                Rule1Hits: [], Rule3Hits: [], Rule8Hits: []);

        var minimumSamples = baselineStates.Count == 0 ? 1 : baselineStates.Max(x => Math.Max(1, x.MinimumSamples));
        if (values.Length < minimumSamples)
            return new ProductDayChartRuleSummary(
                Rule1: ProductDayChartStatus.NotEnoughData,
                Rule3: ProductDayChartStatus.NotEnoughData,
                Rule8: ProductDayChartStatus.NotEnoughData,
                Pts: ptsStatus,
                Status: ProductDayChartStatus.NotEnoughData,
                Message: $"有效样本数 {values.Length} 小于规则要求的 {minimumSamples}。",
                PtsInfo: pts,
                ValidPointCount: values.Length,
                Rule1Hits: [], Rule3Hits: [], Rule8Hits: []);

        var rule1Hits = EvaluateRule1(evaluated);
        var rule3Hits = EvaluateRule3(points, baselineByResultId, firstInRange);
        var rule8Hits = EvaluateRule8(points, baselineByResultId, firstInRange);
        var rule3Status = HasWindow(points, baselineByResultId, Rule3Window, firstInRange) ? ProductDayChartStatus.Calculated : ProductDayChartStatus.NotEnoughData;
        var rule8Status = HasWindow(points, baselineByResultId, Rule8Window, firstInRange) ? ProductDayChartStatus.Calculated : ProductDayChartStatus.NotEnoughData;
        var overall = rule3Status == ProductDayChartStatus.NotEnoughData || rule8Status == ProductDayChartStatus.NotEnoughData
            ? ProductDayChartStatus.NotEnoughData
            : ProductDayChartStatus.Calculated;
        var overallStatus = rule1Hits.Count + rule3Hits.Count + rule8Hits.Count > 0
            ? ProductDayChartOverallStatus.Triggered
            : overall == ProductDayChartStatus.Calculated ? ProductDayChartOverallStatus.Pass : ProductDayChartOverallStatus.NotEnoughData;
        var message = overallStatus == ProductDayChartOverallStatus.NotEnoughData
            ? "部分规则缺少连续的有效点位，未显示为通过。"
            : null;
        return new ProductDayChartRuleSummary(
            Rule1: ProductDayChartStatus.Calculated,
            Rule3: rule3Status,
            Rule8: rule8Status,
            Pts: ptsStatus,
            Status: overall,
            Message: message,
            Rule1HitEnd: rule1Hits.LastOrDefault(),
            Rule3HitEnd: rule3Hits.LastOrDefault(),
            Rule8HitEnd: rule8Hits.LastOrDefault(),
            Rule1Hits: rule1Hits,
            Rule3Hits: rule3Hits,
            Rule8Hits: rule8Hits,
            PtsInfo: pts,
            ValidPointCount: values.Length,
            OverallStatus: overallStatus);
    }

    private async Task<ProductDayChartBaselineResult> ResolveAsync(
        ProductDayChartRuleRequest request,
        IReadOnlyList<decimal> values,
        DateTime curveTime,
        CancellationToken ct)
    {
        var result = await baselines.GetAsync(new ProductDayChartBaselineRequest(
            request.MachineName, request.SiteName, request.TestNest, request.Temperature,
            request.Parameter, request.Unit, request.Date, request.TimeZoneId, values,
            request.ProductName, DateTime.SpecifyKind(curveTime, DateTimeKind.Utc)), ct);
        return NormalizeBaseline(result);
    }

    private static ProductDayChartBaselineResult NormalizeBaseline(ProductDayChartBaselineResult result)
    {
        if (result.Status is not (ProductDayChartStatus.Ready or ProductDayChartStatus.Calculated))
            return result;
        if (!result.CL.HasValue || !result.Sigma.HasValue || result.Sigma <= 0
            || string.IsNullOrWhiteSpace(result.Version) || string.IsNullOrWhiteSpace(result.Source)
            || !result.EffectiveFromUtc.HasValue || result.EffectiveFromUtc == default)
            return result with
            {
                Status = ProductDayChartStatus.InvalidLimits,
                Message = "控制图基线缺少可追溯版本、生效时间、CL或正 sigma。"
            };
        try
        {
            var cl = result.CL.Value;
            var sigma = result.Sigma.Value;
            var ucl = checked(cl + 3m * sigma);
            var lcl = checked(cl - 3m * sigma);
            var upper1 = checked(cl + sigma);
            var lower1 = checked(cl - sigma);
            if ((result.UCL.HasValue && result.UCL != ucl)
                || (result.LCL.HasValue && result.LCL != lcl)
                || (result.Upper1Sigma.HasValue && result.Upper1Sigma != upper1)
                || (result.Lower1Sigma.HasValue && result.Lower1Sigma != lower1)
                || (result.Lower.HasValue && result.Lower != lcl)
                || (result.Upper.HasValue && result.Upper != ucl))
                return result with
                {
                    Status = ProductDayChartStatus.InvalidLimits,
                    Message = "控制图基线的控制线不是由 CL±3sigma 和 CL±1sigma 派生。"
                };
            return result with
            {
                Lower = lcl,
                Upper = ucl,
                UCL = ucl,
                LCL = lcl,
                Upper1Sigma = upper1,
                Lower1Sigma = lower1
            };
        }
        catch (OverflowException)
        {
            return result with
            {
                Status = ProductDayChartStatus.InvalidLimits,
                Message = "控制图基线派生控制线时发生数值溢出。"
            };
        }
    }

    private static ProductDayChartPts BuildPts(IReadOnlyList<ProductDayChartPoint> points)
    {
        var validIndex = -1;
        for (var i = points.Count - 1; i >= 0; i--)
        {
            if (points[i].Value.HasValue)
            {
                validIndex = i;
                break;
            }
        }
        if (validIndex < 0)
            return new ProductDayChartPts(null, 0, Status: ProductDayChartStatus.NotEnoughData, IsPlaceholder: points.Count > 0);
        var point = points[validIndex];
        return new ProductDayChartPts(validIndex + 1, points.Count(x => x.Value.HasValue),
            Status: ProductDayChartStatus.Calculated, ResultId: point.ResultId, CurveTime: point.CurveTime);
    }

    private static ProductDayChartStatus AggregateBaselineState(IEnumerable<ProductDayChartBaselineResult> states)
    {
        var list = states.ToArray();
        if (list.Length == 0 || list.Any(x => x.Status == ProductDayChartStatus.NotConfigured))
            return ProductDayChartStatus.NotConfigured;
        if (list.Any(x => x.Status == ProductDayChartStatus.InvalidLimits))
            return ProductDayChartStatus.InvalidLimits;
        if (list.Any(x => x.Status == ProductDayChartStatus.NotEnoughData))
            return ProductDayChartStatus.NotEnoughData;
        if (list.Any(x => x.Status == ProductDayChartStatus.NotCalculated || x.Status == ProductDayChartStatus.Truncated))
            return ProductDayChartStatus.NotCalculated;
        return ProductDayChartStatus.Ready;
    }

    private static List<ProductDayChartRuleHit> EvaluateRule1(IEnumerable<EvaluatedPoint> points)
        => points.Where(x => HasLimits(x.Baseline)
                && (x.Point.Value!.Value < x.Baseline.LCL!.Value || x.Point.Value.Value > x.Baseline.UCL!.Value))
            .Select(x => Hit(x)).ToList();

    private static List<ProductDayChartRuleHit> EvaluateRule3(
        IReadOnlyList<ProductDayChartPoint> points,
        IReadOnlyDictionary<long, ProductDayChartBaselineResult> baselines,
        int firstInRange)
    {
        var hits = new List<ProductDayChartRuleHit>();
        for (var end = Math.Max(firstInRange, Rule3Window - 1); end < points.Count; end++)
        {
            var window = points.Skip(end - Rule3Window + 1).Take(Rule3Window).ToArray();
            if (!UsableWindow(window, baselines))
                continue;
            var direction = decimal.Compare(window[1].Value!.Value, window[0].Value!.Value);
            if (direction == 0)
                continue;
            if (Enumerable.Range(1, window.Length - 1).Any(i =>
                    decimal.Compare(window[i].Value!.Value, window[i - 1].Value!.Value) != direction))
                continue;
            if (HasBaselineSwitch(window, baselines))
                continue;
            hits.Add(new ProductDayChartRuleHit(window[^1].ResultId, end - firstInRange + 1, window[^1].CurveTime,
                baselines[window[^1].ResultId].Version));
        }
        return hits;
    }

    private static List<ProductDayChartRuleHit> EvaluateRule8(
        IReadOnlyList<ProductDayChartPoint> points,
        IReadOnlyDictionary<long, ProductDayChartBaselineResult> baselines,
        int firstInRange)
    {
        var hits = new List<ProductDayChartRuleHit>();
        for (var end = Math.Max(firstInRange, Rule8Window - 1); end < points.Count; end++)
        {
            var window = points.Skip(end - Rule8Window + 1).Take(Rule8Window).ToArray();
            if (!UsableWindow(window, baselines) || HasBaselineSwitch(window, baselines))
                continue;
            if (window.All(point => point.Value < baselines[point.ResultId].Lower1Sigma
                    || point.Value > baselines[point.ResultId].Upper1Sigma))
                hits.Add(new ProductDayChartRuleHit(window[^1].ResultId, end - firstInRange + 1, window[^1].CurveTime,
                    baselines[window[^1].ResultId].Version));
        }
        return hits;
    }

    private static bool HasWindow(
        IReadOnlyList<ProductDayChartPoint> points,
        IReadOnlyDictionary<long, ProductDayChartBaselineResult> baselines,
        int length,
        int firstInRange)
        => points.Count >= length && Enumerable.Range(0, points.Count - length + 1)
            .Any(start =>
            {
                if (start + length <= firstInRange) return false;
                var window = points.Skip(start).Take(length).ToArray();
                return UsableWindow(window, baselines) && !HasBaselineSwitch(window, baselines);
            });

    private static bool UsableWindow(
        IReadOnlyList<ProductDayChartPoint> window,
        IReadOnlyDictionary<long, ProductDayChartBaselineResult> baselines)
        => window.All(x => x.Value.HasValue && baselines.TryGetValue(x.ResultId, out var baseline) && HasLimits(baseline));

    private static bool HasBaselineSwitch(
        IReadOnlyList<ProductDayChartPoint> window,
        IReadOnlyDictionary<long, ProductDayChartBaselineResult> baselines)
        => window.Skip(1).Any(point => !SameBaseline(baselines[window[0].ResultId], baselines[point.ResultId]));

    private static bool SameBaseline(ProductDayChartBaselineResult left, ProductDayChartBaselineResult right)
        => string.Equals(left.Version, right.Version, StringComparison.Ordinal)
            && string.Equals(left.Source, right.Source, StringComparison.Ordinal)
            && left.EffectiveFromUtc == right.EffectiveFromUtc
            && left.EffectiveToUtc == right.EffectiveToUtc;

    private static bool HasLimits(ProductDayChartBaselineResult baseline)
        => baseline.Status is ProductDayChartStatus.Ready or ProductDayChartStatus.Calculated
            && baseline.CL.HasValue && baseline.Sigma is > 0 && baseline.LCL.HasValue && baseline.UCL.HasValue
            && baseline.Lower1Sigma.HasValue && baseline.Upper1Sigma.HasValue;

    private static ProductDayChartRuleHit Hit(EvaluatedPoint point)
        => new(point.Point.ResultId, point.Sequence, point.Point.CurveTime, point.Baseline.Version);

    private static ProductDayChartRuleSummary EmptySummary(string message)
        => new(Rule1: ProductDayChartStatus.NotEnoughData, Rule3: ProductDayChartStatus.NotEnoughData,
            Rule8: ProductDayChartStatus.NotEnoughData, Pts: ProductDayChartStatus.NotEnoughData,
            Status: ProductDayChartStatus.NotEnoughData, Message: message,
            Rule1Hits: [], Rule3Hits: [], Rule8Hits: [], PtsInfo: new ProductDayChartPts(null, 0));

    private static ProductDayChartRuleSummary InvalidSummary(string message)
        => new(Rule1: ProductDayChartStatus.InvalidLimits, Rule3: ProductDayChartStatus.InvalidLimits,
            Rule8: ProductDayChartStatus.InvalidLimits, Pts: ProductDayChartStatus.NotCalculated,
            Status: ProductDayChartStatus.InvalidLimits, Message: message,
            Rule1Hits: [], Rule3Hits: [], Rule8Hits: [], PtsInfo: new ProductDayChartPts(null, 0, Status: ProductDayChartStatus.InvalidLimits));
}

/// <summary>
/// Rule 3 and Rule 8 require point-level baseline identity.  This decorator
/// performs that evaluation while keeping the public service replaceable.
/// </summary>
public sealed class TimeEffectiveProductDayChartRuleService(IProductDayChartBaselineProvider baselines) : IProductDayChartRuleService
{
    private readonly ProductDayChartRuleService inner = new(baselines);

    public async Task<ProductDayChartRuleSummary> EvaluateAsync(ProductDayChartRuleRequest request, CancellationToken ct = default)
    {
        // ProductDayChartRuleService already resolves point-level baselines
        // and enforces missing-value breaks.  Keep this type as the explicit
        // DI seam for deployments that want to decorate or replace it.
        return await inner.EvaluateAsync(request, ct);
    }
}

/// <summary>
/// First-phase compatibility service.  It intentionally never reports a
/// calculated rule result.
/// </summary>
public sealed class NotConfiguredProductDayChartRuleService : IProductDayChartRuleService
{
    public Task<ProductDayChartRuleSummary> EvaluateAsync(ProductDayChartRuleRequest request, CancellationToken ct = default)
        => Task.FromResult(new ProductDayChartRuleSummary(Message: "规则服务尚未配置，未计算。"));
}
