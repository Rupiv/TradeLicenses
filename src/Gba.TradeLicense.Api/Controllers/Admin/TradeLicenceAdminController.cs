using System.Data;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace TradeLicence.API.Controllers
{
    [Authorize]
    [ApiController]
    [Gba.TradeLicense.Api.Services.StaffOnly]
    [Route("api/trade-licence/admin")]
    public class TradeLicenceAdminController : ControllerBase
    {
        private readonly IConfiguration _configuration;
        private readonly IMemoryCache _memoryCache;
        public TradeLicenceAdminController(IConfiguration configuration, IMemoryCache memoryCache)
        {
            _configuration = configuration;
            _memoryCache = memoryCache;

        }

        private IDbConnection Db()
        {
            return new SqlConnection(
                _configuration.GetConnectionString("Default"));
        }

        // ============================================================
        // ADMIN – GET ALL APPLICATIONS WITH FILTERS
        // ============================================================

        [HttpGet("applications")]
        public async Task<IActionResult> GetApplications(
     int? zoneId,
     int? mohId,
     int? wardId,
     int? licenceApplicationId,
     string? applicationNumber,
     int? corporationId,
     DateTime? fromDate,
     DateTime? toDate,
     int pageNumber = 1,
     int pageSize = 10)
        {
            if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
                return BadRequest(new { message = "From date must be on or before to date." });

            if (pageNumber < 1) pageNumber = 1;
            if (pageSize <= 0) pageSize = 10;
            if (pageSize > 100) pageSize = 100;

            applicationNumber = string.IsNullOrWhiteSpace(applicationNumber)
                ? null
                : applicationNumber.Trim();

            using var con = Db();

            // Single-application lookup (officer "Licence Application Details" page, e.g. the zone
            // approver / Medical Officer of Health): allowed when that application is inside the
            // officer's own jurisdiction - the same check as the other per-application endpoints.
            // The whole-list scoping below would refuse zone/ward-level officers.
            var singleLookup = licenceApplicationId is int lookupId && lookupId > 0
                && !Gba.TradeLicense.Api.Services.CallerAccess.IsAdmin(User);
            if (singleLookup)
            {
                if (!await Gba.TradeLicense.Api.Services.CallerAccess.OfficerMayAccessAsync(
                        con, User, licenceApplicationId!.Value, Gba.TradeLicense.Api.Services.ApplicationIdKind.Submitted))
                    return StatusCode(StatusCodes.Status403Forbidden,
                        new { message = "This application is outside your assigned jurisdiction." });
                corporationId = null;
            }
            else
            {
                // Officers: only their assigned corporation(s), whatever the request says (admin unchanged)
                var (scopedCorporation, deny) = Gba.TradeLicense.Api.Services.ReportScope.ResolveCorporation(
                    await Gba.TradeLicense.Api.Services.ReportScope.GetAsync(con, User), corporationId);
                if (deny != null)
                    return StatusCode(StatusCodes.Status403Forbidden, new { message = deny });
                corporationId = scopedCorporation;
            }

            var parameters = new DynamicParameters();

            parameters.Add("@Action", "LIST");   // ✅ IMPORTANT

            parameters.Add("@ZoneID", zoneId);
            parameters.Add("@MohID", mohId);
            parameters.Add("@WardID", wardId);
            parameters.Add("@LicenceApplicationID", licenceApplicationId);
            parameters.Add("@ApplicationNumber", applicationNumber);
            if (fromDate.HasValue) parameters.Add("@FromDate", fromDate.Value.Date);
            if (toDate.HasValue) parameters.Add("@ToDate", toDate.Value.Date);
            // Only sent when used: the parameter exists once GBA_StoredProcedure_Updates.sql has run
            if (corporationId != null)
                parameters.Add("@CorporationID", corporationId);

            parameters.Add("@PageNumber", pageNumber);
            parameters.Add("@PageSize", pageSize);

            parameters.Add("@TotalCount",
                dbType: DbType.Int32,
                direction: ParameterDirection.Output);

            var data = await con.QueryAsync<dynamic>(
                "sp_GetTradeLicenceApplications_Admin",
                parameters,
                commandType: CommandType.StoredProcedure);

            var totalRecords = parameters.Get<int>("@TotalCount");

            if (singleLookup)
            {
                // Never return anything but the application that passed the jurisdiction check
                data = data.Where(r => r is IDictionary<string, object> row
                    && row.FirstOrDefault(kv => string.Equals(kv.Key, "licenceApplicationID", StringComparison.OrdinalIgnoreCase)).Value is object v
                    && Convert.ToInt64(v) == licenceApplicationId!.Value).ToList();
                totalRecords = data.Count();
            }

            return Ok(new
            {
                Role = "Admin",
                Mode = "LIST",
                TotalRecords = totalRecords,
                PageNumber = pageNumber,
                PageSize = pageSize,
                TotalPages = totalRecords == 0
                    ? 0
                    : (int)Math.Ceiling((double)totalRecords / pageSize),
                Data = data
            });
        }


        [HttpGet("dashboard")]
        public async Task<IActionResult> GetDashboard(
    int? zoneId,
    int? mohId,
    int? wardId,
    int? corporationId)
        {
            using var con = Db();

            var (scopedCorporation, deny) = Gba.TradeLicense.Api.Services.ReportScope.ResolveCorporation(
                await Gba.TradeLicense.Api.Services.ReportScope.GetAsync(con, User), corporationId);
            if (deny != null)
                return StatusCode(StatusCodes.Status403Forbidden, new { message = deny });
            corporationId = scopedCorporation;

            var parameters = new DynamicParameters();

            parameters.Add("@Action", "DASHBOARD"); // ✅ IMPORTANT

            parameters.Add("@ZoneID", zoneId);
            parameters.Add("@MohID", mohId);
            parameters.Add("@WardID", wardId);
            if (corporationId != null)
                parameters.Add("@CorporationID", corporationId);

            parameters.Add("@TotalCount",
                dbType: DbType.Int32,
                direction: ParameterDirection.Output);

            var dashboard = await con.QueryFirstAsync<dynamic>(
                "sp_GetTradeLicenceApplications_Admin",
                parameters,
                commandType: CommandType.StoredProcedure);

            return Ok(new
            {
                Role = "Admin",
                Dashboard = dashboard
            });
        }



        // ============================================================
        // GET ALL ZONES
        // ============================================================
        [HttpGet("zones")]
        public async Task<IActionResult> GetZones()
        {
            using var con = Db();

            var data = await con.QueryAsync(
                "SELECT zoneID, zoneName FROM Master_BBMPZone ORDER BY zoneName");

            return Ok(data);
        }

        // ============================================================
        // GET MOH BY ZONE
        // ============================================================
        [HttpGet("moh-by-zone/{zoneId}")]
        public async Task<IActionResult> GetMohByZone(int zoneId)
        {
            using var con = Db();

            var data = await con.QueryAsync(
                @"SELECT mohcd, mohname 
                  FROM moh 
                  WHERE majzonecd = 
                        (SELECT zoneCode FROM Master_BBMPZone WHERE zoneID = @zoneId)",
                new { zoneId });

            return Ok(data);
        }

        // ============================================================
        // GET WARDS BY ZONE
        // ============================================================
        [HttpGet("wards-by-zone/{zoneId}")]
        public async Task<IActionResult> GetWardsByZone(int zoneId)
        {
            using var con = Db();

            var data = await con.QueryAsync(
                @"SELECT wardID, wardName 
                  FROM Master_BBMPWard 
                  WHERE zoneID = @zoneId",
                new { zoneId });

            return Ok(data);
        }

        // ============================================================
        // SEARCH APPLICATION BY ID
        // ============================================================
        [HttpGet("application/{applicationId}")]
        public async Task<IActionResult> GetApplicationById(int applicationId)
        {
            using var con = Db();

            if (!await Gba.TradeLicense.Api.Services.CallerAccess.MayAccessApplicationAsync(
                    con, User, applicationId, Gba.TradeLicense.Api.Services.ApplicationIdKind.Submitted))
                return Forbid();

            var data = await con.QueryFirstOrDefaultAsync(
                "SELECT * FROM Licence_Application WHERE licenceApplicationID = @applicationId",
                new { applicationId });

            if (data == null)
                return NotFound("Application not found");

            return Ok(data);
        }
    }
}
