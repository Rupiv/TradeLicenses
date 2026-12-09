/* Read-only: check horsepower storage and a draft's saved values. */
SET NOCOUNT ON;
DECLARE @DraftApplicationID BIGINT = 352171; -- confirm this is the draft application ID
SELECT DB_NAME() AS DatabaseName,
       CASE WHEN OBJECT_ID(N'dbo.Licence_Application_PowerHP', N'U') IS NULL THEN 'MISSING' ELSE 'PRESENT' END AS PowerStorage;
IF OBJECT_ID(N'dbo.Licence_Application_PowerHP', N'U') IS NOT NULL
    EXEC sys.sp_executesql N'SELECT LicenceApplicationID, PowerHP, GeneratorHP, UpdatedOn FROM dbo.Licence_Application_PowerHP WHERE LicenceApplicationID = @id', N'@id BIGINT', @id=@DraftApplicationID;
