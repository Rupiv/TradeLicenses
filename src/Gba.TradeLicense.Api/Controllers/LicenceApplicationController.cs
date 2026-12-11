using System.Data;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Gba.TradeLicense.Application.Models;
using System.Threading.Tasks;
using System.Threading;
using Microsoft.Extensions.Configuration;
using System;
using System.Linq;
using Gba.TradeLicense.Api.Services;

[ApiController]
[Route("api/licence-application")]
public class LicenceApplicationController : ControllerBase
{
    private readonly IConfiguration _config;
    private readonly ApplicationSmsNotifier _smsNotifier;

    public LicenceApplicationController(IConfiguration config, ApplicationSmsNotifier smsNotifier)
    {
        _config = config;
        _smsNotifier = smsNotifier;
    }

    private IDbConnection CreateConnection()
        => new SqlConnection(_config.GetConnectionString("Default"));

    // Traders: only their own applications. Officers: only applications in their GBA jurisdiction.
    private async Task<bool> TraderMayNotAccess(IDbConnection db, long licenceApplicationId,
        ApplicationIdKind kind = ApplicationIdKind.Any)
        => !await CallerAccess.MayAccessApplicationAsync(db, User, licenceApplicationId, kind);

    private bool TraderActsForSomeoneElse(long loginId)
        => CallerAccess.IsTrader(User) && CallerAccess.CallerId(User) != loginId;

    private static bool IsRenewalLabel(string? licenseType)
        => string.Equals(licenseType?.Trim(), LicenceRenewalRules.LicenseTypeRenewal, StringComparison.OrdinalIgnoreCase);

    private static string? InvalidHp(LicenceApplicationUpsertDto dto)
        => LicenceFeeCalculator.ValidateHp(dto.PowerHP, "Seeking Power Licence (HP)")
           ?? LicenceFeeCalculator.ValidateHp(dto.GeneratorHP, "Installed Generator (HP)");

    private static async Task<bool> MissingPowerStorageAsync(IDbConnection db, LicenceApplicationUpsertDto dto)
        => ((dto.PowerHP ?? 0) > 0 || (dto.GeneratorHP ?? 0) > 0)
           && await db.ExecuteScalarAsync<int>("SELECT CASE WHEN OBJECT_ID(N'dbo.Licence_Application_PowerHP', N'U') IS NULL THEN 1 ELSE 0 END") == 1;

    // ================= INSERT DRAFT =================
    [HttpPost("draft")]
    public async Task<IActionResult> InsertDraft(
        [FromBody] LicenceApplicationUpsertDto dto,
        CancellationToken ct)
    {
        if (TraderActsForSomeoneElse(dto.LoginID))
            return Forbid();
        // the entry origin is the trader too (the form sends the same id)
        if (CallerAccess.IsTrader(User) && dto.EntryOriginLoginID != 0 && TraderActsForSomeoneElse(dto.EntryOriginLoginID))
            return Forbid();
        if (InvalidHp(dto) is string hpError)
            return BadRequest(new { Message = hpError });
        // Renewal drafts are created only by LicenceRenewalController (linked to the licence renewed)
        if (IsRenewalLabel(dto.LicenseType))
            dto = dto with { LicenseType = "" };

        using var db = CreateConnection();

        if (await MissingPowerStorageAsync(db, dto))
            return StatusCode(503, new { Message = "Power details cannot be saved right now. Please contact support before making payment." });

        // A draft may only be attached to a licence record the caller may use (stops a trader from
        // linking someone else's record and thereby becoming its owner)
        if (dto.TradeLicenceID > 0 && !await CallerAccess.MayAccessLicenceAsync(db, User, dto.TradeLicenceID))
            return Forbid();

        var id = await LicenceDraftWriter.InsertApplicationDraftAsync(db, dto);

        await PowerHpStore.SaveAsync(db, id, dto.PowerHP, dto.GeneratorHP, CallerAccess.CallerId(User));

        return Ok(new { LicenceApplicationID = id });
    }

    // ================= UPDATE DRAFT =================
    [HttpPut("draft/{id:long}")]
    public async Task<IActionResult> UpdateDraft(
        long id,
        [FromBody] LicenceApplicationUpsertDto dto,
        CancellationToken ct)
    {
        if (InvalidHp(dto) is string hpError)
            return BadRequest(new { Message = hpError });

        try
        {
        using var db = CreateConnection();
        if (await TraderMayNotAccess(db, id, ApplicationIdKind.Draft))
            return Forbid();

        // Renewal draft: the renewed period, years and trade type are fixed by the renewal (server
        // values, whatever the browser sends). Any other draft cannot call itself a renewal.
        var renewal = await LicenceRenewalStore.GetByDraftAsync(db, id);
        if (renewal != null)
        {
            var sourceTradeType = await db.ExecuteScalarAsync<int?>(
                "SELECT tradeTypeID FROM dbo.Licence_Application WHERE licenceApplicationID = @sourceId",
                new { sourceId = renewal.SourceLicenceApplicationID });
            dto = dto with
            {
                // load may be declared higher than the licence's recorded load, never lower (fee floor)
                PowerHP = Math.Max(dto.PowerHP ?? renewal.SourcePowerHP, renewal.SourcePowerHP),
                GeneratorHP = Math.Max(dto.GeneratorHP ?? renewal.SourceGeneratorHP, renewal.SourceGeneratorHP),
                LicenseType = LicenceRenewalRules.LicenseTypeRenewal,
                NoOfYearsApplied = renewal.NoOfYears,
                LicenceFromDate = renewal.RenewalFrom,
                LicenceToDate = renewal.RenewalTo,
                TradeTypeID = sourceTradeType ?? dto.TradeTypeID
            };
        }
        else if (IsRenewalLabel(dto.LicenseType))
        {
            dto = dto with { LicenseType = "" };
        }

        if (await MissingPowerStorageAsync(db, dto))
            return StatusCode(503, new { Message = "Power details cannot be saved right now. Please contact support before making payment." });

        db.Open();
        using var transaction = db.BeginTransaction();

        // Saving draft fields must preserve the workflow status. The procedure's
        // optional status parameter defaults to NULL when it is omitted.
        // currentStatus is written by the same UPDATE, so keep it too (it would otherwise become NULL).
        var current = await db.QuerySingleOrDefaultAsync<(int StatusId, int? CurrentStatus)?>(new CommandDefinition(
            "SELECT licenceApplicationStatusID, currentStatus FROM dbo.Licence_Application_Temp WITH (UPDLOCK, HOLDLOCK) WHERE licenceApplicationID = @id",
            new { id }, transaction, cancellationToken: ct));
        if (current == null)
            return NotFound(new { Message = "Application draft not found." });
        var statusId = (int?)current.Value.StatusId;

        await db.ExecuteAsync(
            "usp_LicenceApplication_CRUD",
            new
            {
                Action = "UPDATE",
                LicenceApplicationID = id,
                LicenceApplicationStatusID = statusId.Value,
                CurrentStatus = current.Value.CurrentStatus,

                dto.TradeTypeID,

                BescomRRNumber = dto.BescomRRNumber ?? "",
                GSTNumber = dto.GSTNumber ?? "",
                PANNumber = dto.PANNumber ?? "",

                dto.LicenceFromDate,
                dto.LicenceToDate,

                dto.InspectingOfficerID,
                LicenseType = dto.LicenseType ?? "",
                dto.ApplicantRepersenting,
                JathaStatus = dto.JathaStatus ?? "",
                dto.DocsSubmitted,
                ChallanNo = dto.ChallanNo ?? "",
                dto.NoOfYearsApplied,
                dto.IsParkingAreaProvided
            },
            transaction: transaction,
            commandType: CommandType.StoredProcedure
        );

        await PowerHpStore.SaveAsync(db, id, dto.PowerHP, dto.GeneratorHP, CallerAccess.CallerId(User), transaction);

        transaction.Commit();

        return Ok(new { Updated = true });
        }
        catch (Exception ex)
        {
            return BadRequest(new { Message = CallerAccess.SafeDbMessage(ex, "Failed to update application draft. Please try again.") });
        }
    }

    // ================= GET BY ID =================
    [HttpGet("{id:long}")]
    public async Task<IActionResult> GetById(long id, CancellationToken ct)
    {
        using var db = CreateConnection();
        if (!await CallerAccess.MayAccessEitherKindAsync(db, User, id))
            return Forbid();

        var result = await db.QueryFirstOrDefaultAsync<dynamic>(
            "usp_LicenceApplication_CRUD",
            new
            {
                Action = "GET_BY_ID",
                LicenceApplicationID = id
            },
            commandType: CommandType.StoredProcedure
        );

        if (result == null)
            return NotFound();

        return Ok(result);
    }
    public class DbResponse
    {
        public bool Submitted { get; set; }
        public string Message { get; set; }
        public string ApplicationNumber { get; set; }
        public long? LicenceApplicationID { get; set; }
        public int? ErrorLine { get; set; }
        public string ErrorProcedure { get; set; }
    }

    // ================= SEARCH =================
    [HttpGet("search")]
    [StaffOnly]
    public async Task<IActionResult> Search([FromQuery] string? q, CancellationToken ct)
    {
        using var db = CreateConnection();

        var list = await db.QueryAsync<dynamic>(
            "usp_LicenceApplication_CRUD",
            new
            {
                Action = "SEARCH",
                SearchText = q
            },
            commandType: CommandType.StoredProcedure
        );

        return Ok(list);
    }

    // ================= DELETE DRAFT =================
    [HttpDelete("draft/{id:long}")]
    public async Task<IActionResult> DeleteDraft(long id, CancellationToken ct)
    {
        using var db = CreateConnection();
        if (!CallerAccess.IsTrader(User))
            return Forbid();
        if (await TraderMayNotAccess(db, id, ApplicationIdKind.Draft))
            return Forbid();

        db.Open();
        using var transaction = db.BeginTransaction(IsolationLevel.Serializable);
        var lockResult = await db.ExecuteScalarAsync<int>(
            @"DECLARE @result int; EXEC @result = sys.sp_getapplock @Resource = @resource,
                 @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;
              SELECT @result;", new { resource = $"trade-licence-payment-draft:{id}" }, transaction);
        if (lockResult < 0)
            return Conflict(new { Message = "This application is busy. Please try again." });
        var draft = await db.QuerySingleOrDefaultAsync<(int StatusId, string? ReceiptNumber, long TradeLicenceId, long LoginId)?>(
            @"SELECT licenceApplicationStatusID AS StatusId, receiptNumber AS ReceiptNumber,
                     tradeLicenceID AS TradeLicenceId, loginID AS LoginId
              FROM dbo.Licence_Application_Temp WITH (UPDLOCK, HOLDLOCK)
              WHERE licenceApplicationID = @id", new { id }, transaction);
        if (draft == null) return NotFound(new { Message = "Draft not found." });
        if (draft.Value.StatusId != 1 || !string.IsNullOrWhiteSpace(draft.Value.ReceiptNumber))
            return Conflict(new { Message = "Only unpaid draft applications can be deleted." });

        var hasSubmissionOrPayment = await db.ExecuteScalarAsync<int>(
            @"SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.Licence_Application
                  WHERE tradeLicenceID = @tradeId AND loginID = @loginId)
              OR EXISTS (SELECT 1 FROM dbo.Payment_Audit_Log
                  WHERE LicenceApplicationId = @id)
              OR EXISTS (SELECT 1 FROM dbo.Licence_Payments_Temp
                  WHERE licenceApplicationID = @id) THEN 1 ELSE 0 END",
            new { id, tradeId = draft.Value.TradeLicenceId, loginId = draft.Value.LoginId }, transaction);
        if (hasSubmissionOrPayment != 0)
            return Conflict(new { Message = "This application has a payment attempt or submission and cannot be deleted. Please contact support." });

        var isRenewal = await db.ExecuteScalarAsync<int>(
            @"DECLARE @found int = 0;
              IF OBJECT_ID(N'dbo.Licence_Renewal', N'U') IS NOT NULL
                  EXEC sys.sp_executesql N'SELECT @value = CASE WHEN EXISTS (SELECT 1 FROM dbo.Licence_Renewal WHERE draftLicenceApplicationID = @draftId) THEN 1 ELSE 0 END',
                      N'@draftId bigint, @value int OUTPUT', @draftId = @id, @value = @found OUTPUT;
              SELECT @found;", new { id }, transaction);
        if (isRenewal != 0)
            return Conflict(new { Message = "This is a renewal draft and cannot be deleted here. Please contact support." });

        // These two tables have NO ACTION foreign keys to the draft header. Remove their rows
        // within the same transaction so an error leaves the entire draft intact. Payment rows
        // are never deleted; their presence blocks deletion above.
        await db.ExecuteAsync(
            @"DELETE FROM dbo.Licence_TradeDetails_Temp WHERE licenceApplicationID = @id;
              DELETE FROM dbo.Licence_PowerDetails_Temp WHERE licenceApplicationID = @id;",
            new { id }, transaction);

        // HP storage is optional on older databases. Use dynamic SQL to avoid referencing an
        // absent table at compile time.
        await db.ExecuteAsync(
            @"IF OBJECT_ID(N'dbo.Licence_Application_PowerHP', N'U') IS NOT NULL
                  EXEC sys.sp_executesql N'DELETE FROM dbo.Licence_Application_PowerHP WHERE LicenceApplicationID = @draftId',
                       N'@draftId bigint', @draftId = @id;", new { id }, transaction);

        await db.ExecuteAsync(
            "usp_LicenceApplication_CRUD",
            new
            {
                Action = "DELETE_TEMP",
                LicenceApplicationID = id
            },
            transaction: transaction,
            commandType: CommandType.StoredProcedure
        );

        var remaining = await db.ExecuteScalarAsync<int>(
            "SELECT COUNT(1) FROM dbo.Licence_Application_Temp WHERE licenceApplicationID = @id", new { id }, transaction);
        if (remaining != 0)
            return Conflict(new { Message = "The draft could not be deleted. Please contact support." });
        transaction.Commit();

        return Ok(new { Deleted = true });
    }

    // ================= PAYMENT SUCCESS =================
    [HttpPost("payment-success/{id:long}")]
    public async Task<IActionResult> PaymentSuccess(long id, CancellationToken ct)
    {
        using var db = CreateConnection();
        if (await TraderMayNotAccess(db, id, ApplicationIdKind.Draft))
            return Forbid();

        // 🔐 Never take "paid" from the browser: the gateway response must already have been
        // verified and logged by payment/payment-success (which runs before this page loads).
        if (!await CallerAccess.HasVerifiedPaymentAsync(db, id))
            return BadRequest(new { Message = "Payment for this application is not completed yet." });

        // The SP throws when the receipt is already set (idempotency guard).
        // PaymentController.PaymentSuccess sets it before the redirect, so this
        // second call from the frontend payment-success page will always hit that
        // guard.  Return the existing receipt instead of surfacing the error.
        var existing = await db.QueryFirstOrDefaultAsync<dynamic>(
            "SELECT receiptNumber, receiptSecurityCode FROM dbo.Licence_Application_Temp WHERE licenceApplicationID = @id AND receiptNumber IS NOT NULL",
            new { id });
        if (existing != null)
        {
            return Ok(new
            {
                PaymentSuccess = true,
                ReceiptNumber = (string)existing.receiptNumber,
                ReceiptSecurityCode = (string)existing.receiptSecurityCode
            });
        }

        var result = await db.QuerySingleAsync<dynamic>(
            "usp_LicenceApplication_CRUD",
            new
            {
                Action = "PAYMENT_SUCCESS",
                LicenceApplicationID = id
            },
            commandType: CommandType.StoredProcedure
        );

        return Ok(new
        {
            PaymentSuccess = true,
            result.ReceiptNumber,
            result.ReceiptSecurityCode
        });
    }

    // ================= FINAL SUBMIT =================
    [HttpPost("submit/{id:long}")]
    public async Task<IActionResult> FinalSubmit(long id, CancellationToken ct)
    {
        using var db = CreateConnection();
        if (await TraderMayNotAccess(db, id, ApplicationIdKind.Draft))
            return Forbid();

        // Payment-before-submission: only a gateway-verified payment may be submitted.
        if (!await CallerAccess.HasVerifiedPaymentAsync(db, id))
            return BadRequest(new DbResponse
            {
                Submitted = false,
                Message = "Payment for this application is not completed yet."
            });

        var result = await db.QueryFirstOrDefaultAsync<DbResponse>(
            "usp_LicenceApplication_CRUD",
            new
            {
                Action = "FINAL_SUBMIT",
                licenceApplicationID = id
            },
            commandType: CommandType.StoredProcedure
        );

        // safety check (DB returned nothing)
        if (result == null)
        {
            return BadRequest(new DbResponse
            {
                Submitted = false,
                Message = "No response from database."
            });
        }

        // procedure internals (line number / procedure name) are not for the browser
        result.ErrorLine = null;
        result.ErrorProcedure = null!;

        // 📩 APP_RECEIVED SMS (only on the first successful submit, not on "already submitted")
        if (result.Submitted)
        {
            await _smsNotifier.ApplicationReceivedAsync(id, result.ApplicationNumber);
            // Renewal: the verified payment issues the 90-day provisional licence (LicenceRenewalRules)
            if (await LicenceRenewalStore.GetByDraftAsync(db, id) != null)
                await _smsNotifier.ProvisionalIssuedAsync(id, result.ApplicationNumber);
        }

        // return exactly what SQL sends
        return Ok(result);
    }




    // ================= MY APPLICATIONS (PAGINATED) =================
    // The signed-in trader's submitted applications. The owner comes from the token only.
    [HttpGet("mine")]
    public async Task<IActionResult> GetMine(
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
    {
        if (!CallerAccess.IsTrader(User) || CallerAccess.CallerId(User) is not long me)
            return Forbid();
        return await ListOwnedAsync(me, pageNumber, pageSize, search, ct);
    }

    // ================= GET BY LOGIN (PAGINATED) =================
    // Kept for existing clients. Traders: only their own id; admin: any trader; other officers: 403.
    [HttpGet("by-login/{loginId:int}")]
    public async Task<IActionResult> GetByLogin(
     int loginId,
     [FromQuery] int pageNumber = 1,
     [FromQuery] int pageSize = 10,
     [FromQuery] string? search = null,
     CancellationToken ct = default)
    {
        if (!CallerAccess.MayListApplicationsOf(User, loginId))
            return Forbid();
        return await ListOwnedAsync(loginId, pageNumber, pageSize, search, ct);
    }

    /// <summary>
    /// Submitted applications owned by <paramref name="ownerId"/>, filtered in SQL with the same
    /// ownership rule every per-application check uses (CallerAccess.OwnedSubmittedWhere).
    /// Replaces usp_LicenceApplication_GetByLogin_Paged, whose own filter returned other traders'
    /// applications.
    /// </summary>
    private async Task<IActionResult> ListOwnedAsync(long ownerId, int pageNumber, int pageSize, string? search, CancellationToken ct)
    {
        if (pageNumber < 1) pageNumber = 1;
        if (pageSize <= 0) pageSize = 10;
        if (pageSize > 100) pageSize = 100;
        search = (search ?? string.Empty).Trim();
        if (search.Length > 100) search = search[..100];

        using var db = CreateConnection();
        var mobile = await CallerAccess.OwnerMobileAsync(db, User, ownerId);

        var rows = (await db.QueryAsync(new CommandDefinition(
            $@"SELECT COUNT(1) OVER () AS TotalRecords,
                      la.licenceApplicationID, la.applicationNumber, la.applicationSubmitDate,
                      la.tradeLicenceID, la.licenceFromDate, la.NoOfYearsApplied,
                      la.licenceApplicationStatusID, la.receiptNumber, la.receiptDate,
                      COALESCE(mp.licenceProcessName, las.licenceApplicationStatusName) AS licenceApplicationStatusName,
                      lcs.statusDecription AS currentStatusDescription,
                      m.applicantName, m.tradeName, m.doorNumber, m.address1, m.address2, m.address3,
                      m.pincode, m.licenceNumber
               FROM dbo.Licence_Application la
               LEFT JOIN dbo.Licence_Master m ON m.tradeLicenceID = la.tradeLicenceID
               LEFT JOIN dbo.Master_LicenceProcess mp ON mp.licenceProcessID = la.licenceApplicationStatusID
               LEFT JOIN dbo.Licence_ApplicationStatus las ON las.licenceApplicationStatusID = la.licenceApplicationStatusID
               LEFT JOIN dbo.Licence_CurrentStatus lcs ON lcs.licenceCurrentStatusID = la.currentStatus
               WHERE {CallerAccess.OwnedSubmittedWhere}
                 AND (@search = ''
                      OR la.applicationNumber LIKE @like
                      OR m.tradeName LIKE @like
                      OR CAST(la.licenceApplicationID AS VARCHAR(20)) = @search
                      OR CAST(la.tradeLicenceID AS VARCHAR(20)) = @search)
               ORDER BY la.applicationSubmitDate DESC, la.licenceApplicationID DESC
               OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY",
            new
            {
                ownerId,
                mobile,
                search,
                like = "%" + search.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%",
                skip = (pageNumber - 1) * pageSize,
                take = pageSize
            },
            cancellationToken: ct))).ToList();

        int totalRecords = rows.Count > 0 ? Convert.ToInt32(rows[0].TotalRecords) : 0;
        var data = rows.Select(r => new
        {
            r.licenceApplicationID,
            r.applicationNumber,
            r.applicationSubmitDate,
            r.tradeLicenceID,
            r.licenceFromDate,
            r.NoOfYearsApplied,
            r.licenceApplicationStatusID,
            r.receiptNumber,
            r.receiptDate,
            r.licenceApplicationStatusName,
            r.currentStatusDescription,
            r.applicantName,
            r.tradeName,
            r.doorNumber,
            r.address1,
            r.address2,
            r.address3,
            r.pincode,
            r.licenceNumber
        }).ToList();

        return Ok(new
        {
            TotalRecords = totalRecords,
            PageNumber = pageNumber,
            PageSize = pageSize,
            Data = data
        });
    }

    // ================= GET BY LOGIN (TEMP) =================
    [HttpGet("by-temp-login/{loginId:int}")]
    public async Task<IActionResult> GetByTempLogin(
        int loginId,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 10)
    {
        if (!CallerAccess.MayListApplicationsOf(User, loginId))
            return Forbid();

        using var db = CreateConnection();

        using var multi = await db.QueryMultipleAsync(
            "usp_LicenceApplicationTemp_GetByLogin_Paged",
            new
            {
                LoginID = loginId,
                PageNumber = pageNumber,
                PageSize = pageSize
            },
            commandType: CommandType.StoredProcedure
        );

        var totalRecords = await multi.ReadFirstAsync<int>();
        var data = (await multi.ReadAsync()).ToList();

        // Never rely on the procedure's filter alone: drop any draft this owner does not own.
        var owned = await CallerAccess.OwnedDraftIdsAsync(db,
            data.Select(r => Convert.ToInt64(((IDictionary<string, object>)r)
                .FirstOrDefault(kv => string.Equals(kv.Key, "licenceApplicationID", StringComparison.OrdinalIgnoreCase)).Value ?? 0)),
            loginId, await CallerAccess.OwnerMobileAsync(db, User, loginId));
        var removed = data.RemoveAll(r => !owned.Contains(Convert.ToInt64(((IDictionary<string, object>)r)
            .FirstOrDefault(kv => string.Equals(kv.Key, "licenceApplicationID", StringComparison.OrdinalIgnoreCase)).Value ?? 0)));
        if (removed > 0) totalRecords = Math.Max(0, totalRecords - removed);

        return Ok(new
        {
            TotalRecords = totalRecords,
            PageNumber = pageNumber,
            PageSize = pageSize,
            Data = data
        });
    }

    // ================= GET ALL PAGED =================
    [HttpGet("paged")]
    [StaffOnly]
    public async Task<IActionResult> GetAllApplicationsPaged(
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 10)
    {
        using var db = CreateConnection();

        using var multi = await db.QueryMultipleAsync(
            "usp_LicenceApplication_GetAll_Paged",
            new
            {
                PageNumber = pageNumber,
                PageSize = pageSize
            },
            commandType: CommandType.StoredProcedure
        );

        var totalRecords = await multi.ReadFirstAsync<int>();
        var applications = await multi.ReadAsync();

        return Ok(new
        {
            PageNumber = pageNumber,
            PageSize = pageSize,
            TotalRecords = totalRecords,
            TotalPages = (int)Math.Ceiling(totalRecords / (double)pageSize),
            Data = applications
        });
    }

    // ================= TRACK STATUS =================
    [HttpGet("current-status/{licenceApplicationID:long}")]
    public async Task<IActionResult> GetCurrentStatus(long licenceApplicationID)
    {
        using var db = CreateConnection();
        if (!await CallerAccess.MayAccessEitherKindAsync(db, User, licenceApplicationID))
            return Forbid();

        var status = await db.QueryFirstOrDefaultAsync(
            "usp_LicenceApplication_TrackStatus",
            new { LicenceApplicationID = licenceApplicationID },
            commandType: CommandType.StoredProcedure
        );

        if (status == null)
            return NotFound(new { message = "Application not found" });

        return Ok(status);
    }
}
