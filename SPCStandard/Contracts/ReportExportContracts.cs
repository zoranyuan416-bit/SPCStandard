namespace SPCStandard.Contracts;

/// <summary>
/// The request accepted by report exporters after controller aliases have been
/// normalized.  Exporters intentionally receive the same query contract used
/// by the ProductDay chart so filtering and rule evaluation cannot diverge.
/// </summary>
public sealed record ReportExportRequest(ProductDayChartQueryRequest Query, string Actor);

public sealed record ReportExportResult(
    byte[] Content,
    string FileName,
    int TotalPoints,
    int ExportedPoints,
    bool Truncated,
    long DurationMilliseconds);
