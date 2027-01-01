using SPCStandard.Contracts;
using System.Security.Cryptography;
using System.Text;

namespace SPCStandard.Services;

/// <summary>
/// Builds the format-neutral ProductDay report document from exactly one
/// normalized ProductDay query.  Consumers of this service receive immutable
/// data and must not issue their own point queries or recalculate rules.
/// </summary>
public sealed class ProductDayReportSnapshotService(ProductDayChartQuery query, TimeProvider clock)
{
    public async Task<ProductDayReportSnapshot> BuildAsync(
        ProductDayChartQueryRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // QueryForExportAsync evaluates every rule against the complete
        // filtered sequence, then applies the shared 20,000-point display
        // cap.  It is intentionally the only ProductDay query in this method.
        var response = await query.QueryForExportAsync(request, ct);
        var generatedAt = clock.GetUtcNow().UtcDateTime;
        var cards = response.Groups
            .Select(group => ToCard(group, response.Paging.Truncated, response.FromUtc, response.ToUtcExclusive))
            .OrderBy(x => x.Key.Product, StringComparer.Ordinal)
            .ThenBy(x => x.Key.TesterMachine, StringComparer.Ordinal)
            .ThenBy(x => x.Key.Site, StringComparer.Ordinal)
            .ThenBy(x => x.Key.TestNest, StringComparer.Ordinal)
            .ThenBy(x => x.Key.Temperature)
            .ThenBy(x => x.Key.Parameter, StringComparer.Ordinal)
            .ThenBy(x => x.Key.Unit, StringComparer.Ordinal)
            .ToArray();

        var filters = new ProductDayReportFilters(
            request.Year.HasValue || request.Month.HasValue ? null : response.Date,
            request.Year,
            request.Month,
            Normalize(request.ProductSerialNumber),
            Normalize(request.ProductName),
            Normalize(request.MachineName),
            Normalize(request.TimeZoneId) ?? response.TimeZoneId,
            Math.Max(1, request.Page),
            Math.Clamp(request.PageSize, 1, ProductDayChartContracts.MaxPageSize),
            Math.Clamp(request.MaxPoints, 1, ProductDayChartContracts.MaxPoints));

        var metadata = new ProductDayReportQueryMetadata(
            filters.Date,
            filters.Year,
            filters.Month,
            filters.TimeZoneId ?? response.TimeZoneId,
            response.TimeZoneId,
            TimeZoneInfo.Local.Id,
            Utc(response.FromUtc),
            Utc(response.ToUtcExclusive),
            Utc(generatedAt),
            filters,
            FilterFingerprint(filters),
            ProductDayReportContracts.SchemaVersion,
            Utc(response.FromUtc),
            Utc(response.ToUtcExclusive),
            response.Paging.TotalPoints);

        var points = cards.SelectMany(x => x.Points).ToArray();
        var summary = new ProductDayReportSummary(
            response.Paging.TotalPoints,
            response.Paging.ReturnedPoints,
            points.Length,
            response.Paging.Truncated,
            cards.Length,
            cards.Length,
            cards.Select(x => x.Key.Parameter).Distinct(StringComparer.Ordinal).Count(),
            Distinct(cards.Select(x => x.Key.Product)),
            Distinct(cards.Select(x => x.Key.TesterMachine)),
            Distinct(cards.Select(x => x.Key.Site)),
            Distinct(cards.Select(x => x.Key.TestNest)),
            Distinct(cards.Select(x => x.Key.Parameter)),
            Distinct(cards.Select(x => x.Key.Unit)),
            response.Paging.TotalPoints == 0
                ? ProductDayReportStatus.NoData
                : response.Paging.Truncated ? ProductDayReportStatus.Truncated : ProductDayReportStatus.Ready,
            response.Paging.TotalPoints == 0 ? "NoMatchingPoints" : null);

        return new ProductDayReportSnapshot(ProductDayReportContracts.SchemaVersion, metadata, summary, cards);
    }

    private static ProductDayReportCard ToCard(ProductDayChartGroup group, bool truncated,
        DateTime calculatedFromUtc, DateTime calculatedToUtcExclusive)
    {
        var first = group.Points.FirstOrDefault();
        var specification = new ProductDayReportSpecification(
            group.ControlLine.Lower ?? first?.Lower,
            group.ControlLine.Target ?? first?.Target,
            group.ControlLine.Upper ?? first?.Upper,
            group.ControlLine.Status,
            group.ControlLine.Message);
        var rules = ToRules(group.Rules, group.Points, truncated, calculatedFromUtc, calculatedToUtcExclusive);
        var control = group.ControlLine;
        return new ProductDayReportCard(
            new ProductDayReportCardKey(group.ProductName ?? string.Empty, group.MachineName,
                group.SiteName, group.TestNest, group.Temperature, group.Parameter, group.Unit),
            specification,
            new ProductDayReportControlLine(control.Status, control.LCL, control.CL, control.UCL,
                control.Sigma, control.Upper1Sigma, control.Lower1Sigma, control.Upper2Sigma,
                control.Lower2Sigma, control.Source, control.Version, control.EffectiveFromUtc,
                control.EffectiveToUtc, control.MatchKey, control.Message),
            (group.ControlLineSegments ?? Array.Empty<ProductDayChartControlLineSegment>()).ToArray(),
            rules,
            group.Points.ToArray());
    }

    private static ProductDayReportRules ToRules(ProductDayChartRuleSummary source,
        IReadOnlyList<ProductDayChartPoint> points, bool truncated,
        DateTime calculatedFromUtc, DateTime calculatedToUtcExclusive)
    {
        DateTime? visibleFrom = points.Count == 0 ? null : Utc(points.Min(x => x.CurveTime));
        DateTime? visibleTo = points.Count == 0 ? null : Utc(points.Max(x => x.CurveTime));
        var coverage = new ProductDayReportCoverage(
            source.ContextPointCount,
            source.ContextPointCount + points.Count,
            source.ValidPointCount,
            points.Count,
            Utc(calculatedFromUtc),
            Utc(calculatedToUtcExclusive),
            visibleFrom,
            visibleTo,
            truncated);
        return new ProductDayReportRules(
            source.Rule1,
            source.Rule3,
            source.Rule8,
            source.Pts,
            source.Status,
            source.OverallStatus,
            source.Message,
            ToHit(source.Rule1HitEnd),
            ToHit(source.Rule3HitEnd),
            ToHit(source.Rule8HitEnd),
            ToHits(source.Rule1Hits),
            ToHits(source.Rule3Hits),
            ToHits(source.Rule8Hits),
            source.PtsInfo,
            source.ValidPointCount,
            coverage);
    }

    private static ProductDayReportRuleHit? ToHit(ProductDayChartRuleHit? hit)
        => hit is null ? null : new ProductDayReportRuleHit(hit.ResultId, hit.Sequence,
            Utc(hit.CurveTime), hit.BaselineVersion);

    private static IReadOnlyList<ProductDayReportRuleHit> ToHits(
        IReadOnlyList<ProductDayChartRuleHit>? hits)
        => (hits ?? Array.Empty<ProductDayChartRuleHit>()).Select(ToHit)
            .Where(x => x is not null).Cast<ProductDayReportRuleHit>().ToArray();

    private static IReadOnlyList<string> Distinct(IEnumerable<string> values)
        => values.Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal).ToArray();

    private static string? Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string FilterFingerprint(ProductDayReportFilters filters)
    {
        var canonical = string.Join("|", [
            filters.Date?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            filters.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
            filters.Month?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
            filters.ProductSerialNumber ?? "", filters.ProductName ?? "", filters.MachineName ?? "",
            filters.TimeZoneId ?? "", filters.Page.ToString(System.Globalization.CultureInfo.InvariantCulture),
            filters.PageSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
            filters.MaxPoints.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private static DateTime Utc(DateTime value)
        => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
