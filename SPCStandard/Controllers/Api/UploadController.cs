using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SPCStandard.Services;

namespace SPCStandard.Controllers.Api;

[ApiController, Authorize, Route("api/spc/tests/upload")]
public class UploadController(FileImportService imports, SpcTestService tests) : ControllerBase
{
    [HttpPost, RequestSizeLimit(5 * 1024 * 1024)]
    public async Task<IActionResult> Upload(IFormFile file, [FromForm] string machineName, [FromForm] string requestId, CancellationToken ct, [FromForm] string? testNest = null, [FromForm] decimal? temperature = null)
    {
        var upload = await imports.ReadAsync(file, machineName, requestId, ct, temperature, testNest);
        var result = await tests.SubmitAsync(upload.Input, User.FindFirstValue(ClaimTypes.NameIdentifier)!, upload.Raw, upload.FileName, upload.Source, ct, upload.Receipt);
        return Ok(TestDetails.From(result));
    }
}
