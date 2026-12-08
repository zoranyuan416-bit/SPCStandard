using System.Diagnostics;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SPCStandard.Controllers.Api;

[ApiController, AllowAnonymous, Route("api/system")]
public class SystemController(IHostEnvironment environment, TimeProvider time) : ControllerBase
{
    [HttpGet("version")]
    public IActionResult Version()
    {
        var assembly = typeof(Program).Assembly;
        var info = FileVersionInfo.GetVersionInfo(assembly.Location);
        var informationalVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        return Ok(new
        {
            name = "SPC Standard",
            version = informationalVersion ?? info.ProductVersion ?? assembly.GetName().Version?.ToString(),
            fileVersion = info.FileVersion,
            assemblyVersion = assembly.GetName().Version?.ToString(),
            environment = environment.EnvironmentName,
            contentRoot = environment.ContentRootPath,
            serverTime = time.GetLocalNow().DateTime,
            utcTime = time.GetUtcNow().UtcDateTime
        });
    }
}
