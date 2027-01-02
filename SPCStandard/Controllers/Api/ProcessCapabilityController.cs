using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SPCStandard.Contracts;
using SPCStandard.Services;

namespace SPCStandard.Controllers.Api;

/// <summary>
/// Cookie-authenticated ProductDay process-capability analysis.  This route is
/// independent from ProductDayChart and does not alter chart rule behaviour.
/// </summary>
[ApiController, Authorize, Route(ProcessCapabilityContracts.Route)]
public sealed class ProcessCapabilityController(ProcessCapabilityService service) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(ProcessCapabilityResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ProcessCapabilityResponse>> Get(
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
        [FromQuery] string? testNest = null,
        [FromQuery] string? nest = null,
        [FromQuery] decimal? temperature = null,
        [FromQuery] decimal? temp = null,
        [FromQuery] string? parameter = null,
        [FromQuery] string? item = null,
        [FromQuery] string? itemName = null,
        [FromQuery] string? unit = null,
        [FromQuery] int? year = null,
        [FromQuery] int? month = null,
        CancellationToken ct = default)
    {
        if (date.HasValue && (year.HasValue || month.HasValue))
            throw new BusinessException("date 和 year/month 不能同时提供。", 400);
        var requestedProduct = First(productName, product, partName, part);
        var request = new ProcessCapabilityQueryRequest(
            First(productSn, sn),
            First(tester, machine),
            date.GetValueOrDefault(),
            First(timeZoneId, siteTimeZone) ?? "",
            requestedProduct,
            First(testNest, nest),
            temperature ?? temp,
            First(parameter, itemName, item),
            string.IsNullOrWhiteSpace(unit) ? null : unit.Trim(),
            year,
            month);
        return Ok(await service.QueryAsync(request, ct));
    }

    private static string? First(params string?[] values)
        => values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim();
}
