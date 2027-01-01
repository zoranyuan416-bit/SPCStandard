using SPCStandard.Models;

namespace SPCStandard.Contracts;

/// <summary>
/// A format-neutral ProductDay report document.  The chart, CSV and future
/// document writers can all consume this shape without querying the database
/// or re-evaluating SPC rules themselves.
/// </summary>
public static class ProductDayReportContracts
{
    public const string Route = "api/spc/product-day/report";
    public const string SchemaVersion = "product-day-report.v1";
}

public sealed record ProductDayReportFilters(
    DateOnly? Date,
    int? Year,
    int? Month,
    string? ProductSerialNumber,
    string? ProductName,
    string? MachineName,
    string? TimeZoneId,
    int Page,
    int PageSize,
    int MaxPoints);

public sealed record ProductDayReportQueryMetadata(
    DateOnly? Date,
    int? Year,
    int? Month,
    string RequestTimeZone,
    string DisplayTimeZone,
    string SiteTimeZone,
    DateTime FromUtc,
    DateTime ToUtcExclusive,
    DateTime GeneratedAtUtc,
    ProductDayReportFilters Filters,
    string FilterFingerprint = "",
    string CalculationVersion = ProductDayReportContracts.SchemaVersion,
    DateTime? CompleteCalculationFromUtc = null,
    DateTime? CompleteCalculationToUtcExclusive = null,
    int CompletePointCount = 0);

public enum ProductDayReportStatus
{
    Ready,
    NoData,
    Truncated
}

public sealed record ProductDayReportSummary(
    int TotalPoints,
    int ExportedPoints,
    int VisiblePoints,
    bool Truncated,
    int CardCount,
    int GroupCount,
    int ParameterCount,
    IReadOnlyList<string> Products,
    IReadOnlyList<string> Testers,
    IReadOnlyList<string> Sites,
    IReadOnlyList<string> TestNests,
    IReadOnlyList<string> Parameters,
    IReadOnlyList<string> Units,
    ProductDayReportStatus Status,
    string? NoDataReason = null);

public sealed record ProductDayReportCardKey(
    string Product,
    string TesterMachine,
    string Site,
    string TestNest,
    decimal Temperature,
    string Parameter,
    string Unit);

/// <summary>
/// Specification limits are deliberately separate from calculated control
/// lines.  A historical result can retain its own limits even if the current
/// RuleItem is unavailable or invalid.
/// </summary>
public sealed record ProductDayReportSpecification(
    decimal? Lower,
    decimal? Target,
    decimal? Upper,
    ProductDayChartStatus Status = ProductDayChartStatus.Ready,
    string? Message = null);

public sealed record ProductDayReportControlLine(
    ProductDayChartStatus Status,
    decimal? LCL,
    decimal? CL,
    decimal? UCL,
    decimal? Sigma,
    decimal? Upper1Sigma,
    decimal? Lower1Sigma,
    decimal? Upper2Sigma,
    decimal? Lower2Sigma,
    string? Source,
    string? Version,
    DateTime? EffectiveFromUtc,
    DateTime? EffectiveToUtc,
    string? MatchKey,
    string? Message);

public sealed record ProductDayReportCoverage(
    int ContextPointCount,
    int CalculatedPointCount,
    int ValidPointCount,
    int VisiblePointCount,
    DateTime? CalculatedFromUtc,
    DateTime? CalculatedToUtcExclusive,
    DateTime? VisibleFromUtc,
    DateTime? VisibleToUtcExclusive,
    bool Truncated);

public sealed record ProductDayReportRuleHit(
    long ResultId,
    int Sequence,
    DateTime CurveTime,
    string? BaselineVersion);

public sealed record ProductDayReportRules(
    ProductDayChartStatus Rule1,
    ProductDayChartStatus Rule3,
    ProductDayChartStatus Rule8,
    ProductDayChartStatus Pts,
    ProductDayChartStatus Status,
    ProductDayChartOverallStatus OverallStatus,
    string? Message,
    ProductDayReportRuleHit? Rule1HitEnd,
    ProductDayReportRuleHit? Rule3HitEnd,
    ProductDayReportRuleHit? Rule8HitEnd,
    IReadOnlyList<ProductDayReportRuleHit> Rule1Hits,
    IReadOnlyList<ProductDayReportRuleHit> Rule3Hits,
    IReadOnlyList<ProductDayReportRuleHit> Rule8Hits,
    ProductDayChartPts? PtsInfo,
    int ValidPointCount,
    ProductDayReportCoverage Coverage);

public sealed record ProductDayReportCard(
    ProductDayReportCardKey Key,
    ProductDayReportSpecification Specification,
    ProductDayReportControlLine ControlLine,
    IReadOnlyList<ProductDayChartControlLineSegment> ControlSegments,
    ProductDayReportRules Rules,
    IReadOnlyList<ProductDayChartPoint> Points);

public sealed record ProductDayReportSnapshot(
    string SchemaVersion,
    ProductDayReportQueryMetadata Query,
    ProductDayReportSummary Summary,
    IReadOnlyList<ProductDayReportCard> Cards);
