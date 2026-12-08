using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using SPCStandard.Services;

namespace SPCStandard.Controllers.Api;

[ApiController, Authorize(AuthenticationSchemes = ApiKeyAuthentication.AllowedSchemes), Route("api/machines")]
public class MachinesController(MachineSpcService states) : ControllerBase
{
    [HttpGet("{machineId:int}/spc-status")]
    public async Task<IActionResult> Status(int machineId)
    {
        var row = (await states.GetAsync(machineId)).SingleOrDefault();
        return row is null ? NotFound() : Ok(row);
    }
    [HttpGet("spc-status")]
    public async Task<IActionResult> All() => Ok(await states.GetAsync());
    [HttpGet("by-name/spc-status")]
    public async Task<IActionResult> ByName([FromQuery] string name)
    {
        var row = (await states.GetAsync(name: name)).SingleOrDefault();
        return row is null ? NotFound() : Ok(row);
    }
}
