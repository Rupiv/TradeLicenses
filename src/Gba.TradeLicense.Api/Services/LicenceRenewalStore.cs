using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Gba.TradeLicense.Api.Services
{
    /// <summary>
    /// dbo.Licence_Renewal (Database/GBA_LicenceRenewal_Migration.sql): which approved licence a renewal
    /// draft renews, and the period / years fixed when it started. Everything else about a renewal
    /// lives in the ordinary application tables. Every method tolerates the table not existing yet
    /// (renewal then reports "not enabled" and no other feature changes).
    /// </summary>
    public static class LicenceRenewalStore
    {
        private const int InvalidObjectName = 208;

        public sealed class RenewalLink
        {
            public long RenewalID { get; set; }
            public long SourceLicenceApplicationID { get; set; }
            public long SourceTradeLicenceID { get; set; }
            public long DraftLicenceApplicationID { get; set; }
            public long LoginID { get; set; }
            public DateTime SourceValidUpto { get; set; }
            public DateTime RenewalFrom { get; set; }
            public int NoOfYears { get; set; }
            public decimal SourcePowerHP { get; set; }
            public decimal SourceGeneratorHP { get; set; }
            public DateTime CreatedOn { get; set; }

            public DateTime RenewalTo => LicenceRenewalRules.RenewalTo(SourceValidUpto, NoOfYears);
        }

        /// <summary>A renewal plus what the database records about its progress.</summary>
        public sealed class RenewalProgress
        {
            public long RenewalID { get; set; }
            public long SourceLicenceApplicationID { get; set; }
            public long DraftLicenceApplicationID { get; set; }
            public DateTime SourceValidUpto { get; set; }
            public DateTime RenewalFrom { get; set; }
            public int NoOfYears { get; set; }
            public DateTime CreatedOn { get; set; }
            public int DraftExists { get; set; }
            public DateTime? PaidOn { get; set; }
            public decimal? AmountPaid { get; set; }
            public long? FinalId { get; set; }
            public string? FinalNumber { get; set; }
            public int? FinalStatusId { get; set; }
            public string? FinalStatusName { get; set; }

            public DateTime RenewalTo => LicenceRenewalRules.RenewalTo(SourceValidUpto, NoOfYears);
            public RenewalStage Stage(DateTime today) =>
                LicenceRenewalRules.Stage(DraftExists == 1, PaidOn, FinalStatusId, today);
        }

        private const string LinkColumns =
            @"CAST(r.renewalID AS BIGINT) AS RenewalID, CAST(r.sourceLicenceApplicationID AS BIGINT) AS SourceLicenceApplicationID,
              CAST(r.sourceTradeLicenceID AS BIGINT) AS SourceTradeLicenceID,
              CAST(r.draftLicenceApplicationID AS BIGINT) AS DraftLicenceApplicationID, CAST(r.loginID AS BIGINT) AS LoginID,
              CAST(r.sourceValidUpto AS DATETIME) AS SourceValidUpto, CAST(r.renewalFrom AS DATETIME) AS RenewalFrom,
              r.noOfYears AS NoOfYears, r.sourcePowerHP AS SourcePowerHP, r.sourceGeneratorHP AS SourceGeneratorHP,
              CAST(r.createdOn AS DATETIME) AS CreatedOn";

        public static async Task<bool> TableExistsAsync(IDbConnection db, IDbTransaction? tx = null) =>
            await db.ExecuteScalarAsync<int>("SELECT CASE WHEN OBJECT_ID('dbo.Licence_Renewal', 'U') IS NULL THEN 0 ELSE 1 END",
                transaction: tx) == 1;

        /// <summary>The renewal a draft (Licence_Application_Temp id) belongs to, or null (also when the table is missing).</summary>
        public static async Task<RenewalLink?> GetByDraftAsync(IDbConnection db, long draftLicenceApplicationId, IDbTransaction? tx = null)
        {
            try
            {
                return await db.QueryFirstOrDefaultAsync<RenewalLink>(
                    $"SELECT {LinkColumns} FROM dbo.Licence_Renewal r WHERE r.draftLicenceApplicationID = @draftLicenceApplicationId",
                    new { draftLicenceApplicationId }, tx);
            }
            catch (SqlException ex) when (ex.Number == InvalidObjectName)
            {
                return null;
            }
        }

        /// <summary>
        /// The renewal whose draft still uses this Licence_Master_Temp record (tradeLicenceID of a
        /// not-yet-submitted renewal draft), or null.
        /// </summary>
        public static async Task<RenewalLink?> GetByDraftTradeLicenceAsync(IDbConnection db, long tempTradeLicenceId)
        {
            try
            {
                return await db.QueryFirstOrDefaultAsync<RenewalLink>(
                    $@"SELECT TOP 1 {LinkColumns}
                       FROM dbo.Licence_Renewal r
                       JOIN dbo.Licence_Application_Temp t ON t.licenceApplicationID = r.draftLicenceApplicationID
                       WHERE t.tradeLicenceID = @tempTradeLicenceId AND t.licenceApplicationStatusID = @draft
                       ORDER BY r.renewalID DESC",
                    new { tempTradeLicenceId, draft = LicenceRenewalRules.StatusDraft });
            }
            catch (SqlException ex) when (ex.Number == InvalidObjectName)
            {
                return null;
            }
        }

        public static Task<long> InsertAsync(IDbConnection db, RenewalLink link) =>
            db.ExecuteScalarAsync<long>(
                @"INSERT INTO dbo.Licence_Renewal
                      (sourceLicenceApplicationID, sourceTradeLicenceID, draftLicenceApplicationID, loginID,
                       sourceValidUpto, renewalFrom, noOfYears, sourcePowerHP, sourceGeneratorHP)
                  OUTPUT INSERTED.renewalID
                  VALUES (@SourceLicenceApplicationID, @SourceTradeLicenceID, @DraftLicenceApplicationID, @LoginID,
                          @SourceValidUpto, @RenewalFrom, @NoOfYears, @SourcePowerHP, @SourceGeneratorHP)",
                link);

        /// <summary>
        /// Renewals of these approved licences, newest first, with the facts their stage is derived from:
        /// does the draft still exist, when was it paid (gateway-verified), and the application it was
        /// submitted as. Empty when the table is missing.
        /// </summary>
        public static async Task<List<RenewalProgress>> GetProgressAsync(IDbConnection db, IEnumerable<long> sourceLicenceApplicationIds)
        {
            var ids = sourceLicenceApplicationIds.Distinct().ToArray();
            if (ids.Length == 0) return new List<RenewalProgress>();
            try
            {
                var result = new List<RenewalProgress>();
                foreach (var chunk in ids.Chunk(1000))
                {
                    result.AddRange(await db.QueryAsync<RenewalProgress>(
                        @"SELECT CAST(r.renewalID AS BIGINT) AS RenewalID,
                                 CAST(r.sourceLicenceApplicationID AS BIGINT) AS SourceLicenceApplicationID,
                                 CAST(r.draftLicenceApplicationID AS BIGINT) AS DraftLicenceApplicationID,
                                 CAST(r.sourceValidUpto AS DATETIME) AS SourceValidUpto, CAST(r.renewalFrom AS DATETIME) AS RenewalFrom,
                                 r.noOfYears AS NoOfYears, CAST(r.createdOn AS DATETIME) AS CreatedOn,
                                 CASE WHEN t.licenceApplicationID IS NULL THEN 0 ELSE 1 END AS DraftExists,
                                 pay.PaidOn, pay.AmountPaid,
                                 fin.FinalId, fin.FinalNumber, fin.FinalStatusId, fin.FinalStatusName
                          FROM dbo.Licence_Renewal r
                          LEFT JOIN dbo.Licence_Application_Temp t ON t.licenceApplicationID = r.draftLicenceApplicationID
                          OUTER APPLY (
                              SELECT TOP 1 p.CreatedOn AS PaidOn, p.Amount AS AmountPaid
                              FROM dbo.Payment_Audit_Log p
                              WHERE p.LicenceApplicationId = r.draftLicenceApplicationID AND p.PaymentStage = 'SUCCESS'
                                AND ISNULL(p.IsActive, 1) = 1
                              ORDER BY p.CreatedOn
                          ) pay
                          OUTER APPLY (
                              -- the application the draft was submitted as (same rule as ApplicationViewController,
                              -- plus same applicant, and only once the draft has left the draft status)
                              SELECT TOP 1 CAST(la.licenceApplicationID AS BIGINT) AS FinalId, la.applicationNumber AS FinalNumber,
                                     la.licenceApplicationStatusID AS FinalStatusId,
                                     COALESCE(mp.licenceProcessName, las.licenceApplicationStatusName) AS FinalStatusName
                              FROM dbo.Licence_Application la
                              LEFT JOIN dbo.Master_LicenceProcess mp ON mp.licenceProcessID = la.licenceApplicationStatusID
                              LEFT JOIN dbo.Licence_ApplicationStatus las ON las.licenceApplicationStatusID = la.licenceApplicationStatusID
                              WHERE t.licenceApplicationStatusID <> @draft
                                AND la.tradeLicenceID = t.tradeLicenceID AND la.loginID = t.loginID
                                AND la.licenceApplicationID <> r.sourceLicenceApplicationID
                                AND la.applicationSubmitDate >= CAST(r.createdOn AS DATE)
                              ORDER BY la.licenceApplicationID DESC
                          ) fin
                          WHERE r.sourceLicenceApplicationID IN @ids
                          ORDER BY r.renewalID DESC",
                        new { ids = chunk, draft = LicenceRenewalRules.StatusDraft }));
                }
                return result.OrderByDescending(r => r.RenewalID).ToList();
            }
            catch (SqlException ex) when (ex.Number == InvalidObjectName)
            {
                return new List<RenewalProgress>();
            }
        }

        /// <summary>Trade sub-categories of an approved licence (final trade rows; older licences: power-details rows).</summary>
        public static async Task<List<int>> SourceTradeSubIdsAsync(IDbConnection db, long sourceLicenceApplicationId)
        {
            var subs = (await db.QueryAsync<int>(
                "SELECT tradeSubID FROM dbo.Licence_TradeDetails WHERE licenceApplicationID = @id AND tradeSubID IS NOT NULL",
                new { id = sourceLicenceApplicationId })).ToList();
            if (subs.Count == 0)
            {
                subs = (await db.QueryAsync<int>(
                    "SELECT tradeSubID FROM dbo.Licence_PowerDetails WHERE licenceApplicationID = @id AND tradeSubID IS NOT NULL",
                    new { id = sourceLicenceApplicationId })).ToList();
            }
            // Distinct: the form and the trade procedure treat a trade once (the procedure repeats rows
            // because Trade_SubCategory has duplicate ids), so a renewal compares trade sets.
            return subs.Distinct().OrderBy(x => x).ToList();
        }

        /// <summary>Trade sub-categories currently saved on a draft (same procedure the payment fee uses).</summary>
        public static async Task<List<int>> DraftTradeSubIdsAsync(IDbConnection db, long draftLicenceApplicationId)
        {
            var rows = await db.QueryAsync(
                "usp_LicenceTradeDetails_CRUD",
                new { Action = "GET_BY_APP_ID", TempLicenceApplicationID = draftLicenceApplicationId },
                commandType: CommandType.StoredProcedure);
            var subs = new List<int>();
            foreach (var row in rows)
            {
                var dict = (IDictionary<string, object>)row;
                var key = dict.Keys.FirstOrDefault(k => string.Equals(k, "tradeSubID", StringComparison.OrdinalIgnoreCase));
                if (key != null && dict[key] != null && int.TryParse(dict[key].ToString(), out var sub))
                    subs.Add(sub);
            }
            return subs.Distinct().OrderBy(x => x).ToList();
        }
    }
}
