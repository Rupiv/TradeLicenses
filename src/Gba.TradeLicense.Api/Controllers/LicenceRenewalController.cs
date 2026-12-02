using System.Data;
using Dapper;
using Gba.TradeLicense.Api.Services;
using Gba.TradeLicense.Application.Models;
using Gba.TradeLicense.Domain.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace Gba.TradeLicense.Api.Controllers
{
    /// <summary>
    /// Trader licence renewal (rules: LicenceRenewalRules). A renewal is an ordinary application draft
    /// copied from the trader's approved licence, marked licenseType = RENEWAL and linked to that
    /// licence in dbo.Licence_Renewal. From there it uses the New Application pipeline unchanged:
    /// the same form (pre-filled), fee rule (x years), gateway payment, submission and officer queues.
    ///
    ///   GET  api/licence-renewal/mine              my approved licences, validity and renewal status
    ///   POST api/licence-renewal/start             create (or resume) the renewal draft of one licence
    ///   GET  api/licence-renewal/draft/{draftId}   renewal details for the pre-filled form
    ///
    /// Every licence and draft is checked against the signed-in trader (token identity only).
    /// </summary>
    [ApiController]
    [Route("api/licence-renewal")]
    public class LicenceRenewalController : ControllerBase
    {
        private const string NotEnabledMessage = "Online renewal is not enabled yet. Please contact the GBA office.";

        private readonly string _connStr;
        private readonly GbaLocationService _gba;
        private readonly ILogger<LicenceRenewalController> _logger;

        public LicenceRenewalController(IConfiguration config, GbaLocationService gba, ILogger<LicenceRenewalController> logger)
        {
            _connStr = config.GetConnectionString("Default") ?? string.Empty;
            _gba = gba;
            _logger = logger;
        }

        public sealed record StartRenewalRequest(long LicenceApplicationId, int Years);

        /// <summary>An approved licence (Licence_Application, status APPROVED) owned by the caller.</summary>
        private sealed class SourceLicence
        {
            public long LicenceApplicationID { get; set; }
            public string? ApplicationNumber { get; set; }
            public long TradeLicenceID { get; set; }
            public DateTime? ApplicationSubmitDate { get; set; }
            public DateTime? LicenceFromDate { get; set; }
            public int? NoOfYearsApplied { get; set; }
            public DateTime? ReceiptDate { get; set; }
            public long? SourceDraftId { get; set; }
            public string? ApplicantName { get; set; }
            public string? TradeName { get; set; }
            public string? DoorNumber { get; set; }
            public string? Address1 { get; set; }
            public string? Address2 { get; set; }
            public string? Address3 { get; set; }
            public string? Pincode { get; set; }
            public string? LicenceNumber { get; set; }

            public DateTime ValidUpto(DateTime today) =>
                LicenceRenewalRules.ValidUpto(LicenceFromDate, ReceiptDate, NoOfYearsApplied, today);

            public string Address => string.Join(", ", new[] { DoorNumber, Address1, Address2, Address3, Pincode }
                .Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
        }

        // Approved licences of the signed-in trader. Renewal lists ONLY licences that:
        //   - have the caller's mobile (token claim) as registered mobile (Licence_Master.mobileNumber), or
        //   - have the caller's registered email (User_Login.EmailID) as registered email (Licence_Master.emailID), or
        //   - the caller applied for online themselves: a paid portal draft (od) created under their
        //     login. Covers a trader who applied with a different mobile / email on the form.
        // A bare "la.loginID = @ownerId" is deliberately NOT used: on legacy / office-entered licences
        // loginID is the login that keyed the record in, which can equal a trader's user id and listed
        // other people's licences. Those records have no portal draft, so the od check excludes them.
        // Receipt date of online licences comes from their draft (as on the certificate).
        internal const string RenewalOwnerWhere =
            "((@mobile <> '' AND LTRIM(RTRIM(m.mobileNumber)) = @mobile)" +
            " OR (@email <> '' AND LOWER(LTRIM(RTRIM(m.emailID))) = @email)" +
            " OR (la.loginID = @ownerId AND od.draftId IS NOT NULL))";

        /// <summary>Caller's registered email, trimmed and lower-cased ('' when none).</summary>
        private static async Task<string> CallerEmailAsync(SqlConnection db, long me) =>
            (await db.ExecuteScalarAsync<string?>(
                "SELECT EmailID FROM dbo.User_Login WHERE UserID = @me", new { me }))?.Trim().ToLowerInvariant() ?? string.Empty;

        private static readonly string SourceLicenceSql = $@"
            SELECT CAST(la.licenceApplicationID AS BIGINT) AS LicenceApplicationID, la.applicationNumber AS ApplicationNumber,
                   CAST(la.tradeLicenceID AS BIGINT) AS TradeLicenceID,
                   CAST(la.applicationSubmitDate AS DATETIME) AS ApplicationSubmitDate,
                   CAST(la.licenceFromDate AS DATETIME) AS LicenceFromDate,
                   CAST(la.NoOfYearsApplied AS INT) AS NoOfYearsApplied,
                   CAST(COALESCE(od.receiptDate, la.receiptDate) AS DATETIME) AS ReceiptDate,
                   od.draftId AS SourceDraftId,
                   m.applicantName AS ApplicantName, m.tradeName AS TradeName, m.doorNumber AS DoorNumber,
                   m.address1 AS Address1, m.address2 AS Address2, m.address3 AS Address3,
                   CAST(m.pincode AS NVARCHAR(20)) AS Pincode,
                   COALESCE(NULLIF(LTRIM(RTRIM(m.newlicenceNumber)), ''), NULLIF(LTRIM(RTRIM(m.licenceNumber)), '')) AS LicenceNumber
            FROM dbo.Licence_Application la
            LEFT JOIN dbo.Licence_Master m ON m.tradeLicenceID = la.tradeLicenceID
            OUTER APPLY (
                SELECT TOP 1 CAST(T.licenceApplicationID AS BIGINT) AS draftId, T.receiptDate
                FROM dbo.Licence_Application_Temp T
                WHERE T.tradeLicenceID = la.tradeLicenceID AND T.loginID = la.loginID AND T.receiptNumber LIKE 'GBA/TL/%'
                ORDER BY T.licenceApplicationID DESC
            ) od
            WHERE la.licenceApplicationStatusID = {LicenceRenewalRules.StatusApproved}
              AND {RenewalOwnerWhere}
              -- an older approval replaced by a later one on the same record is not renewable again
              AND NOT EXISTS (SELECT 1 FROM dbo.Licence_Application newer
                              WHERE newer.tradeLicenceID = la.tradeLicenceID
                                AND newer.licenceApplicationStatusID = {LicenceRenewalRules.StatusApproved}
                                AND newer.licenceApplicationID > la.licenceApplicationID)";

        private bool TryGetTrader(out long me)
        {
            me = 0;
            if (!CallerAccess.IsTrader(User) || CallerAccess.CallerId(User) is not long id || id <= 0 || id > int.MaxValue)
                return false;
            me = id;
            return true;
        }

        // =====================================================================
        // MY LICENCES + RENEWAL STATUS
        // =====================================================================
        [HttpGet("mine")]
        public async Task<IActionResult> Mine()
        {
            if (!TryGetTrader(out var me))
                return Forbid();

            using var db = new SqlConnection(_connStr);
            var today = DateTime.Today;
            var enabled = await LicenceRenewalStore.TableExistsAsync(db);

            var licences = (await db.QueryAsync<SourceLicence>(
                SourceLicenceSql + " ORDER BY la.licenceApplicationID DESC",
                new { ownerId = me, mobile = CallerAccess.CallerMobile(User), email = await CallerEmailAsync(db, me) })).ToList();

            var progress = enabled
                ? await LicenceRenewalStore.GetProgressAsync(db, licences.Select(l => l.LicenceApplicationID))
                : new List<LicenceRenewalStore.RenewalProgress>();
            var latestBySource = progress
                .GroupBy(p => p.SourceLicenceApplicationID)
                .ToDictionary(g => g.Key, g => g.First()); // newest first

            var items = licences.Select(l =>
            {
                var validUpto = l.ValidUpto(today);
                latestBySource.TryGetValue(l.LicenceApplicationID, out var renewal);
                var stage = renewal?.Stage(today) ?? RenewalStage.None;
                var reason = enabled ? LicenceRenewalRules.CannotStartReason(validUpto, today, stage) : NotEnabledMessage;

                return new
                {
                    licenceApplicationID = l.LicenceApplicationID,
                    applicationNumber = l.ApplicationNumber,
                    licenceNumber = l.LicenceNumber,
                    tradeName = l.TradeName,
                    applicantName = l.ApplicantName,
                    address = l.Address,
                    validFrom = l.LicenceFromDate ?? l.ReceiptDate,
                    validUpto,
                    validity = LicenceRenewalRules.Validity(validUpto, today).ToString(),
                    canRenew = reason == null,
                    cannotRenewReason = reason,
                    minimumYears = LicenceRenewalRules.MinimumYears(validUpto, today),
                    renewalFrom = LicenceRenewalRules.RenewalFrom(validUpto),
                    renewal = renewal == null || stage == RenewalStage.None ? null : new
                    {
                        renewalId = renewal.RenewalID,
                        draftLicenceApplicationID = renewal.DraftLicenceApplicationID,
                        stage = stage.ToString(),
                        years = renewal.NoOfYears,
                        renewalFrom = renewal.RenewalFrom,
                        renewalTo = renewal.RenewalTo,
                        startedOn = renewal.CreatedOn,
                        paidOn = renewal.PaidOn,
                        amountPaid = renewal.AmountPaid,
                        provisionalValidUntil = renewal.PaidOn is DateTime paid
                            ? LicenceRenewalRules.ProvisionalValidUntil(paid) : (DateTime?)null,
                        finalLicenceApplicationID = renewal.FinalId,
                        finalApplicationNumber = renewal.FinalNumber,
                        finalStatusName = renewal.FinalStatusName
                    }
                };
            }).ToList();

            return Ok(new { renewalEnabled = enabled, today, licences = items });
        }

        // =====================================================================
        // START (or resume) A RENEWAL
        // =====================================================================
        [HttpPost("start")]
        public async Task<IActionResult> Start([FromBody] StartRenewalRequest req)
        {
            if (!TryGetTrader(out var me))
                return Forbid();
            if (req == null || req.LicenceApplicationId <= 0)
                return BadRequest(new { Message = "Select the licence to renew." });
            if (req.Years < 1 || req.Years > 99) // input sanity only (no business maximum exists)
                return BadRequest(new { Message = "Enter a valid number of years." });

            using var db = new SqlConnection(_connStr);
            if (!await LicenceRenewalStore.TableExistsAsync(db))
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { Message = NotEnabledMessage });

            var source = await db.QueryFirstOrDefaultAsync<SourceLicence>(
                SourceLicenceSql + " AND la.licenceApplicationID = @id",
                new { ownerId = me, mobile = CallerAccess.CallerMobile(User), email = await CallerEmailAsync(db, me), id = req.LicenceApplicationId });
            if (source == null)
                return NotFound(new { Message = "Approved licence not found in your account." });

            var today = DateTime.Today;
            var validUpto = source.ValidUpto(today);

            // One renewal at a time per licence: serialise starts for this licence (session lock,
            // because the copy below also runs on other connections).
            db.Open();
            var lockResource = $"GBA-licence-renewal-{source.LicenceApplicationID}";
            var locked = await db.ExecuteScalarAsync<int>(
                @"DECLARE @r INT;
                  EXEC @r = sp_getapplock @Resource = @res, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 15000;
                  SELECT @r;",
                new { res = lockResource });
            if (locked < 0)
                return Conflict(new { Message = "This licence is being renewed in another window. Please try again." });

            try
            {
                var latest = (await LicenceRenewalStore.GetProgressAsync(db, new[] { source.LicenceApplicationID })).FirstOrDefault();
                var stage = latest?.Stage(today) ?? RenewalStage.None;

                // Unpaid renewal draft already exists: continue it (the form re-opens it).
                if (stage == RenewalStage.Draft && latest != null)
                    return Ok(new { draftLicenceApplicationID = latest.DraftLicenceApplicationID, resumed = true, years = latest.NoOfYears });

                if (LicenceRenewalRules.CannotStartReason(validUpto, today, stage) is string reason)
                    return Conflict(new { Message = reason });
                if (LicenceRenewalRules.ValidateYears(req.Years, validUpto, today) is string yearsError)
                    return BadRequest(new { Message = yearsError });
                // The fee is computed from the licence's trades; without them it cannot be renewed online
                if ((await LicenceRenewalStore.SourceTradeSubIdsAsync(db, source.LicenceApplicationID)).Count == 0)
                    return Conflict(new { Message = "The trades of this licence are not on record, so it cannot be renewed online. Please contact the GBA office." });

                long draftId;
                try
                {
                    draftId = await CreateRenewalDraftAsync(db, source, validUpto, req.Years, me);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Renewal draft could not be created for licence application {Id}", source.LicenceApplicationID);
                    return StatusCode(StatusCodes.Status500InternalServerError, new
                    {
                        Message = "Could not start the renewal: " + CallerAccess.SafeDbMessage(ex, "please try again or contact support.")
                    });
                }

                return Ok(new { draftLicenceApplicationID = draftId, resumed = false, years = req.Years });
            }
            finally
            {
                try
                {
                    await db.ExecuteAsync("EXEC sp_releaseapplock @Resource = @res, @LockOwner = 'Session';", new { res = lockResource });
                }
                catch (SqlException) { /* released when the connection closes */ }
            }
        }

        /// <summary>
        /// Copies the approved licence into a new renewal draft using the same procedures the New
        /// Application form uses: applicant / address record, GBA ward, application header (period =
        /// the renewed years), trades at the CURRENT fee master rate, premises location, power HP.
        /// Documents are not copied: the trader uploads current documents in the form.
        /// On failure the half-created draft is removed.
        /// </summary>
        private async Task<long> CreateRenewalDraftAsync(SqlConnection db, SourceLicence source, DateTime validUpto, int years, long me)
        {
            var master = await db.QueryFirstOrDefaultAsync(
                "SELECT TOP 1 * FROM dbo.Licence_Master WHERE tradeLicenceID = @id", new { id = source.TradeLicenceID }) as IDictionary<string, object>;
            var app = await db.QueryFirstOrDefaultAsync(
                "SELECT TOP 1 * FROM dbo.Licence_Application WHERE licenceApplicationID = @id", new { id = source.LicenceApplicationID }) as IDictionary<string, object>;
            if (master == null || app == null)
                throw new InvalidOperationException("Licence details not found.");

            // GBA ward of the licence: confirmed, or mapped from its legacy ward
            GbaLocationService.GbaWard? ward = null;
            try
            {
                var wardId = await db.ExecuteScalarAsync<int?>(
                    @"SELECT TOP 1 COALESCE(v.gbaWardID, v.suggestedGbaWardID)
                      FROM dbo.vw_LicenceCorporation v WHERE v.tradeLicenceID = @id",
                    new { id = source.TradeLicenceID });
                if (wardId is int w)
                {
                    ward = await _gba.GetWardAsync(w);
                    if (GbaLocationService.Validate(ward) != null) ward = null; // unmapped: the trader picks it in the form
                }
            }
            catch (SqlException ex) when (ex.Number == 208) { /* GBA tables not on this database */ }

            var renewalFrom = LicenceRenewalRules.RenewalFrom(validUpto);
            var renewalTo = LicenceRenewalRules.RenewalTo(validUpto, years);

            var tradeLicence = new TradeLicenceDto
            {
                applicantName = Str(master, "applicantName")!,
                doorNumber = Str(master, "doorNumber")!,
                floorNumber = Str(master, "floorNumber")!,
                address1 = Str(master, "address1")!,
                address2 = Str(master, "address2")!,
                address3 = Str(master, "address3")!,
                pincode = Str(master, "pincode")?.Trim()!,
                landLineNumber = Str(master, "landLineNumber")!,
                mobileNumber = Str(master, "mobileNumber")?.Trim()!,
                emailID = Str(master, "emailID")!,
                tradeName = Str(master, "tradeName")!,
                zonalClassificationID = Int(master, "zonalClassificationID"),
                mohID = ward?.MohID ?? Int(master, "mohID"),
                wardID = ward?.LegacyWardID ?? Int(master, "wardID"),
                gbaWardID = ward?.GbaWardID,
                PropertyID = Int(master, "PropertyID"),
                PIDNumber = Str(master, "PIDNumber")!,
                khathaNumber = Str(master, "khathaNumber")!,
                surveyNumber = Str(master, "surveyNumber")!,
                street = Str(master, "street")!,
                GISNumber = Str(master, "GISNumber")!,
                licenceNumber = Str(master, "licenceNumber")!,
                licenceCommencementDate = Date(master, "licenceCommencementDate"),
                licenceStatusID = 1, // same as the New Application form
                oldapplicationNumber = source.ApplicationNumber!, // the licence being renewed
                newlicenceNumber = Str(master, "newlicenceNumber")! // renewal keeps the licence number
            };

            var tempTradeLicenceId = await LicenceDraftWriter.InsertTradeLicenceAsync(db, tradeLicence);
            if (tempTradeLicenceId <= 0)
                throw new InvalidOperationException("Licence record was not created.");
            long draftId = 0;
            try
            {
                await LicenceOwnerStore.RecordAsync(db, tempTradeLicenceId, me);
                if (ward != null)
                    await _gba.SaveDraftLocationAsync(tempTradeLicenceId, ward, (int)me, GbaLocationService.SourceRenewal);

                var hp = source.SourceDraftId is long sd ? await PowerHpStore.GetAsync(db, sd) : null;

                var header = new LicenceApplicationUpsertDto(
                    LicenceApplicationID: null,
                    NewApplicationNumber: null,
                    FinanicalYearID: 0, // same as the New Application form
                    TradeTypeID: Int(app, "tradeTypeID") ?? 0,
                    BescomRRNumber: Str(app, "bescomRRNumber"),
                    GSTNumber: Str(app, "GSTNumber"),
                    PANNumber: Str(app, "PANNumber"),
                    LicenceFromDate: renewalFrom,
                    LicenceToDate: renewalTo,
                    LicenceApplicationStatusID: LicenceRenewalRules.StatusDraft,
                    CurrentStatus: 1,
                    TradeLicenceID: tempTradeLicenceId,
                    MohID: tradeLicence.mohID ?? 0,
                    LoginID: (int)me,
                    EntryOriginLoginID: (int)me,
                    InspectingOfficerID: null,
                    LicenseType: LicenceRenewalRules.LicenseTypeRenewal,
                    ApplicantRepersenting: Int(app, "ApplicantRepersenting") ?? 0,
                    JathaStatus: "",
                    DocsSubmitted: false,
                    ChallanNo: "",
                    NoOfYearsApplied: years,
                    PowerHP: hp?.PowerHP,
                    GeneratorHP: hp?.GeneratorHP,
                    IsParkingAreaProvided: Bool(app, "IsParkingAreaProvided"));

                draftId = await LicenceDraftWriter.InsertApplicationDraftAsync(db, header);
                if (draftId <= 0)
                    throw new InvalidOperationException("Draft was not created.");

                // Always store HP so the payment is checked against the exact fee (not a minimum)
                await PowerHpStore.SaveAsync(db, draftId, hp?.PowerHP ?? 0m, hp?.GeneratorHP ?? 0m, me);

                // Trades of the licence at today's fee master rate (the payment recomputes it the same way)
                foreach (var sub in await LicenceRenewalStore.SourceTradeSubIdsAsync(db, source.LicenceApplicationID))
                {
                    var fee = await db.QueryFirstOrDefaultAsync<TradeLicenceFeeDto>(
                        "usp_GetTradeLicenceFee_ByTradeSubID_Only", new { tradeSubID = sub },
                        commandType: CommandType.StoredProcedure);
                    await db.ExecuteAsync(
                        "usp_LicenceTradeDetails_CRUD",
                        new { Action = "INSERT_TEMP", TradeSubID = sub, TradeFee = fee?.TradeLicenceFee ?? 0m, TempLicenceApplicationID = draftId },
                        commandType: CommandType.StoredProcedure);
                }

                // Premises location + road width confirmed for the licence
                var geo = await db.QueryFirstOrDefaultAsync(
                    @"SELECT TOP 1 Latitude, Longitude, RoadID, RoadWidthMtrs, RoadCategoryCode, RoadCategory
                      FROM dbo.Licence_Application_GeoLocation
                      WHERE LicenceApplicationID = @id
                      ORDER BY EntryDate DESC, GeoID DESC",
                    new { id = source.LicenceApplicationID }) as IDictionary<string, object>;
                if (geo != null && Col(geo, "Latitude") != null && Col(geo, "Longitude") != null)
                {
                    await db.ExecuteAsync(
                        "usp_LicenceApplication_Geo_Save",
                        new
                        {
                            LicenceApplicationID = draftId,
                            Latitude = Convert.ToDecimal(Col(geo, "Latitude")),
                            Longitude = Convert.ToDecimal(Col(geo, "Longitude")),
                            RoadID = Str(geo, "RoadID") ?? string.Empty,
                            RoadWidthMtrs = (int)Math.Round(Convert.ToDecimal(Col(geo, "RoadWidthMtrs") ?? 0m), MidpointRounding.AwayFromZero),
                            RoadCategoryCode = Str(geo, "RoadCategoryCode") ?? string.Empty,
                            RoadCategory = Str(geo, "RoadCategory") ?? string.Empty,
                            LoginID = (int)me
                        },
                        commandType: CommandType.StoredProcedure);
                }

                await LicenceRenewalStore.InsertAsync(db, new LicenceRenewalStore.RenewalLink
                {
                    SourceLicenceApplicationID = source.LicenceApplicationID,
                    SourceTradeLicenceID = source.TradeLicenceID,
                    DraftLicenceApplicationID = draftId,
                    LoginID = me,
                    SourceValidUpto = validUpto,
                    RenewalFrom = renewalFrom,
                    NoOfYears = years,
                    SourcePowerHP = hp?.PowerHP ?? 0m,
                    SourceGeneratorHP = hp?.GeneratorHP ?? 0m
                });
            }
            catch
            {
                await RemoveHalfCreatedRenewalAsync(db, tempTradeLicenceId, draftId);
                throw;
            }

            return draftId;
        }

        /// <summary>
        /// Undo a renewal start that failed part-way: the application draft (with its trades, location
        /// and HP), the draft licence record, its GBA location and its owner row. Each step is attempted
        /// even if an earlier one fails; failures are logged, never thrown over the original error.
        /// </summary>
        private async Task RemoveHalfCreatedRenewalAsync(SqlConnection db, long tempTradeLicenceId, long draftId)
        {
            async Task Try(string what, Func<Task> step)
            {
                try { await step(); }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Renewal cleanup: could not remove {What} (licence record {TempId}, draft {DraftId})",
                        what, tempTradeLicenceId, draftId);
                }
            }

            if (draftId > 0)
                await Try("application draft", () => db.ExecuteAsync("usp_LicenceApplication_CRUD",
                    new { Action = "DELETE_TEMP", LicenceApplicationID = draftId }, commandType: CommandType.StoredProcedure));
            await Try("GBA location", () => db.ExecuteAsync(
                "IF OBJECT_ID('dbo.Licence_GBALocation', 'U') IS NOT NULL DELETE FROM dbo.Licence_GBALocation WHERE tempTradeLicenceID = @id AND tradeLicenceID IS NULL",
                new { id = tempTradeLicenceId }));
            await Try("licence record", () => db.ExecuteAsync("usp_TradeLicence_CRUD",
                new { Action = "DELETE_TEMP", tradeLicenceID = tempTradeLicenceId }, commandType: CommandType.StoredProcedure));
            await Try("owner row", () => db.ExecuteAsync(
                "IF OBJECT_ID('dbo.Licence_Master_Temp_Owner', 'U') IS NOT NULL DELETE FROM dbo.Licence_Master_Temp_Owner WHERE tradeLicenceID = @id",
                new { id = tempTradeLicenceId }));
        }

        // =====================================================================
        // RENEWAL DETAILS FOR THE PRE-FILLED FORM
        // =====================================================================
        [HttpGet("draft/{draftId:long}")]
        public async Task<IActionResult> Draft(long draftId)
        {
            using var db = new SqlConnection(_connStr);
            if (!await CallerAccess.MayAccessApplicationAsync(db, User, draftId, ApplicationIdKind.Draft))
                return Forbid();

            var link = await LicenceRenewalStore.GetByDraftAsync(db, draftId);
            if (link == null)
                return NotFound(new { Message = "This application is not a renewal." });

            var source = await db.QueryFirstOrDefaultAsync(
                @"SELECT la.applicationNumber, la.tradeTypeID, m.tradeName, m.applicantName,
                         COALESCE(NULLIF(LTRIM(RTRIM(m.newlicenceNumber)), ''), NULLIF(LTRIM(RTRIM(m.licenceNumber)), '')) AS licenceNumber
                  FROM dbo.Licence_Application la
                  LEFT JOIN dbo.Licence_Master m ON m.tradeLicenceID = la.tradeLicenceID
                  WHERE la.licenceApplicationID = @id",
                new { id = link.SourceLicenceApplicationID });
            var hasLocation = false;
            try
            {
                hasLocation = await db.ExecuteScalarAsync<int>(
                    @"SELECT COUNT(1) FROM dbo.Licence_Application_Temp t
                      JOIN dbo.Licence_GBALocation loc ON loc.tempTradeLicenceID = t.tradeLicenceID
                      WHERE t.licenceApplicationID = @draftId",
                    new { draftId }) > 0;
            }
            catch (SqlException ex) when (ex.Number == 208) { }

            var today = DateTime.Today;
            return Ok(new
            {
                draftLicenceApplicationID = draftId,
                sourceLicenceApplicationID = link.SourceLicenceApplicationID,
                sourceApplicationNumber = (string?)source?.applicationNumber,
                licenceNumber = (string?)source?.licenceNumber,
                tradeName = (string?)source?.tradeName,
                tradeTypeID = source?.tradeTypeID == null ? (int?)null : Convert.ToInt32(source!.tradeTypeID),
                validUpto = link.SourceValidUpto,
                renewalFrom = link.RenewalFrom,
                renewalTo = link.RenewalTo,
                years = link.NoOfYears,
                minimumYears = LicenceRenewalRules.MinimumYears(link.SourceValidUpto, today),
                minimumPowerHP = link.SourcePowerHP,
                minimumGeneratorHP = link.SourceGeneratorHP,
                provisionalValidityDays = LicenceRenewalRules.ProvisionalValidityDays,
                locationLocked = hasLocation
            });
        }

        // ---- column helpers for SELECT * rows (column sets differ between databases) ----
        private static object? Col(IDictionary<string, object>? row, string name)
        {
            if (row == null) return null;
            foreach (var kv in row)
                if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                    return kv.Value is DBNull ? null : kv.Value;
            return null;
        }

        private static string? Str(IDictionary<string, object>? row, string name) => Col(row, name)?.ToString();

        private static int? Int(IDictionary<string, object>? row, string name) =>
            Col(row, name) is { } v && int.TryParse(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture), out var i) ? i : null;

        private static bool? Bool(IDictionary<string, object>? row, string name) => Col(row, name) switch
        {
            null => null,
            bool b => b,
            byte or short or int or long => Convert.ToInt64(Col(row, name)) != 0,
            string t when t.Trim() is "Y" or "y" or "1" or "true" or "True" => true,
            string t when t.Trim() is "N" or "n" or "0" or "false" or "False" => false,
            _ => null
        };

        private static DateTime? Date(IDictionary<string, object>? row, string name) =>
            Col(row, name) is DateTime d ? d : null;
    }
}
