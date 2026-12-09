/* Read-only: export draft deletion procedure and check HP storage. */
SET NOCOUNT ON;
SELECT DB_NAME() AS DatabaseName,
       CASE WHEN OBJECT_ID(N'dbo.Licence_Application_PowerHP', N'U') IS NULL THEN 'MISSING' ELSE 'PRESENT' END AS PowerHpTable,
       OBJECT_DEFINITION(OBJECT_ID(N'dbo.usp_LicenceApplication_CRUD', N'P')) AS LicenceApplicationCrudDefinition;
