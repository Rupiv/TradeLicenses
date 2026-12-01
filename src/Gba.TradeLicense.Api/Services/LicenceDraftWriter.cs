using System.Data;
using Dapper;
using Gba.TradeLicense.Application.Models;

namespace Gba.TradeLicense.Api.Services
{
    /// <summary>
    /// The two procedure calls that create a draft application (Licence_Master_Temp record, then
    /// the Licence_Application_Temp header). Shared by the New Application form endpoints and the
    /// renewal draft, so both write drafts the same way.
    /// </summary>
    public static class LicenceDraftWriter
    {
        /// <summary>usp_TradeLicence_CRUD INSERT: new Licence_Master_Temp row; returns its tradeLicenceID.</summary>
        public static Task<long> InsertTradeLicenceAsync(IDbConnection db, TradeLicenceDto dto) =>
            db.ExecuteScalarAsync<long>(
                "usp_TradeLicence_CRUD",
                new
                {
                    Action = "INSERT",
                    dto.applicantName,
                    dto.doorNumber,
                    dto.floorNumber,
                    dto.address1,
                    dto.address2,
                    dto.address3,
                    dto.pincode,
                    dto.landLineNumber,
                    dto.mobileNumber,
                    dto.emailID,
                    dto.tradeName,
                    dto.zonalClassificationID,
                    dto.mohID,
                    dto.wardID,
                    dto.PropertyID,
                    dto.PIDNumber,
                    dto.khathaNumber,
                    dto.surveyNumber,
                    dto.street,
                    dto.GISNumber,
                    dto.licenceNumber,
                    dto.licenceCommencementDate,
                    dto.licenceStatusID,
                    dto.oldapplicationNumber,
                    dto.newlicenceNumber
                },
                commandType: CommandType.StoredProcedure);

        /// <summary>usp_LicenceApplication_CRUD INSERT: new Licence_Application_Temp header; returns its id.</summary>
        public static Task<long> InsertApplicationDraftAsync(IDbConnection db, LicenceApplicationUpsertDto dto) =>
            db.ExecuteScalarAsync<long>(
                "usp_LicenceApplication_CRUD",
                new
                {
                    Action = "INSERT",

                    dto.FinanicalYearID,
                    dto.TradeTypeID,

                    BescomRRNumber = dto.BescomRRNumber ?? "",
                    GSTNumber = dto.GSTNumber ?? "",
                    PANNumber = dto.PANNumber ?? "",

                    dto.LicenceFromDate,
                    dto.LicenceToDate,

                    dto.TradeLicenceID,
                    dto.MohID,

                    dto.LoginID,
                    dto.EntryOriginLoginID,
                    dto.InspectingOfficerID,

                    LicenseType = dto.LicenseType ?? "",
                    dto.ApplicantRepersenting,
                    JathaStatus = dto.JathaStatus ?? "",
                    dto.DocsSubmitted,
                    ChallanNo = dto.ChallanNo ?? "",
                    dto.NoOfYearsApplied,
                    dto.IsParkingAreaProvided
                },
                commandType: CommandType.StoredProcedure);
    }
}
