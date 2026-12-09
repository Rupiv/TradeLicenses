using Dapper;
using Gba.TradeLicense.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace Gba.TradeLicense.Api.Controllers;

[ApiController, Authorize, AdminOnly, Route("api/audit-activity")]
public class AuditActivityController : ControllerBase
{
    private readonly IConfiguration _config;
    public AuditActivityController(IConfiguration config) => _config = config;

    [HttpGet]
    public async Task<IActionResult> List(DateTime? fromDate, DateTime? toDate, long? actorId, int page = 1, int pageSize = 50)
    {
        if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
            return BadRequest(new { message = "From date must be on or before to date." });
        page = Math.Clamp(page, 1, 1000000);
        pageSize = Math.Clamp(pageSize, 1, 100);
        using var db = new SqlConnection(_config.GetConnectionString("Default"));
        var p = new { fromDate = fromDate?.Date, toDate = toDate?.Date, actorId, offset = (page - 1) * pageSize, pageSize };
        const string filter = @" WHERE (@fromDate IS NULL OR OccurredUtc >= @fromDate)
            AND (@toDate IS NULL OR CONVERT(date, OccurredUtc) <= @toDate)
            AND (@actorId IS NULL OR ActorLoginId = @actorId)";
        using var result = await db.QueryMultipleAsync(
            "SELECT COUNT_BIG(*) FROM dbo.Portal_RequestAudit" + filter +
            "; SELECT AuditId AS auditId, OccurredUtc AS occurredUtc, ActorLoginId AS actorLoginId, ActorRole AS actorRole, HttpMethod AS httpMethod, RoutePattern AS routePattern, RecordId AS recordId, StatusCode AS statusCode, CorrelationId AS correlationId, DurationMs AS durationMs FROM dbo.Portal_RequestAudit" + filter +
            " ORDER BY AuditId DESC OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY;", p);
        return Ok(new { total = await result.ReadFirstAsync<long>(), rows = await result.ReadAsync() });
    }
}
