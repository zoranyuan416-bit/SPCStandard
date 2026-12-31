using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SPCStandard.Contracts;
using SPCStandard.Services;

namespace SPCStandard.Controllers.Api;

[ApiController, Authorize, Route(ProductDayChartContracts.Route)]
public sealed class ProductDayChartController(ProductDayChartQuery query) : ControllerBase
{
    /// <summary>
    /// Returns chart points for one site-local day or calendar month. The query is read
    /// only and uses the same application cookie authorization as the other
    /// SPC APIs.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(ProductDayChartResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ProductDayChartResponse>> Get(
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
        CancellationToken ct = default,
        [FromQuery] int? year = null,
        [FromQuery] int? month = null)
    {
        if (date.HasValue && (year.HasValue || month.HasValue))
            throw new BusinessException("date 和 year/month 不能同时提供。", 400);
        var requestedSn = string.IsNullOrWhiteSpace(productSn) ? sn : productSn;
        var requestedProduct = string.IsNullOrWhiteSpace(productName)
            ? string.IsNullOrWhiteSpace(product) ? string.IsNullOrWhiteSpace(partName) ? part : partName : product
            : productName;
        var requestedMachine = string.IsNullOrWhiteSpace(tester) ? machine : tester;
        var requestedZone = string.IsNullOrWhiteSpace(timeZoneId) ? siteTimeZone : timeZoneId;
        var request = new ProductDayChartQueryRequest(requestedSn, requestedMachine, date.GetValueOrDefault(),
            requestedZone?.Trim() ?? "", page, pageSize, maxPoints, requestedProduct, year, month);
        return Ok(await query.QueryAsync(request, ct));
    }
}
