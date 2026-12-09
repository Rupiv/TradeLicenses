using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace TradeLicence.API.Controllers;

[ApiController]
[Gba.TradeLicense.Api.Services.StaffOnly]
[Gba.TradeLicense.Api.Services.AdminOnly]
[Route("api/admin")]
public class AdminSettingsController : ControllerBase
{
    private readonly string _cs;

    public AdminSettingsController(IConfiguration config)
        => _cs = config.GetConnectionString("Default")!;

    [HttpGet("licence-validity")]
    public async Task<IActionResult> GetLicenceValidity()
    {
        await using var db = new SqlConnection(_cs);
        var years = await db.ExecuteScalarAsync<int?>(
            "SELECT ValidityYears FROM dbo.Licence_Validity_Settings WHERE SettingsId = 1");

        if (years == null)
            return Ok(new { years = 1 });

        return Ok(new { years });
    }

    [HttpPut("licence-validity")]
    public async Task<IActionResult> SetLicenceValidity([FromBody] ValidityRequest req)
    {
        if (req.Years < 1 || req.Years > 99)
            return BadRequest(new { message = "Years must be between 1 and 99." });

        var callerId = Gba.TradeLicense.Api.Services.CallerAccess.CallerId(User) ?? 0;

        await using var db = new SqlConnection(_cs);
        await db.OpenAsync();

        var exists = await db.ExecuteScalarAsync<int>(
            "SELECT COUNT(1) FROM dbo.Licence_Validity_Settings WHERE SettingsId = 1");

        if (exists > 0)
        {
            await db.ExecuteAsync(
                @"UPDATE dbo.Licence_Validity_Settings
                     SET ValidityYears = @Years,
                         ModifiedOn    = SYSUTCDATETIME(),
                         ModifiedBy    = @ModifiedBy
                   WHERE SettingsId = 1",
                new { req.Years, ModifiedBy = callerId });
        }
        else
        {
            await db.ExecuteAsync(
                @"INSERT INTO dbo.Licence_Validity_Settings (SettingsId, ValidityYears, ModifiedBy)
                  VALUES (1, @Years, @ModifiedBy)",
                new { req.Years, ModifiedBy = callerId });
        }

        return Ok(new { years = req.Years });
    }

    public record ValidityRequest(int Years);

    // ───── Session Timeout ─────

    [HttpGet("session-timeout")]
    public async Task<IActionResult> GetSessionTimeout()
    {
        await using var db = new SqlConnection(_cs);
        var minutes = await db.ExecuteScalarAsync<int?>(
            "SELECT TimeoutMinutes FROM dbo.Session_Timeout_Settings WHERE SettingsId = 1");

        return Ok(new { minutes = minutes ?? 120 });
    }

    [HttpPut("session-timeout")]
    public async Task<IActionResult> SetSessionTimeout([FromBody] SessionTimeoutRequest req)
    {
        if (req.Minutes < 15 || req.Minutes > 1440)
            return BadRequest(new { message = "Session timeout must be between 15 and 1440 minutes (24 hours)." });

        var callerId = Gba.TradeLicense.Api.Services.CallerAccess.CallerId(User) ?? 0;

        await using var db = new SqlConnection(_cs);
        await db.OpenAsync();

        var exists = await db.ExecuteScalarAsync<int>(
            "SELECT COUNT(1) FROM dbo.Session_Timeout_Settings WHERE SettingsId = 1");

        if (exists > 0)
        {
            await db.ExecuteAsync(
                @"UPDATE dbo.Session_Timeout_Settings
                     SET TimeoutMinutes = @Minutes,
                         ModifiedOn     = SYSUTCDATETIME(),
                         ModifiedBy     = @ModifiedBy
                   WHERE SettingsId = 1",
                new { req.Minutes, ModifiedBy = callerId });
        }
        else
        {
            await db.ExecuteAsync(
                @"INSERT INTO dbo.Session_Timeout_Settings (SettingsId, TimeoutMinutes, ModifiedBy)
                  VALUES (1, @Minutes, @ModifiedBy)",
                new { req.Minutes, ModifiedBy = callerId });
        }

        return Ok(new { minutes = req.Minutes });
    }

    public record SessionTimeoutRequest(int Minutes);
}
