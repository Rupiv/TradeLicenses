/*
  FIX: Trade duplication when loading drafts

  ROOT CAUSE: Trade_SubCategory has multiple rows per tradeSubID (different blockPeriodID),
  so the LEFT JOIN fans out 1 trade detail into 2+ rows.

  FIX: Use OUTER APPLY with TOP 1 to pick only the latest row per tradeSubID.

  ALSO: Add DocumentDescription to result set 3 so "Other Supporting Documents"
  descriptions are returned to the frontend.
*/

ALTER PROCEDURE [dbo].[usp_LicenceApplicationTemp_GetFullDetails]
(
    @licenceApplicationID BIGINT
)
AS
BEGIN
    SET NOCOUNT ON;

    IF @licenceApplicationID IS NULL OR @licenceApplicationID <= 0
    BEGIN
        RAISERROR('Valid licenceApplicationID is required.', 16, 1);
        RETURN;
    END;

    IF NOT EXISTS
    (
        SELECT 1
        FROM [dbo].[Licence_Application_Temp]
        WHERE [licenceApplicationID] = @licenceApplicationID
    )
    BEGIN
        RAISERROR('Temp licence application not found for the given licenceApplicationID.', 16, 1);
        RETURN;
    END;

    /* =========================================================
       1) Application header (Temp) with readable names
    ========================================================= */
    SELECT
        lat.[licenceApplicationID],
        lat.[newApplicationNumber],
        lat.[applicationNumber],
        lat.[finanicalYearID],
        lat.[tradeTypeID],
        lat.[bescomRRNumber],
        lat.[GSTNumber],
        lat.[PANNumber],
        lat.[applicationSubmitDate],
        lat.[applicationEntryDate],
        lat.[acknowledgementNumber],
        lat.[acknowledgementDate],
        lat.[acknowledgementSecurityCode],
        lat.[receiptNumber],
        lat.[receiptDate],
        lat.[receiptSecurityCode],
        lat.[licenceFromDate],
        lat.[licenceToDate],
        lat.[licenceApplicationStatusID],
        las.[licenceApplicationStatusName],
        lat.[currentStatus],
        lat.[tradeLicenceID],
        lat.[mohID],
        mm.[mohName],
        lmt.[wardID],
        bw.[wardName],
        bw.[zoneID],
        lat.[loginID],
        lat.[entryOriginLoginID],
        lat.[isActive],
        lat.[InactiveReason],
        lat.[InspectingOfficerID],
        lat.[licenseType],
        lat.[ApplicantRepersenting],
        lat.[docsSubmitted],
        lat.[jathaStatus],
        lat.[ChallanNo],
        lat.[NoOfYearsApplied],
        lat.[IsParkingAreaProvided],
        lmt.[applicantName],
        lmt.[tradeName],
        lmt.[mobileNumber],
        lmt.[emailID],
        lmt.[doorNumber],
        lmt.[address1],
        lmt.[address2],
        lmt.[address3],
        lmt.[pincode],
        lmt.[street],
        lmt.[PIDNumber],
        lmt.[khathaNumber],
        lmt.[surveyNumber]
    FROM [dbo].[Licence_Application_Temp] lat
    LEFT JOIN [dbo].[Licence_ApplicationStatus] las
        ON las.[licenceApplicationStatusID] = lat.[licenceApplicationStatusID]
    LEFT JOIN [dbo].[Licence_Master_Temp] lmt
        ON lmt.[tradeLicenceID] = lat.[tradeLicenceID]
    LEFT JOIN [dbo].[Master_BBMPWard] bw
        ON bw.[wardID] = lmt.[wardID]
    LEFT JOIN [dbo].[Master_MOH] mm
        ON mm.[mohID] = COALESCE(lmt.[mohID], lat.[mohID])
    WHERE lat.[licenceApplicationID] = @licenceApplicationID;

    /* =========================================================
       2) Trade details (Temp) with category names
       FIXED: Use OUTER APPLY TOP 1 instead of LEFT JOIN to
       Trade_SubCategory, which has multiple rows per tradeSubID
       (different blockPeriodID). The old LEFT JOIN fanned out
       1 trade into 2+ rows.
    ========================================================= */
    SELECT
        ltd.[licenceTradeDetailsID],
        ltd.[licenceApplicationID],
        ltd.[tradeSubID],
        tsc.[tradeSubName],
        tmc.[tradeMinorID],
        tmc.[tradeMinorName],
        tjc.[tradeMajorID],
        tjc.[tradeMajorName],
        ltd.[tradeFee]
    FROM [dbo].[Licence_TradeDetails_Temp] ltd
    OUTER APPLY (
        SELECT TOP 1 s.tradeSubName, s.tradeMinorID
        FROM [dbo].[Trade_SubCategory] s
        WHERE s.[tradeSubID] = ltd.[tradeSubID]
        ORDER BY s.[blockPeriodID] DESC, s.[entryDate] DESC
    ) tsc
    LEFT JOIN [dbo].[Trade_MinorCategory] tmc
        ON tmc.[tradeMinorID] = tsc.[tradeMinorID]
    LEFT JOIN [dbo].[Trade_MajorCategory] tjc
        ON tjc.[tradeMajorID] = tmc.[tradeMajorID]
    WHERE ltd.[licenceApplicationID] = @licenceApplicationID
    ORDER BY ltd.[licenceTradeDetailsID];

    /* =========================================================
       3) Application documents with document names
       FIXED: Added DocumentDescription column so "Other
       Supporting Documents" (DocumentID=11) descriptions are
       returned to the frontend.
    ========================================================= */
    SELECT
        lad.[ApplicationDocumentID],
        lad.[LicenceApplicationID],
        lad.[DocumentID],
        md.[documentName],
        lad.[FileName],
        lad.[FilePath],
        lad.[FileExtension],
        lad.[FileSizeKB],
        lad.[IsActive],
        lad.[EntryDate],
        lad.[EntryLoginID],
        lad.[DocumentDescription]
    FROM [dbo].[Licence_Application_Document] lad
    LEFT JOIN [dbo].[Master_Document] md
        ON md.[documentID] = lad.[DocumentID]
    WHERE lad.[LicenceApplicationID] = @licenceApplicationID
    ORDER BY lad.[ApplicationDocumentID];

    /* =========================================================
       4) Geo-location details
    ========================================================= */
    SELECT
        gl.[GeoID],
        gl.[LicenceApplicationID],
        gl.[Latitude],
        gl.[Longitude],
        gl.[RoadID],
        gl.[RoadWidthMtrs],
        gl.[RoadCategoryCode],
        gl.[RoadCategory],
        gl.[IsConfirmed],
        gl.[EntryDate]
    FROM [dbo].[Licence_Application_GeoLocation] gl
    WHERE gl.[LicenceApplicationID] = @licenceApplicationID
    ORDER BY gl.[EntryDate] DESC, gl.[GeoID] DESC;
END
