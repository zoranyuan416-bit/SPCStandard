using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SPCStandard.Contracts;
using SPCStandard.Services;

namespace SPCStandard.Controllers.Api;

/// <summary>
/// Returns one reusable ProductDay report document.  Cookie authentication is
/// intentionally shared with the existing ProductDay API; API-key callers are
/// not admitted by this endpoint.
/// </summary>
[ApiController, Authorize, Route(ProductDayReportContracts.Route)]
public sealed class ProductDayReportController(ProductDayReportSnapshotService reports) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(ProductDayReportSnapshot), StatusCodes.Status200OK)]
    public async Task<ActionResult<ProductDayReportSnapshot>> Get(
        [FromQuery] DateOnly? date,
        [FromQuery] string? productSn = null,
        [FromQuery] string? sn = null,
        [FromQuery] string? product = null,
        [FromQuery] string? productName = null,
        [FromQuery] string? part = null,
        [FromQuery] string? partName = null,
        [FromQuery] string? tester = null,
        [FromQuery] string? machine = null,
        [FromQuery] string? timeZoneId = null,
        [FromQuery] string? siteTimeZone = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = ProductDayChartContracts.DefaultPageSize,
        [FromQuery] int maxPoints = ProductDayChartContracts.MaxPoints,
        [FromQuery] int? year = null,
        [FromQuery] int? month = null,
        CancellationToken ct = default)
    {
        if (date.HasValue && (year.HasValue || month.HasValue))
            throw new BusinessException("date 和 year/month 不能同时提供。", 400);

        var requestedSn = First(productSn, sn);
        var requestedProduct = First(productName, product, partName, part);
        var requestedMachine = First(tester, machine);
        var requestedZone = First(timeZoneId, siteTimeZone);
        var request = new ProductDayChartQueryRequest(requestedSn, requestedMachine,
            date.GetValueOrDefault(), requestedZone ?? string.Empty, page, pageSize, maxPoints,
            requestedProduct, year, month);
        return Ok(await reports.BuildAsync(request, ct));
    }

    private static string? First(params string?[] values)
        => values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim();
}
