using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;

namespace Gba.TradeLicense.Api.Services;

public static class LicenceValiditySettings
{
    public sealed record Settings(int ValidityYears, DateTime ModifiedOn);

    // A missing migration keeps the existing validity rules until the database is prepared.
    public static async Task<Settings?> ReadAsync(IDbConnection db)
    {
        try
        {
            return await db.QueryFirstOrDefaultAsync<Settings>(
                "SELECT ValidityYears, ModifiedOn FROM dbo.Licence_Validity_Settings WHERE SettingsId = 1");
        }
        catch (SqlException ex) when (ex.Number == 208) { return null; }
    }

    public static DateTime Expiry(DateTime approvalDate, int years) => approvalDate.Date.AddYears(years).AddDays(-1);
}