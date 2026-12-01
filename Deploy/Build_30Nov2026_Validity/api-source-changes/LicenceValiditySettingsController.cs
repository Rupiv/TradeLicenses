using Dapper;
using Gba.TradeLicense.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace Gba.TradeLicense.Api.Controllers.Admin;

[ApiController]
[Authorize]
[AdminOnly]
[Route("api/admin/licence-validity")]
public sealed class LicenceValiditySettingsController : ControllerBase
{
    private readonly IConfiguration _configuration;
    public LicenceValiditySettingsController(IConfiguration configuration) => _configuration = configuration;
    public sealed record UpdateRequest(int Years);

    [HttpGet]
    public async Task<IActionResult> Get()
    {
        using var db = new SqlConnection(_configuration.GetConnectionString("Default"));
        var settings = await LicenceValiditySettings.ReadAsync(db);
        return settings == null
            ? StatusCode(503, new { message = "Licence validity settings are not installed in the database." })
            : Ok(new { years = settings.ValidityYears, settings.ModifiedOn });
    }

    [HttpPut]
    public async Task<IActionResult> Update([FromBody] UpdateRequest request)
    {
        if (request == null || request.Years < 1 || request.Years > 99)
            return BadRequest(new { message = "Enter a whole number of years from 1 to 99." });
        using var db = new SqlConnection(_configuration.GetConnectionString("Default"));
        if (await LicenceValiditySettings.ReadAsync(db) == null)
            return StatusCode(503, new { message = "Licence validity settings are not installed in the database." });
        await db.ExecuteAsync(@"UPDATE dbo.Licence_Validity_Settings
            SET ValidityYears = @years, ModifiedOn = SYSUTCDATETIME(), ModifiedBy = @actor
            WHERE SettingsId = 1", new { years = request.Years, actor = CallerAccess.CallerId(User) });
        return Ok(new { years = request.Years });
    }
}