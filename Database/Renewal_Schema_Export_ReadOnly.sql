/* =====================================================================================
   READ ONLY - target identity + the structure the licence renewal work depends on.
   No data is changed and no customer data is read (definitions and master lookups only).
   Run with Database/tools/Invoke-ReadOnlySql.ps1 (refuses write statements, always rolls back).

   Result sets
     01 target identity   - confirm this is STAGING / DEV before anything is written
     02 columns           - tables an application / licence / payment touches
     03 constraints       - PK / FK / UNIQUE / CHECK / DEFAULT on those tables
     04 triggers          - definitions (renewal rows must not trip them unexpectedly)
     05 procedures        - application, licence, payment and workflow procedures
     06 application statuses (master)
     07 licence processes (master)
     08 financial years (master)
   ===================================================================================== */
SET NOCOUNT ON;

/* 01 target identity */
SELECT @@SERVERNAME                          AS server_name,
       DB_NAME()                             AS database_name,
       CAST(SERVERPROPERTY('Edition') AS NVARCHAR(128))        AS edition,
       CAST(SERVERPROPERTY('ProductVersion') AS NVARCHAR(128)) AS product_version,
       SUSER_SNAME()                         AS login_name,
       IS_ROLEMEMBER('db_owner')             AS is_db_owner,
       IS_ROLEMEMBER('db_ddladmin')          AS is_ddl_admin;

-- Tables in scope, as a delimited list (no table variable: the runner refuses any INSERT).
DECLARE @tables NVARCHAR(MAX) = N',Licence_Application,Licence_Application_Temp,Licence_Master,Licence_Master_Temp,'
    + N'Licence_Payments,Payment_Audit_Log,Licence_TradeDetails,Licence_Application_Document,'
    + N'Licence_Application_GeoLocation,Licence_Application_PowerHP,Licence_Flow,Licence_ApplicationStatus,'
    + N'Licence_ApplicationStatusDetails,Licence_GBALocation,Master_LicenceProcess,Master_FinancialYear,'
    + N'Licence_Master_Temp_Owner,';

/* 02 columns */
SELECT t.name AS table_name, c.column_id, c.name AS column_name, ty.name AS data_type,
       c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity, c.is_computed,
       dc.definition AS default_definition
FROM sys.tables t
JOIN sys.columns c ON c.object_id = t.object_id
JOIN sys.types ty ON ty.user_type_id = c.user_type_id
LEFT JOIN sys.default_constraints dc ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
WHERE CHARINDEX(N',' + t.name + N',', @tables) > 0
ORDER BY t.name, c.column_id;

/* 03 constraints */
SELECT t.name AS table_name, k.name AS constraint_name, k.type_desc,
       STUFF((SELECT ',' + col.name
              FROM sys.index_columns ic
              JOIN sys.columns col ON col.object_id = ic.object_id AND col.column_id = ic.column_id
              WHERE ic.object_id = k.parent_object_id AND ic.index_id = k.unique_index_id
              ORDER BY ic.key_ordinal FOR XML PATH('')), 1, 1, '') AS key_columns,
       NULL AS referenced_table, NULL AS check_definition
FROM sys.key_constraints k JOIN sys.tables t ON t.object_id = k.parent_object_id AND CHARINDEX(N',' + t.name + N',', @tables) > 0
UNION ALL
SELECT t.name, fk.name, 'FOREIGN_KEY',
       STUFF((SELECT ',' + col.name FROM sys.foreign_key_columns fc
              JOIN sys.columns col ON col.object_id = fc.parent_object_id AND col.column_id = fc.parent_column_id
              WHERE fc.constraint_object_id = fk.object_id FOR XML PATH('')), 1, 1, ''),
       OBJECT_NAME(fk.referenced_object_id), NULL
FROM sys.foreign_keys fk JOIN sys.tables t ON t.object_id = fk.parent_object_id AND CHARINDEX(N',' + t.name + N',', @tables) > 0
UNION ALL
SELECT t.name, cc.name, 'CHECK', NULL, NULL, cc.definition
FROM sys.check_constraints cc JOIN sys.tables t ON t.object_id = cc.parent_object_id AND CHARINDEX(N',' + t.name + N',', @tables) > 0
UNION ALL
SELECT t.name, i.name, CASE WHEN i.is_unique = 1 THEN 'UNIQUE_INDEX' ELSE 'INDEX' END,
       STUFF((SELECT ',' + col.name FROM sys.index_columns ic
              JOIN sys.columns col ON col.object_id = ic.object_id AND col.column_id = ic.column_id
              WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
              ORDER BY ic.key_ordinal FOR XML PATH('')), 1, 1, ''),
       NULL, i.filter_definition
FROM sys.indexes i JOIN sys.tables t ON t.object_id = i.object_id AND CHARINDEX(N',' + t.name + N',', @tables) > 0
WHERE i.is_primary_key = 0 AND i.is_unique_constraint = 0 AND i.type > 0
ORDER BY 1, 3, 2;

/* 04 triggers */
SELECT OBJECT_NAME(tr.parent_id) AS table_name, tr.name AS trigger_name, tr.is_disabled, m.definition
FROM sys.triggers tr
JOIN sys.sql_modules m ON m.object_id = tr.object_id
WHERE CHARINDEX(N',' + OBJECT_NAME(tr.parent_id) + N',', @tables) > 0
ORDER BY 1, 2;

/* 05 procedures */
SELECT o.name AS procedure_name, o.modify_date, m.definition
FROM sys.objects o
JOIN sys.sql_modules m ON m.object_id = o.object_id
WHERE o.type = 'P'
  AND o.name IN ('usp_LicenceApplication_CRUD', 'usp_TradeLicence_CRUD', 'usp_LicenceTradeDetails_CRUD',
                 'usp_LicenceApplication_Document_CRUD', 'usp_LicenceApplicationTemp_GetFullDetails',
                 'usp_Payment_Audit_Log', 'usp_Licence_SubmitAction', 'usp_LicenceApplication_TrackStatus',
                 'usp_LicenceApplication_Workflow_Action', 'usp_Master_FinancialYear_CRUD',
                 'sp_GetTradeLicenceApplications_Approver', 'sp_GetTradeLicenceApplications_SeniorApprover',
                 'sp_GetTradeLicenceApplications_ZoneApprover', 'sp_GetTradeLicenceApplications_Admin',
                 'usp_GeneratedLicenceCertificate_CRUD')
ORDER BY o.name;

/* 06-08 master lookups (no customer data) */
SELECT * FROM dbo.Licence_ApplicationStatus ORDER BY licenceApplicationStatusID;
SELECT * FROM dbo.Master_LicenceProcess ORDER BY licenceProcessID;
SELECT * FROM dbo.Master_FinancialYear;
