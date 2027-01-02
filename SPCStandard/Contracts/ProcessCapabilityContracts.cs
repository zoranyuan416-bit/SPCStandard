using SPCStandard.Models;

namespace SPCStandard.Contracts;

/// <summary>
/// Public contract for the independent ProductDay process-capability report.
/// Every metric is nullable: a missing prerequisite is reported in
/// <see cref="ProcessCapabilityCard.Message"/> and never represented by zero.
/// </summary>
public static class ProcessCapabilityContracts
{
    public const string Route = "api/spc/process-capability";
    public const int MaxPoints = 20_000;
    public const int MinimumSamples = 2;
    public const double MovingRangeD2 = 1.128;
}

public enum ProcessCapabilityStatus
{
    Calculated,
    NoData,
    NotEnoughData,
    InvalidLimits,
    Unavailable,
    Truncated
}

public enum ProcessCapabilitySigmaMethod
{
    WithinSubgroup,
    MovingRange
}

public record ProcessCapabilityQueryRequest(
    string? ProductSerialNumber,
    string? MachineName,
    DateOnly Date,
    string TimeZoneId,
    string? ProductName = null,
    string? TestNest = null,
    decimal? Temperature = null,
    string? Parameter = null,
    string? Unit = null,
    int? Year = null,
    int? Month = null);

public record ProcessCapabilityQuerySummary(
    DateOnly? Date,
    int? Year,
    int? Month,
    string TimeZoneId,
    DateTime FromUtc,
    DateTime ToUtcExclusive,
    string? ProductSerialNumber,
    string? ProductName,
    string? MachineName,
    string? TestNest,
    decimal? Temperature,
    string? Parameter,
    string? Unit,
    int TotalRows,
    int ReturnedRows,
    bool Truncated,
    string? Message = null);

public record ProcessCapabilityTrendPoint(
    long ResultId,
    long TestId,
    string TestNo,
    DateTime CurveTime,
    DateTime ReceivedAt,
    DateTime? TestedAt,
    decimal? Value,
    decimal? Target,
    decimal? Lower,
    decimal? Upper,
    SpcStatus Result);

public record ProcessCapabilityDistributionBin(
    decimal Start,
    decimal End,
    int Count);

public record ProcessCapabilityCard(
    string ProductName,
    int StandardPartId,
    string MachineName,
    string SiteName,
    string TestNest,
    decimal Temperature,
    string Parameter,
    string ItemCode,
    string Unit,
    int N,
    int ValidCount,
    int InvalidCount,
    decimal? Mean,
    decimal? Sigma,
    ProcessCapabilitySigmaMethod? SigmaMethod,
    decimal? OverallSigma,
    decimal? Target,
    decimal? Lsl,
    decimal? Usl,
    decimal? Cp,
    decimal? Cpk,
    decimal? Pp,
    decimal? Ppk,
    decimal? PassRatio,
    ProcessCapabilityStatus Status,
    string? Message,
    IReadOnlyList<ProcessCapabilityTrendPoint> Trend,
    IReadOnlyList<ProcessCapabilityDistributionBin> Distribution);

public record ProcessCapabilityResponse(
    ProcessCapabilityQuerySummary Query,
    IReadOnlyList<ProcessCapabilityCard> Cards);
