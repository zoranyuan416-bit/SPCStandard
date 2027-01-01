using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SPCStandard.Contracts;
using SPCStandard.Services;

namespace SPCStandard.Controllers.Api;

/// <summary>
/// ProductDay CSV download.  It deliberately accepts the application cookie
/// scheme only; the machine-ingest API key cannot be used to download reports.
/// </summary>
[ApiController, Authorize(AuthenticationSchemes = ApiKeyAuthentication.IdentityApplicationScheme)]
[Route("api/reports")]
public sealed class ReportExportController(ReportExportService exporter) : ControllerBase
{
    [HttpGet("product-day.csv")]
    [Produces("text/csv")]
    public async Task<IActionResult> ProductDay(
        [FromQuery] DateOnly? date,
        [FromQuery] string? productSn = null,
        [FromQuery] string? sn = null,
        [FromQuery] string? product = null,
        [FromQuery] string? productName = null,
        [FromQuery] string? part = null,
        [FromQuery] string? partName = null,
        [FromQuery] string? tester = null,
        [FromQuery] string? machine = null,
        [FromQuery] string? timeZone = null,
        [FromQuery] string? timeZoneId = null,
        [FromQuery] string? siteTimeZone = null,
        [FromQuery] int? year = null,
        [FromQuery] int? month = null,
        CancellationToken ct = default)
    {
        if (date.HasValue && (year.HasValue || month.HasValue))
            throw new BusinessException("date 和 year/month 不能同时提供。", 400);

        var requestedSn = string.IsNullOrWhiteSpace(productSn) ? sn : productSn;
        var requestedProduct = string.IsNullOrWhiteSpace(productName)
            ? string.IsNullOrWhiteSpace(product) ? string.IsNullOrWhiteSpace(partName) ? part : partName : product
            : productName;
        var requestedMachine = string.IsNullOrWhiteSpace(tester) ? machine : tester;
        var requestedZone = string.IsNullOrWhiteSpace(timeZone)
            ? string.IsNullOrWhiteSpace(timeZoneId) ? siteTimeZone : timeZoneId
            : timeZone;
        // The exporter owns its hard 20,000-point cap.  Page and pageSize are
        // intentionally left at the chart contract defaults and are ignored by
        // the export query path.
        var query = new ProductDayChartQueryRequest(requestedSn, requestedMachine, date.GetValueOrDefault(),
            requestedZone?.Trim() ?? "", ProductName: requestedProduct, Year: year, Month: month);
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.Identity?.Name
            ?? "authenticated-user";
        var result = await exporter.ExportProductDayAsync(new ReportExportRequest(query, actor), ct);
        Response.Headers.ContentDisposition = $"attachment; filename=\"{result.FileName}\"";
        return File(result.Content, "text/csv; charset=utf-8");
    }

    [HttpGet("product-day.xlsx")]
    [Produces("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    public async Task<IActionResult> ProductDayXlsx(
        [FromQuery] DateOnly? date,
        [FromQuery] string? productSn = null,
        [FromQuery] string? sn = null,
        [FromQuery] string? product = null,
        [FromQuery] string? productName = null,
        [FromQuery] string? part = null,
        [FromQuery] string? partName = null,
        [FromQuery] string? tester = null,
        [FromQuery] string? machine = null,
        [FromQuery] string? timeZone = null,
        [FromQuery] string? timeZoneId = null,
        [FromQuery] string? siteTimeZone = null,
        [FromQuery] int? year = null,
        [FromQuery] int? month = null,
        CancellationToken ct = default)
    {
        if (date.HasValue && (year.HasValue || month.HasValue))
            throw new BusinessException("date 和 year/month 不能同时提供。", 400);

        var requestedSn = string.IsNullOrWhiteSpace(productSn) ? sn : productSn;
        var requestedProduct = string.IsNullOrWhiteSpace(productName)
            ? string.IsNullOrWhiteSpace(product) ? string.IsNullOrWhiteSpace(partName) ? part : partName : product
            : productName;
        var requestedMachine = string.IsNullOrWhiteSpace(tester) ? machine : tester;
        var requestedZone = string.IsNullOrWhiteSpace(timeZone)
            ? string.IsNullOrWhiteSpace(timeZoneId) ? siteTimeZone : timeZoneId
            : timeZone;
        var query = new ProductDayChartQueryRequest(requestedSn, requestedMachine, date.GetValueOrDefault(),
            requestedZone?.Trim() ?? "", ProductName: requestedProduct, Year: year, Month: month);
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.Identity?.Name
            ?? "authenticated-user";
        var result = await exporter.ExportProductDayXlsxAsync(new ReportExportRequest(query, actor), ct);
        Response.Headers.ContentDisposition = $"attachment; filename=\"{result.FileName}\"";
        return File(result.Content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    }
}
