using System.Data;
using Dapper;
using Gba.TradeLicense.Application.Abstractions;
using Microsoft.Data.SqlClient;

namespace Gba.TradeLicense.Api.Services
{
    /// <summary>
    /// Sends the applicant SMS alerts (SMS_Template_Master) for application events.
    /// An SMS failure is logged and never fails the business action that triggered it.
    /// </summary>
    public class ApplicationSmsNotifier
    {
        // Licence_Process IDs used by the approver screens
        public const int ProcessApproved = 3;
        public const int ProcessRejected = 4;

        private readonly ISmsService _sms;
        private readonly IConfiguration _config;
        private readonly ILogger<ApplicationSmsNotifier> _logger;

        public ApplicationSmsNotifier(ISmsService sms, IConfiguration config, ILogger<ApplicationSmsNotifier> logger)
        {
            _sms = sms;
            _config = config;
            _logger = logger;
        }

        // "... {#var#} City Corporation Trade License." -> same value the OTP SMS uses
        private string CorporationName => _config["Sms:CorporationName"] ?? "BBMP";

        // APP_RECEIVED : "Your Application Number {#var#} for Trade License has been received."
        // (draft id: the Licence_Application_Temp id that was just submitted)
        public Task ApplicationReceivedAsync(long licenceApplicationId, string? applicationNumber = null)
            => SendForApplicationAsync("APP_RECEIVED", licenceApplicationId, ApplicationIdKind.Draft, applicationNumber, includeCorporation: false);

        // PROVISIONAL_ISSUED : "Your Application Number {#var#} has been received hence provisional Trade License is hereby issued."
        public Task ProvisionalIssuedAsync(long licenceApplicationId, string? applicationNumber = null)
            => SendForApplicationAsync("PROVISIONAL_ISSUED", licenceApplicationId, ApplicationIdKind.Draft, applicationNumber, includeCorporation: false);

        // APP_APPROVED / APP_REJECTED after an approver action (submitted Licence_Application id)
        public Task ProcessActionAsync(long licenceApplicationId, int licenceProcessId)
            => licenceProcessId switch
            {
                ProcessApproved => SendForApplicationAsync("APP_APPROVED", licenceApplicationId, ApplicationIdKind.Submitted, null, includeCorporation: true),
                ProcessRejected => SendForApplicationAsync("APP_REJECTED", licenceApplicationId, ApplicationIdKind.Submitted, null, includeCorporation: false),
                _ => Task.CompletedTask
            };

        /// <summary>
        /// Applicant mobile + application number. The id kind is explicit: draft and submitted ids are
        /// separate sequences, and a lookup that could read either table might text a stranger.
        ///   Submitted: Licence_Application -> its Licence_Master record.
        ///   Draft: the application it was submitted as (same applicant, draft no longer in draft
        ///          status) -> its Licence_Master record; while still a draft, its Licence_Master_Temp record.
        /// </summary>
        public const string SubmittedContactSql = @"
            SELECT TOP 1 LTRIM(RTRIM(m.mobileNumber)) AS Mobile, la.applicationNumber AS ApplicationNumber
            FROM dbo.Licence_Application la
            JOIN dbo.Licence_Master m ON m.tradeLicenceID = la.tradeLicenceID
            WHERE la.licenceApplicationID = @id";

        public const string DraftContactSql = @"
            SELECT TOP 1 Mobile, ApplicationNumber FROM (
                SELECT LTRIM(RTRIM(m.mobileNumber)) AS Mobile, la.applicationNumber AS ApplicationNumber,
                       1 AS pref, la.licenceApplicationID AS ord
                FROM dbo.Licence_Application_Temp t
                JOIN dbo.Licence_Application la ON la.tradeLicenceID = t.tradeLicenceID AND la.loginID = t.loginID
                JOIN dbo.Licence_Master m ON m.tradeLicenceID = la.tradeLicenceID
                WHERE t.licenceApplicationID = @id AND t.licenceApplicationStatusID <> 1
                UNION ALL
                SELECT LTRIM(RTRIM(mt.mobileNumber)), NULL, 2, 0
                FROM dbo.Licence_Application_Temp t
                JOIN dbo.Licence_Master_Temp mt ON mt.tradeLicenceID = t.tradeLicenceID
                WHERE t.licenceApplicationID = @id AND t.licenceApplicationStatusID = 1
            ) x
            ORDER BY pref, ord DESC";

        private async Task SendForApplicationAsync(
            string templateKey, long licenceApplicationId, ApplicationIdKind kind, string? applicationNumber, bool includeCorporation)
        {
            try
            {
                using IDbConnection db = new SqlConnection(_config.GetConnectionString("Default"));

                var contact = await db.QueryFirstOrDefaultAsync<(string? Mobile, string? ApplicationNumber)>(
                    kind == ApplicationIdKind.Submitted ? SubmittedContactSql : DraftContactSql,
                    new { id = licenceApplicationId });

                var mobile = contact.Mobile;
                var appNo = applicationNumber
                            ?? (string.IsNullOrWhiteSpace(contact.ApplicationNumber) ? null : contact.ApplicationNumber)
                            ?? licenceApplicationId.ToString();

                if (string.IsNullOrWhiteSpace(mobile))
                {
                    _logger.LogWarning("SMS {TemplateKey} skipped for application {Id}: no mobile number",
                        templateKey, licenceApplicationId);
                    return;
                }

                var response = includeCorporation
                    ? await _sms.SendAsync(templateKey, mobile, appNo, CorporationName)
                    : await _sms.SendAsync(templateKey, mobile, appNo);

                _logger.LogInformation("SMS {TemplateKey} for application {Id} -> {Response}",
                    templateKey, licenceApplicationId, response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SMS {TemplateKey} failed for application {Id}", templateKey, licenceApplicationId);
            }
        }
    }
}
