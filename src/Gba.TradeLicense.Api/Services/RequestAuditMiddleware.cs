using System.Diagnostics;
using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient;

namespace Gba.TradeLicense.Api.Services;

// Request metadata only. It does not capture bodies, secrets, query strings or file contents.
public sealed class RequestAuditMiddleware
{
    private readonly RequestDelegate _next;
    public RequestAuditMiddleware(RequestDelegate next) => _next = next;
    public async Task InvokeAsync(HttpContext context, IConfiguration config, ILogger<RequestAuditMiddleware> logger)
    {
        if (!context.Request.Path.StartsWithSegments("/api")) { await _next(context); return; }
        var started = DateTime.UtcNow;
        var timer = Stopwatch.StartNew();
        var failed = false;
        try { await _next(context); }
        catch { failed = true; throw; }
        finally
        {
            timer.Stop();
            try
            {
                var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";
                if (route.Length > 400) route = route[..400];
                long? recordId = null;
                foreach (var key in new[] { "id", "licenceApplicationId", "applicationId", "applicationDocumentID" })
                    if (long.TryParse(Convert.ToString(context.Request.RouteValues[key]), out var id)) { recordId = id; break; }
                var role = context.User.FindFirst(ClaimTypes.Role)?.Value ?? context.User.FindFirst("designation")?.Value;
                if (role?.Length > 100) role = role[..100];
                using var db = new SqlConnection(config.GetConnectionString("Default"));
                await db.ExecuteAsync(@"INSERT dbo.Portal_RequestAudit
                    (OccurredUtc, ActorLoginId, ActorRole, HttpMethod, RoutePattern, RecordId, StatusCode, CorrelationId, DurationMs)
                    VALUES (@started, @actor, @role, @method, @route, @recordId, @status, @correlation, @duration)",
                    new { started, actor = CallerAccess.CallerId(context.User), role, method = context.Request.Method,
                          route, recordId, status = failed ? 500 : context.Response.StatusCode,
                          correlation = context.TraceIdentifier, duration = timer.ElapsedMilliseconds });
            }
            catch (Exception ex) { logger.LogError(ex, "Failed to persist request audit for correlation {AuditCorrelationId}", context.TraceIdentifier); }
        }
    }
}
