using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Services;

namespace SPCStandard.Controllers.Api;

[ApiController, Authorize, Route("api/spc/tests")]
public class SpcTestsController(SpcDbContext db, SpcTestService tests, WriteCoordinator writes, TimeProvider time) : ControllerBase
{
    [HttpPost, RequestSizeLimit(1024 * 1024)]
    public async Task<IActionResult> Submit(CancellationToken ct)
    {
        using var buffer = new MemoryStream(); await Request.Body.CopyToAsync(buffer, ct);
        if (buffer.Length > 1024 * 1024) throw new BusinessException("JSON最多1MB。", 413);
        var bytes = buffer.ToArray();
        var receipt = writes.Capture(time);
        TestInput? input;
        try
        {
            using var document = JsonDocument.Parse(bytes);
            RejectDuplicates(document.RootElement);
            input = JsonSerializer.Deserialize<TestInput>(bytes, new JsonSerializerOptions(JsonSerializerDefaults.Web) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow, Converters = { new OffsetTimeConverter() } });
        }
        catch (JsonException) { throw new BusinessException("JSON格式、字段、数值或时间不合法；请使用machineName、partName、itemName名称字段。"); }
        if (input is null) throw new BusinessException("请求不能为空。");
        var test = await tests.SubmitAsync(input, User.FindFirstValue(ClaimTypes.NameIdentifier)!, bytes, "request.json", "JSON", ct, receipt);
        return Ok(TestDetails.From(test));
    }
    private static void RejectDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in element.EnumerateObject()) { if (!names.Add(p.Name)) throw new JsonException(); RejectDuplicates(p.Value); }
        }
        else if (element.ValueKind == JsonValueKind.Array) foreach (var p in element.EnumerateArray()) RejectDuplicates(p);
    }
    [HttpGet]
    public async Task<IActionResult> List(string? machine, string? part, string? result, DateTimeOffset? from, DateTimeOffset? to, int page = 1)
    {
        var query = TestQueries.Filter(db, machine, part, result, from, to);
        var count = await query.CountAsync();
        var rows = await query.OrderByDescending(x => x.Id).Skip((Math.Clamp(page, 1, 100000) - 1) * 50).Take(50)
            .Select(x => new { x.Id, x.TestNo, x.MachineName, x.Result, x.ReceivedAt, x.ExpireAt }).ToListAsync();
        return Ok(new { count, page, rows = rows.Select(x => new { x.Id, x.TestNo, x.MachineName, x.Result, ReceivedAt = DateTime.SpecifyKind(x.ReceivedAt, DateTimeKind.Utc), ExpireAt = x.ExpireAt is { } expiry ? DateTime.SpecifyKind(expiry, DateTimeKind.Utc) : (DateTime?)null }) });
    }
    [HttpGet("{id:long}")]
    public async Task<IActionResult> Detail(long id)
    {
        var test = await db.Tests.AsNoTracking().Include(x => x.Parts).ThenInclude(x => x.Results).SingleOrDefaultAsync(x => x.Id == id);
        return test is null ? NotFound() : Ok(TestDetails.From(test));
    }
    [HttpGet("{id:long}/raw")]
    public async Task<IActionResult> Raw(long id)
    {
        var artifact = await db.Artifacts.AsNoTracking().SingleOrDefaultAsync(x => x.SpcTestId == id);
        return artifact is null ? NotFound() : File(artifact.Content, "application/octet-stream", artifact.FileName);
    }
}
