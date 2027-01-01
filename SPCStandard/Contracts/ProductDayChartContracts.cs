using SPCStandard.Models;

namespace SPCStandard.Contracts;

/// <summary>
/// Stable public contract for the first product-day chart API.  Values are
/// nullable by design: a missing measurement is a chart break, not zero.
/// </summary>
public static class ProductDayChartContracts
{
    public const string Route = "api/spc/product-day";
    public const int DefaultPageSize = 500;
    public const int MaxPageSize = 2_000;
    public const int MaxPoints = 20_000;
}

public enum ProductDayChartStatus
{
    NotConfigured,
    NotEnoughData,
    InvalidLimits,
    NotCalculated,
    Truncated,
    Ready,
    Calculated
}

public enum ProductDayChartTimeSource
{
    TestedAt,
    ReceivedAt
}

public record ProductDayChartQueryRequest(
    string? ProductSerialNumber,
    string? MachineName,
    DateOnly Date,
    string TimeZoneId,
    int Page = 1,
    int PageSize = ProductDayChartContracts.DefaultPageSize,
    int MaxPoints = ProductDayChartContracts.MaxPoints,
    string? ProductName = null,
    int? Year = null,
    int? Month = null);
public record ProductDayChartPoint(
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
    decimal? Lower,
    decimal? Upper,
    SpcStatus Result,
    string PartName,
    ProductSerialNumberStatus SerialNumberStatus,
    string? ProductSerialNumber,
    string? Message = null);

public record ProductDayChartBaselineRequest(
    string MachineName,
    string SiteName,
    string TestNest,
    decimal Temperature,
    string Parameter,
    string Unit,
    DateOnly Date,
    string TimeZoneId,
    IReadOnlyList<decimal> Values,
    string? ProductName = null,
    DateTime? AtUtc = null);

public record ProductDayChartBaselineResult(
    ProductDayChartStatus Status,
    decimal? Lower = null,
    decimal? Upper = null,
    decimal? Target = null,
    string? Source = null,
    string? Message = null,
    int MinimumSamples = 0,
    decimal? CL = null,
    decimal? Sigma = null,
    decimal? UCL = null,
    decimal? LCL = null,
    decimal? Upper1Sigma = null,
    decimal? Lower1Sigma = null,
    string? Version = null,
    DateTime? EffectiveFromUtc = null,
    DateTime? EffectiveToUtc = null,
    string? MatchKey = null);

public interface IProductDayChartBaselineProvider
{
    Task<ProductDayChartBaselineResult> GetAsync(ProductDayChartBaselineRequest request, CancellationToken ct = default);
}

public record ProductDayChartRuleRequest(
    string MachineName,
    string SiteName,
    string TestNest,
    decimal Temperature,
    string Parameter,
    string Unit,
    DateOnly Date,
    string TimeZoneId,
    IReadOnlyList<ProductDayChartPoint> Points,
    string? ProductName = null,
    ProductDayChartControlLine? ControlLine = null,
    int? ContextPointCount = null);
public enum ProductDayChartPtsSource
{
    LastValidMeasurementOrdinal
}

public record ProductDayChartPts(
    int? Sequence,
    int ValidPointCount,
    ProductDayChartPtsSource Source = ProductDayChartPtsSource.LastValidMeasurementOrdinal,
    ProductDayChartStatus Status = ProductDayChartStatus.NotEnoughData,
    long? ResultId = null,
    DateTime? CurveTime = null,
    bool IsPlaceholder = false,
    DateOnly? LocalDate = null);

public record ProductDayChartRuleHit(
    long ResultId,
    int Sequence,
    DateTime CurveTime,
    string? BaselineVersion = null);

public enum ProductDayChartOverallStatus
{
    NotEnoughData,
    Triggered,
    Pass
}

public record ProductDayChartRuleSummary(
    ProductDayChartStatus Rule1 = ProductDayChartStatus.NotConfigured,
    ProductDayChartStatus Rule3 = ProductDayChartStatus.NotConfigured,
    ProductDayChartStatus Rule8 = ProductDayChartStatus.NotConfigured,
    ProductDayChartStatus Pts = ProductDayChartStatus.NotConfigured,
    ProductDayChartStatus Status = ProductDayChartStatus.NotCalculated,
    string? Message = null,
    ProductDayChartRuleHit? Rule1HitEnd = null,
    ProductDayChartRuleHit? Rule3HitEnd = null,
    ProductDayChartRuleHit? Rule8HitEnd = null,
    IReadOnlyList<ProductDayChartRuleHit>? Rule1Hits = null,
    IReadOnlyList<ProductDayChartRuleHit>? Rule3Hits = null,
    IReadOnlyList<ProductDayChartRuleHit>? Rule8Hits = null,
    ProductDayChartPts? PtsInfo = null,
    int ValidPointCount = 0,
    ProductDayChartOverallStatus OverallStatus = ProductDayChartOverallStatus.NotEnoughData,
    int ContextPointCount = 0);

public interface IProductDayChartRuleService
{
    Task<ProductDayChartRuleSummary> EvaluateAsync(ProductDayChartRuleRequest request, CancellationToken ct = default);
}

public record ProductDayChartControlLine(
    ProductDayChartStatus Status,
    decimal? Lower,
    decimal? Upper,
    decimal? Target,
    string? Source,
    string? Message,
    decimal? CL = null,
    decimal? Sigma = null,
    decimal? UCL = null,
    decimal? LCL = null,
    decimal? Upper1Sigma = null,
    decimal? Lower1Sigma = null,
    string? Version = null,
    DateTime? EffectiveFromUtc = null,
    DateTime? EffectiveToUtc = null,
    string? MatchKey = null,
    decimal? Upper2Sigma = null,
    decimal? Lower2Sigma = null);

public record ProductDayChartControlLineSegment(
    DateTime FromUtc,
    DateTime? ToUtcExclusive,
    ProductDayChartControlLine ControlLine);

public record ProductDayChartGroup(
    string MachineName,
    string SiteName,
    string TestNest,
    decimal Temperature,
    string Parameter,
    string Unit,
    IReadOnlyList<ProductDayChartPoint> Points,
    ProductDayChartControlLine ControlLine,
    ProductDayChartRuleSummary Rules,
    string? ProductName = null,
    IReadOnlyList<ProductDayChartControlLineSegment>? ControlLineSegments = null,
    ProductDayChartPts? Pts = null,
    int ValidPointCount = 0);

/// <summary>
/// TotalPoints counts all filtered matches. Truncated is true on every page
/// only when that count exceeds the effective MaxPoints limit. HasNextPage
/// and NextPage refer only to pages with points within that limit.
/// </summary>
public record ProductDayChartPaging(
    int Page,
    int PageSize,
    int TotalPoints,
    int ReturnedPoints,
    bool HasNextPage,
    bool Truncated,
    int? NextPage);

public record ProductDayChartResponse(
    DateOnly Date,
    string TimeZoneId,
    DateTime FromUtc,
    DateTime ToUtcExclusive,
    string? ProductSerialNumber,
    ProductDayChartPaging Paging,
    IReadOnlyList<ProductDayChartGroup> Groups,
    string? ProductName = null,
    int? Year = null,
    int? Month = null);
