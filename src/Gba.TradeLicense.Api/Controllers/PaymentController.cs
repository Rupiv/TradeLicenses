using Dapper;
using Gba.TradeLicense.Domain.Entities;
using Gba.TradeLicense.Infrastructure.Security;
using Gba.TradeLicense.Infrastructure.Services.PaymentGateway;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;

namespace Gba.TradeLicense.Api.Controllers
{
    [Authorize]
    [ApiController]
    [Route("api/payment")]
    public class PaymentController : ControllerBase
    {
        private readonly IConfiguration _config;
        private readonly string _connectionString;
        private readonly Gba.TradeLicense.Api.Services.GbaLocationService _gba;
        private readonly Microsoft.Extensions.Logging.ILogger<PaymentController> _logger;

        public PaymentController(IConfiguration config, Gba.TradeLicense.Api.Services.GbaLocationService gba,
            Microsoft.Extensions.Logging.ILogger<PaymentController> logger)
        {
            _config = config;
            _gba = gba;
            _logger = logger;
            _connectionString = _config.GetConnectionString("Default");
        }

        /* =========================================================
           HELPER : GET MERCHANT CONFIG PER CORPORATION
        ========================================================= */
        private (string Key, string Salt, string Email, string Env)
            GetGatewayConfig(int corporationId)
        {
            using var con = new SqlConnection(_connectionString);

            return con.QuerySingle<(string, string, string, string)>(
                @"SELECT MerchantKey, MerchantSalt, MerchantEmail, Environment
                  FROM Payment_Gateway_Config
                  WHERE CorporationId = @CorporationId AND IsActive = 1",
                new { CorporationId = corporationId }
            );
        }

        /* =========================================================
           1️⃣ INITIATE PAYMENT
        ========================================================= */
        /* =========================================================
           HELPER : URLS (from appsettings, with safe fallbacks)
        ========================================================= */
        // The same build runs on more than one domain (internal server pickitover.com, live
        // gbatrade.karnataka.gov.in). A configured URL for ANOTHER domain would send the user back
        // to a site where they are not logged in, so the payment is never completed. Configured URLs
        // are used only when they are on the domain this request came in on; otherwise the URL is
        // built from the current request. (Domain compared without port, so local dev keeps
        // appsettings.Development.json: localhost:4200 vs localhost:7181.)
        private bool IsCurrentHost(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var u) &&
            string.Equals(u.Host, Request.Host.Host, StringComparison.OrdinalIgnoreCase);

        // Where Easebuzz posts the result back (surl / furl) -> this controller's payment-success
        private string GatewayReturnUrl(string configKey)
        {
            var url = _config[configKey];
            return IsCurrentHost(url)
                ? url!
                : $"{Request.Scheme}://{Request.Host}{Request.PathBase}/api/payment/payment-success";
        }

        // Angular app base, e.g. https://gbatrade.karnataka.gov.in/gba (the app is hosted under /gba)
        private string FrontendBaseUrl()
        {
            var url = _config["Easebuzz:FrontendBaseUrl"];
            return (IsCurrentHost(url) ? url! : $"{Request.Scheme}://{Request.Host}/gba").TrimEnd('/');
        }

        /// <summary>
        /// Fee master price (usp_GetTradeLicenceFee_ByTradeSubID_Only - the same lookup the form
        /// uses) of every trade saved on the draft. Empty when no trade is saved.
        /// </summary>
        private static async Task<List<decimal>> TradeFeesAsync(SqlConnection con, long draftLicenceApplicationId)
        {
            var trades = (await con.QueryAsync(
                "usp_LicenceTradeDetails_CRUD",
                new { Action = "GET_BY_APP_ID", TempLicenceApplicationID = draftLicenceApplicationId },
                commandType: CommandType.StoredProcedure)).ToList();

            var fees = new List<decimal>();
            foreach (var row in trades)
            {
                var dict = (IDictionary<string, object>)row;
                var key = dict.Keys.FirstOrDefault(k => string.Equals(k, "tradeSubID", StringComparison.OrdinalIgnoreCase));
                if (key == null || dict[key] == null || !int.TryParse(dict[key].ToString(), out var sub))
                    continue;

                var fee = await con.QueryFirstOrDefaultAsync<TradeLicenceFeeDto>(
                    "usp_GetTradeLicenceFee_ByTradeSubID_Only",
                    new { tradeSubID = sub },
                    commandType: CommandType.StoredProcedure);
                fees.Add(fee?.TradeLicenceFee ?? 0m); // the form uses 0 when no fee is configured
            }
            return fees;
        }

        /// <summary>
        /// The gateway response must belong to a payment this API started: same transaction id,
        /// same application and corporation, same amount as the INITIATED audit row. Stops a valid
        /// response from being replayed for another application or a different amount.
        /// Returns null when it matches, otherwise the reason.
        /// </summary>
        private static async Task<string?> MatchInitiatedPaymentAsync(SqlConnection con, string txnid,
            long applicationId, int corporationId, decimal amount)
        {
            var initiated = await con.QueryFirstOrDefaultAsync(
                @"SELECT TOP 1 LicenceApplicationId, CorporationId, Amount
                  FROM dbo.Payment_Audit_Log
                  WHERE TxnId = @txnid AND PaymentStage = 'INITIATED'
                  ORDER BY CreatedOn",
                new { txnid });
            if (initiated == null)
                return "Payment response does not match any payment started on this portal";

            if (Convert.ToInt64(initiated.LicenceApplicationId) != applicationId ||
                Convert.ToInt32(initiated.CorporationId) != corporationId)
                return "Payment response does not match the application it was started for";

            if (decimal.Round(Convert.ToDecimal(initiated.Amount), 2) != decimal.Round(amount, 2))
                return "Paid amount does not match the amount of this application";

            return null;
        }

        private IActionResult RedirectToFailed(string txnid, string error)
            => new RedirectResult(
                $"{FrontendBaseUrl()}/trader/payment-failed" +
                $"?txnid={Uri.EscapeDataString(txnid ?? string.Empty)}" +
                $"&error={Uri.EscapeDataString(error ?? string.Empty)}",
                permanent: false, preserveMethod: false);

        [HttpPost("initiate")]
        public async Task<IActionResult> InitiatePayment([FromBody] InitiatePaymentDto req)
        {
            if (req == null || req.LicenceApplicationId <= 0 || req.Amount <= 0)
                return BadRequest(new { Message = "Invalid payment request" });

            if (string.IsNullOrWhiteSpace(req.ApplicantName) ||
                string.IsNullOrWhiteSpace(req.Email) ||
                string.IsNullOrWhiteSpace(req.Phone))
                return BadRequest(new { Message = "Applicant name, email and phone are required for payment" });

            // A trader pays only for their own draft (checked first, before anything about it is revealed)
            using (var owner = new SqlConnection(_connectionString))
            {
                if (!await Gba.TradeLicense.Api.Services.CallerAccess.MayAccessApplicationAsync(
                        owner, User, req.LicenceApplicationId, Gba.TradeLicense.Api.Services.ApplicationIdKind.Draft))
                    return Forbid();
            }

            // Fee goes to the corporation of the applicant's GBA ward - decided server-side,
            // never taken from the client (it used to be hardcoded to 1 = BBMP East).
            var corporationId = await _gba.GetCorporationForDraftApplicationAsync(req.LicenceApplicationId);
            if (corporationId == null)
                return BadRequest(new { Message = "Ward / corporation is not set for this application. Please select the ward and save again." });
            req.CorporationId = corporationId.Value;

            using (var check = new SqlConnection(_connectionString))
            {
                // A trader pays only for their own draft
                if (!await Gba.TradeLicense.Api.Services.CallerAccess.MayAccessApplicationAsync(
                        check, User, req.LicenceApplicationId, Gba.TradeLicense.Api.Services.ApplicationIdKind.Draft))
                    return Forbid();

                // Never trust the browser's amount. Recompute the existing fee rule from trusted data:
                // fee master price of the saved trades + max(power HP, generator HP) x 100 + 500.
                var tradeFees = await TradeFeesAsync(check, req.LicenceApplicationId);
                if (tradeFees.Count == 0)
                    return BadRequest(new { Message = "Trade details are not saved for this application. Please add the trade and save again." });

                var hp = await Gba.TradeLicense.Api.Services.PowerHpStore.GetAsync(check, req.LicenceApplicationId);

                // Renewal draft: same fee rule for each year renewed (LicenceRenewalRules.Fee). The
                // trades must be the licence's own, and the years must still meet today's minimum.
                var years = 1;
                var renewal = await Gba.TradeLicense.Api.Services.LicenceRenewalStore.GetByDraftAsync(check, req.LicenceApplicationId);
                if (renewal != null)
                {
                    var sourceSubs = await Gba.TradeLicense.Api.Services.LicenceRenewalStore.SourceTradeSubIdsAsync(check, renewal.SourceLicenceApplicationID);
                    var draftSubs = await Gba.TradeLicense.Api.Services.LicenceRenewalStore.DraftTradeSubIdsAsync(check, req.LicenceApplicationId);
                    if (sourceSubs.Count == 0 || !sourceSubs.SequenceEqual(draftSubs))
                        return BadRequest(new { Message = "A renewal must keep the trades of the licence. To change trades, apply for a new licence." });

                    if (Gba.TradeLicense.Api.Services.LicenceRenewalRules.ValidateYears(renewal.NoOfYears, renewal.SourceValidUpto, DateTime.Today) is string yearsError)
                        return BadRequest(new { Message = yearsError + " Cancel this renewal and start it again." });
                    years = renewal.NoOfYears;
                }

                var amount = decimal.Round(req.Amount, 2);
                bool amountOk;
                if (hp != null)
                {
                    // HP stored with the draft: the amount must be exactly the recomputed fee
                    amountOk = amount == Gba.TradeLicense.Api.Services.LicenceRenewalRules.Fee(
                        Gba.TradeLicense.Api.Services.LicenceFeeCalculator.Payable(tradeFees, hp.PowerHP, hp.GeneratorHP), years);
                }
                else
                {
                    // Draft saved before HP was stored: the power fee cannot be recomputed, so the
                    // amount must at least cover the trades + 500 (as before this change)
                    amountOk = amount >= Gba.TradeLicense.Api.Services.LicenceRenewalRules.Fee(
                        Gba.TradeLicense.Api.Services.LicenceFeeCalculator.MinimumWithoutHp(tradeFees), years);
                }

                if (!amountOk)
                {
                    _logger.LogWarning("Payment initiate rejected for application {Id}: amount does not match the recomputed fee ({Mode})",
                        req.LicenceApplicationId, hp != null ? "exact" : "minimum");
                    return BadRequest(new { Message = "The payment amount does not match the licence fee. Please reload the application and try again." });
                }
            }

            var cfg = GetGatewayConfig(req.CorporationId);
            var easebuzz = new Easebuzz(cfg.Salt, cfg.Key, cfg.Env);

            // Easebuzz needs a unique txnid per attempt (a retry after failure must not reuse it)
            string txnid = $"GBA-TL-{req.LicenceApplicationId}-{DateTime.Now:yyMMddHHmmss}";

            using var con = new SqlConnection(_connectionString);

            // 🔒 AUDIT LOG
            con.Execute("usp_Payment_Audit_Log", new
            {
                LicenceApplicationId = req.LicenceApplicationId,
                CorporationId = req.CorporationId,
                TxnId = txnid,
                Amount = req.Amount,
                PaymentStage = "INITIATED",
                GatewayStatus = "PENDING",
                RequestPayload = JsonConvert.SerializeObject(req)
            }, commandType: CommandType.StoredProcedure);

            // 1️⃣ initiateLink -> access key
            var link = await easebuzz.InitiatePaymentLinkAsync(
                req.Amount.ToString("0.00", CultureInfo.InvariantCulture),
                req.ApplicantName,
                req.Email,
                req.Phone,
                "Trade Licence Fee",
                GatewayReturnUrl("Easebuzz:SuccessUrl"),
                GatewayReturnUrl("Easebuzz:SuccessUrl"),
                txnid,
                req.CorporationId.ToString(),        // udf1
                req.LicenceApplicationId.ToString()  // udf2
            );

            if (!link.Success)
            {
                con.Execute("usp_Payment_Audit_Log", new
                {
                    LicenceApplicationId = req.LicenceApplicationId,
                    CorporationId = req.CorporationId,
                    TxnId = txnid,
                    Amount = req.Amount,
                    PaymentStage = "INITIATE_FAILED",
                    GatewayStatus = "FAILED",
                    ResponsePayload = link.RawResponse
                }, commandType: CommandType.StoredProcedure);

                return BadRequest(new { Message = link.Error, TxnId = txnid });
            }

            // 2️⃣ checkout page: https://pay.easebuzz.in/pay/{accesskey}
            string paymentUrl = easebuzz.GetCheckoutUrl(link.AccessKey);

            return Ok(new
            {
                TxnId = txnid,
                AccessKey = link.AccessKey,
                PaymentUrl = paymentUrl,
                // kept so an older frontend build (which submits this form) still works
                Html = $"<form id=\"PostForm\" name=\"PostForm\" action=\"{paymentUrl}\" method=\"GET\"></form>"
            });
        }

        /* =========================================================
           2️⃣ EASEBUZZ CALLBACK (SURL / FURL)
        ========================================================= */
        [HttpPost("callback")]
        public IActionResult EasebuzzCallback([FromForm] IFormCollection form)
        {
            string status = form["status"];
            string txnid = form["txnid"];
            string amount = form["amount"];
            string email = form["email"];
            string firstname = form["firstname"];
            string receivedHash = form["hash"];

            int corporationId = int.Parse(form["udf1"]);
            long applicationId = long.Parse(form["udf2"]);

            var cfg = GetGatewayConfig(corporationId);
            var easebuzz = new Easebuzz(cfg.Salt, cfg.Key, cfg.Env);

            // Gateway responses carry the REVERSE hash (salt|status|udf10..udf1|email|firstname|
            // productinfo|amount|txnid|key) - the same check as payment-success. The request-hash
            // formula used here before could never match a genuine response.
            if (!easebuzz.VerifyResponseHash(form.ToDictionary(x => x.Key, x => x.Value.ToString())))
            {
                return BadRequest("Invalid hash");
            }

            using var con = new SqlConnection(_connectionString);

            if (!decimal.TryParse(amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var paidAmount))
                return BadRequest("Invalid amount");
            var mismatch = MatchInitiatedPaymentAsync(con, txnid, applicationId, corporationId, paidAmount).GetAwaiter().GetResult();
            if (mismatch != null)
                return BadRequest(mismatch);

            // 🔒 AUDIT LOG
            con.Execute("usp_Payment_Audit_Log", new
            {
                LicenceApplicationId = applicationId,
                CorporationId = corporationId,
                TxnId = txnid,
                Amount = paidAmount,
                PaymentStage = status.ToUpper(),
                GatewayStatus = status,
                ResponsePayload = JsonConvert.SerializeObject(form.ToDictionary(x => x.Key, x => x.Value.ToString()))
            }, commandType: CommandType.StoredProcedure);

            if (status.Equals("success", StringComparison.OrdinalIgnoreCase))
            {
                con.Execute("usp_LicenceApplication_CRUD",
                    new
                    {
                        Action = "PAYMENT_SUCCESS",
                        licenceApplicationID = applicationId
                    },
                    commandType: CommandType.StoredProcedure);
            }

            return Ok("OK");
        }

        /* =========================================================
           3️⃣ VERIFY PAYMENT (READ-ONLY)
        ========================================================= */
        // Transaction status API v2.1 (only Txnid + CorporationId are needed)
        [Gba.TradeLicense.Api.Services.StaffOnly]
        [Gba.TradeLicense.Api.Services.AdminOnly]
        [HttpPost("verify")]
        public async Task<IActionResult> VerifyPayment([FromBody] VerifyPaymentDto req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.Txnid))
                return BadRequest(new { Message = "Txnid is required" });

            var cfg = GetGatewayConfig(req.CorporationId);
            var easebuzz = new Easebuzz(cfg.Salt, cfg.Key, cfg.Env);

            string response = await easebuzz.RetrieveTransactionV21Async(req.Txnid);

            return Ok(JObject.Parse(response));
        }

        /* =========================================================
           4️⃣ REFUND PAYMENT
        ========================================================= */
        [Gba.TradeLicense.Api.Services.StaffOnly]
        [Gba.TradeLicense.Api.Services.AdminOnly]
        [HttpPost("refund")]
        public IActionResult RefundPayment([FromBody] RefundPaymentDto req)
        {
            var cfg = GetGatewayConfig(req.CorporationId);
            var easebuzz = new Easebuzz(cfg.Salt, cfg.Key, cfg.Env);

            string response = easebuzz.RefundAPI(
                req.Txnid,
                req.RefundAmount.ToString("0.00"),
                req.Phone,
                req.OriginalAmount.ToString("0.00"),
                req.Email
            );

            return Ok(JObject.Parse(response));
        }

        /* =========================================================
           5️⃣ TRANSACTIONS BY DATE
        ========================================================= */
        [Gba.TradeLicense.Api.Services.StaffOnly]
        [Gba.TradeLicense.Api.Services.AdminOnly]
        [HttpGet("transactions-by-date")]
        public IActionResult TransactionsByDate(int corporationId, DateTime transactionDate)
        {
            var cfg = GetGatewayConfig(corporationId);
            var easebuzz = new Easebuzz(cfg.Salt, cfg.Key, cfg.Env);

            return Ok(JObject.Parse(
                easebuzz.transactionDateAPI(cfg.Email, transactionDate.ToString("yyyy-MM-dd"))
            ));
        }
        [HttpPost("successs")]
        public IActionResult PaymentSuccesss([FromForm] IFormCollection form)
        {
            var txnid = form["txnid"].ToString();
            var amount = form["amount"].ToString();
            var email = form["email"].ToString();
            var phone = form["phone"].ToString();
            var corporationId = form["udf1"].ToString(); // you sent this
            var licenceApplicationId = form["udf2"].ToString();

            // (optional) verify hash here

            return Redirect(
                $"http://localhost:4200/trader/payment-success" +
                $"?txnid={txnid}" +
                $"&amount={amount}" +
                $"&email={email}" +
                $"&phone={phone}" +
                $"&corporationId={corporationId}" +
                $"&applicationNo={licenceApplicationId}"
            );
        }
        /* =========================================================
           6️⃣ PAYOUTS
        ========================================================= */
        [Gba.TradeLicense.Api.Services.StaffOnly]
        [Gba.TradeLicense.Api.Services.AdminOnly]
        [HttpGet("payouts")]
        public IActionResult Payouts(int corporationId, DateTime payoutDate)
        {
            var cfg = GetGatewayConfig(corporationId);
            var easebuzz = new Easebuzz(cfg.Salt, cfg.Key, cfg.Env);

            return Ok(JObject.Parse(
                easebuzz.payoutAPI(cfg.Email, payoutDate.ToString("yyyy-MM-dd"))
            ));
        }


        /* ====================================================
                         SUCCESS
          ========================================================*/
        // Easebuzz posts here from the user's browser (surl AND furl) -> no JWT, so anonymous;
        // the response hash is verified before anything is trusted.
        [AllowAnonymous]
        [HttpPost("payment-success")]
        public async Task<IActionResult> PaymentSuccess([FromForm] IFormCollection form)
        {
            var txnid = form["txnid"].ToString();
            try
            {
                // ✅ Safe parsing
                if (!int.TryParse(form["udf1"], out var corporationId))
                    return RedirectToFailed(txnid, "Invalid payment response");

                if (!long.TryParse(form["udf2"], out var applicationId))
                    return RedirectToFailed(txnid, "Invalid payment response");

                if (!decimal.TryParse(form["amount"], NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
                    return RedirectToFailed(txnid, "Invalid payment response");

                var status = form["status"].ToString();
                var email = form["email"].ToString();
                var phone = form["phone"].ToString();

                // 🔐 Verify Easebuzz response hash (rejects forged "status=success" posts)
                var cfg = GetGatewayConfig(corporationId);
                var easebuzz = new Easebuzz(cfg.Salt, cfg.Key, cfg.Env);
                var formValues = form.ToDictionary(x => x.Key, x => x.Value.ToString());

                if (!easebuzz.VerifyResponseHash(formValues))
                    return RedirectToFailed(txnid, "Payment response could not be verified");

                // 🔐 Double-check with Transaction API v2.1 before marking the application paid
                if (status.Equals("success", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var gatewayStatus = Easebuzz.ReadTransactionStatus(
                            await easebuzz.RetrieveTransactionV21Async(txnid));

                        if (gatewayStatus != null &&
                            !gatewayStatus.Equals("success", StringComparison.OrdinalIgnoreCase))
                        {
                            status = gatewayStatus;
                        }
                    }
                    catch
                    {
                        // status API unreachable -> rely on the verified hash
                    }
                }

                using var con = new SqlConnection(_connectionString);

                // 🔐 Same transaction, application, corporation and amount as the payment we started
                var mismatch = await MatchInitiatedPaymentAsync(con, txnid, applicationId, corporationId, amount);
                if (mismatch != null)
                {
                    _logger.LogWarning("payment-success rejected for txnid {TxnId}: {Reason}", txnid, mismatch);
                    con.Execute("usp_Payment_Audit_Log", new
                    {
                        LicenceApplicationId = applicationId,
                        CorporationId = corporationId,
                        TxnId = txnid,
                        Amount = amount,
                        PaymentStage = "MISMATCH",
                        GatewayStatus = status,
                        ResponsePayload = JsonConvert.SerializeObject(formValues)
                    }, commandType: CommandType.StoredProcedure);
                    return RedirectToFailed(txnid, mismatch + ". Please contact support with this Transaction ID.");
                }

                // 🔒 Audit log (UNCHANGED)
                con.Execute("usp_Payment_Audit_Log", new
                {
                    LicenceApplicationId = applicationId,
                    CorporationId = corporationId,
                    TxnId = txnid,
                    Amount = amount,
                    PaymentStage = status.ToUpper(),
                    GatewayStatus = status,
                    ResponsePayload = JsonConvert.SerializeObject(
                        form.ToDictionary(x => x.Key, x => x.Value.ToString()))
                }, commandType: CommandType.StoredProcedure);

                // ✅ Business logic (UNCHANGED)
                if (status.Equals("success", StringComparison.OrdinalIgnoreCase))
                {
                    con.Execute("usp_LicenceApplication_CRUD",
                        new
                        {
                            Action = "PAYMENT_SUCCESS",
                            licenceApplicationID = applicationId
                        },
                        commandType: CommandType.StoredProcedure);
                }
                else
                {
                    var reason = form["error_Message"].ToString();
                    if (string.IsNullOrWhiteSpace(reason)) reason = form["error"].ToString();
                    if (string.IsNullOrWhiteSpace(reason)) reason = $"Payment {status}";
                    return RedirectToFailed(txnid, reason);
                }

                // 🔐 STEP 1: Create payload
                var payload = new
                {
                    txnid,
                    amount,
                    applicationId,
                    email,
                    phone,
                    corporationId,
                    status
                };

                var json = JsonConvert.SerializeObject(payload);

                // 🔐 STEP 2: AES Generate
                using var aes = Aes.Create();
                aes.GenerateKey();
                aes.GenerateIV();

                // 🔐 STEP 3: Encrypt data using helper
                var encryptedData = CryptoHelper.EncryptAES(json, aes.Key, aes.IV);

                // 🔐 STEP 4: Get public key from file
                var basePath = Directory.GetCurrentDirectory();
                var publicKey = CryptoHelper.GetPublicKey();

                // 🔐 STEP 5: Encrypt AES key using RSA
                var encryptedKey = CryptoHelper.EncryptRSA(aes.Key, publicKey);

                var iv = Convert.ToBase64String(aes.IV);

                // 🔐 FINAL REDIRECT (encrypted only)
                return new RedirectResult(
                    $"{FrontendBaseUrl()}/trader/payment-success" +
                    $"?data={Uri.EscapeDataString(encryptedData)}" +
                    $"&key={Uri.EscapeDataString(encryptedKey)}" +
                    $"&iv={Uri.EscapeDataString(iv)}",
                    permanent: false, preserveMethod: false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "payment-success processing failed for txnid {TxnId}", txnid);
                return RedirectToFailed(txnid, "Payment received but could not be processed. Please contact support with this Transaction ID.");
            }
        }
        /* =========================================================
           TRADER: CHECK PAYMENT STATUS
           Traders check status of their own payment by licenceApplicationId.
           Looks up txnid from Payment_Audit_Log, calls Easebuzz Transaction API v2.1.
        ========================================================= */
        [HttpGet("check-status/{licenceApplicationId:long}")]
        public async Task<IActionResult> CheckPaymentStatus(long licenceApplicationId)
        {
            await using var db = new SqlConnection(_connectionString);
            await db.OpenAsync();

            if (!await Services.CallerAccess.MayAccessApplicationAsync(db, User, licenceApplicationId, Services.ApplicationIdKind.Draft))
                return Forbid();

            return await GetPaymentStatusAsync(db, licenceApplicationId);
        }

        // Officer screens use submitted IDs; payment audit rows belong to the online draft.
        [HttpGet("check-status/submitted/{licenceApplicationId:long}")]
        public async Task<IActionResult> CheckSubmittedPaymentStatus(long licenceApplicationId)
        {
            await using var db = new SqlConnection(_connectionString);
            await db.OpenAsync();

            if (!await Services.CallerAccess.OfficerMayAccessAsync(db, User, licenceApplicationId, Services.ApplicationIdKind.Submitted))
                return Forbid();

            var draftId = await db.ExecuteScalarAsync<long?>(
                @"SELECT TOP 1 t.licenceApplicationID
                  FROM dbo.Licence_Application la
                  JOIN dbo.Licence_Application_Temp t ON t.tradeLicenceID = la.tradeLicenceID AND t.loginID = la.loginID
                  WHERE la.licenceApplicationID = @id
                    AND la.licenceApplicationID = (SELECT MAX(latest.licenceApplicationID)
                        FROM dbo.Licence_Application latest WHERE latest.tradeLicenceID = t.tradeLicenceID)
                  ORDER BY t.licenceApplicationID DESC",
                new { id = licenceApplicationId });

            if (draftId == null)
                return NotFound(new { Message = "No online payment record found for this application." });

            return await GetPaymentStatusAsync(db, draftId.Value);
        }

        private async Task<IActionResult> GetPaymentStatusAsync(SqlConnection db, long licenceApplicationId)
        {            var audit = await db.QueryFirstOrDefaultAsync<dynamic>(
                @"SELECT TOP 1 TxnId AS txnId, CorporationId AS corporationId, Amount AS amount, PaymentStage AS paymentStatus, CreatedOn AS createdAt
                  FROM dbo.Payment_Audit_Log
                  WHERE LicenceApplicationId = @id AND ISNULL(IsActive, 1) = 1
                  ORDER BY CreatedOn DESC",
                new { id = licenceApplicationId });

            if (audit == null)
                return NotFound(new { Message = "No payment record found for this application." });

            string txnId = (string)audit.txnId;
            int corpId = (int)audit.corporationId;
            string localStatus = (string)(audit.paymentStatus ?? "UNKNOWN");

            var cfg = GetGatewayConfig(corpId);
            var easebuzz = new Easebuzz(cfg.Salt, cfg.Key, cfg.Env);

            try
            {
                string response = await easebuzz.CheckTransactionV21Async(txnId);
                var json = JObject.Parse(response);

                var gatewayStatus = "unknown";
                if (json["msg"] is JArray arr && arr.Count > 0)
                    gatewayStatus = arr[0]?["status"]?.ToString() ?? "unknown";

                return Ok(new
                {
                    TxnId = txnId,
                    LocalStatus = localStatus,
                    GatewayStatus = gatewayStatus,
                    Amount = (decimal)audit.amount,
                    PaidAt = (DateTime)audit.createdAt,
                    GatewayResponse = json
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to retrieve payment status from gateway for txnid {TxnId}", txnId);
                return Ok(new
                {
                    TxnId = txnId,
                    LocalStatus = localStatus,
                    GatewayStatus = "unavailable",
                    Amount = (decimal)audit.amount,
                    PaidAt = (DateTime)audit.createdAt,
                    Error = "Could not reach payment gateway. Local status shown."
                });
            }
        }

        [HttpGet("decrypt-payment")]
        public IActionResult DecryptPayment(string data, string key, string iv)
        {
            try
            {
                var basePath = Directory.GetCurrentDirectory();

                // 🔐 Get private key
                var privateKey = CryptoHelper.GetPrivateKey();

                // 🔓 Decrypt AES key
                var aesKey = CryptoHelper.DecryptRSA(key, privateKey);

                // 🔓 Decrypt data
                var decryptedJson = CryptoHelper.DecryptAES(
                    data,
                    aesKey,
                    Convert.FromBase64String(iv)
                );

                return Ok(decryptedJson);
            }
            catch
            {
                return BadRequest("Decryption failed");
            }
        }

    }
}
