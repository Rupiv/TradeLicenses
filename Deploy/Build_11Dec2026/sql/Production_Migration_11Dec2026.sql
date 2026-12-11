/* =====================================================================================
   PRODUCTION MIGRATION - 11 Dec 2026
   Database: TradeLicence_New_V1

   All checks are idempotent - safe to run multiple times.
   Run this BEFORE deploying the new API + frontend build.

   Changes covered:
     1. floorNumber column on Licence_Master + Licence_Master_Temp
     2. Licence_Application_PowerHP table (power/generator HP for fee validation)
     3. Portal_RequestAudit table (API request audit logging)
     4. Session_Timeout_Settings table (admin-configurable JWT timeout)
     5. Master_Document config columns (IsMandatory, IsActive, SortOrder)
     6. Licence_Renewal table (licence renewal support)
     7. usp_TradeLicence_CRUD update (floorNumber parameter)
     8. usp_MasterDocument_CRUD update (new columns)

   NOTE: GBA Corporation/Ward tables (Master_Corporation, Master_GBAZone, Master_GBAWard,
         Master_LegacyGBAWardMapping, Licence_GBALocation, vw_LicenceCorporation) are
         created by Database/GBA_Corporation_Ward_Migration.sql (1470 lines with 369 ward
         seed rows). Run that script FIRST if those tables don't exist yet:
           SELECT OBJECT_ID('dbo.Master_Corporation', 'U')  -- NULL = need to run it
   ===================================================================================== */
SET NOCOUNT ON;
SET XACT_ABORT ON;

PRINT '=== Production Migration 11-Dec-2026 ===';
PRINT '';

/* ---------- 1. floorNumber column ---------- */
IF NOT EXISTS (
    SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS
    WHERE TABLE_NAME = 'Licence_Master_Temp' AND COLUMN_NAME = 'floorNumber'
)
BEGIN
    ALTER TABLE dbo.Licence_Master_Temp ADD floorNumber VARCHAR(50) NULL;
    PRINT '[OK] Added floorNumber to Licence_Master_Temp';
END
ELSE
    PRINT '[SKIP] floorNumber already exists in Licence_Master_Temp';

IF NOT EXISTS (
    SELECT 1 FROM INFORMATION_SCHEMA.COLUMNS
    WHERE TABLE_NAME = 'Licence_Master' AND COLUMN_NAME = 'floorNumber'
)
BEGIN
    ALTER TABLE dbo.Licence_Master ADD floorNumber VARCHAR(50) NULL;
    PRINT '[OK] Added floorNumber to Licence_Master';
END
ELSE
    PRINT '[SKIP] floorNumber already exists in Licence_Master';
GO

/* ---------- 2. Licence_Application_PowerHP ---------- */
IF OBJECT_ID('dbo.Licence_Application_PowerHP', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Licence_Application_PowerHP
    (
        LicenceApplicationID BIGINT        NOT NULL
            CONSTRAINT PK_Licence_Application_PowerHP PRIMARY KEY,
        PowerHP              DECIMAL(12,4) NOT NULL
            CONSTRAINT CK_LicenceApplicationPowerHP_Power CHECK (PowerHP >= 0),
        GeneratorHP          DECIMAL(12,4) NOT NULL
            CONSTRAINT CK_LicenceApplicationPowerHP_Generator CHECK (GeneratorHP >= 0),
        UpdatedBy            BIGINT        NULL,
        UpdatedOn            DATETIME2(0)  NOT NULL
            CONSTRAINT DF_LicenceApplicationPowerHP_UpdatedOn DEFAULT (SYSUTCDATETIME())
    );
    PRINT '[OK] Created Licence_Application_PowerHP';
END
ELSE
    PRINT '[SKIP] Licence_Application_PowerHP already exists';
GO

/* ---------- 3. Portal_RequestAudit ---------- */
IF OBJECT_ID('dbo.Portal_RequestAudit', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Portal_RequestAudit (
        AuditId       BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        OccurredUtc   DATETIME2(3) NOT NULL,
        ActorLoginId  BIGINT       NULL,
        ActorRole     NVARCHAR(100) NULL,
        HttpMethod    VARCHAR(12)  NOT NULL,
        RoutePattern  NVARCHAR(400) NOT NULL,
        RecordId      BIGINT       NULL,
        StatusCode    INT          NOT NULL,
        CorrelationId VARCHAR(100) NOT NULL,
        DurationMs    BIGINT       NOT NULL
    );
    CREATE INDEX IX_Portal_RequestAudit_OccurredUtc
        ON dbo.Portal_RequestAudit(OccurredUtc DESC, AuditId DESC);
    PRINT '[OK] Created Portal_RequestAudit';
END
ELSE
    PRINT '[SKIP] Portal_RequestAudit already exists';
GO

/* ---------- 4. Session_Timeout_Settings ---------- */
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'Session_Timeout_Settings')
BEGIN
    CREATE TABLE dbo.Session_Timeout_Settings (
        SettingsId      INT        NOT NULL PRIMARY KEY DEFAULT 1,
        TimeoutMinutes  INT        NOT NULL DEFAULT 120,
        ModifiedOn      DATETIME2  NOT NULL DEFAULT SYSUTCDATETIME(),
        ModifiedBy      INT        NULL,
        CONSTRAINT CK_SessionTimeout_Range CHECK (TimeoutMinutes BETWEEN 15 AND 1440)
    );
    INSERT INTO dbo.Session_Timeout_Settings (SettingsId, TimeoutMinutes) VALUES (1, 120);
    PRINT '[OK] Created Session_Timeout_Settings (default 120 min)';
END
ELSE
    PRINT '[SKIP] Session_Timeout_Settings already exists';
GO

/* ---------- 5. Master_Document config columns ---------- */
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('Master_Document') AND name = 'IsMandatory')
    ALTER TABLE dbo.Master_Document ADD IsMandatory BIT NOT NULL CONSTRAINT DF_MasterDoc_IsMandatory DEFAULT 1;

IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('Master_Document') AND name = 'IsActive')
    ALTER TABLE dbo.Master_Document ADD IsActive BIT NOT NULL CONSTRAINT DF_MasterDoc_IsActive DEFAULT 1;

IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('Master_Document') AND name = 'SortOrder')
BEGIN
    ALTER TABLE dbo.Master_Document ADD SortOrder INT NOT NULL CONSTRAINT DF_MasterDoc_SortOrder DEFAULT 0;
    -- Set default sort order
    UPDATE dbo.Master_Document SET SortOrder = DocumentID WHERE SortOrder = 0;
    -- Deactivate "Commencement certificate details"
    UPDATE dbo.Master_Document SET IsActive = 0 WHERE DocumentID = 5;
    PRINT '[OK] Added IsMandatory, IsActive, SortOrder to Master_Document';
END
ELSE
    PRINT '[SKIP] Master_Document config columns already exist';
GO

/* ---------- 6. Licence_Renewal ---------- */
IF OBJECT_ID('dbo.Licence_Renewal', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Licence_Renewal
    (
        renewalID                  BIGINT IDENTITY(1, 1) NOT NULL
            CONSTRAINT PK_Licence_Renewal PRIMARY KEY,
        sourceLicenceApplicationID BIGINT       NOT NULL,
        sourceTradeLicenceID       BIGINT       NOT NULL,
        draftLicenceApplicationID  BIGINT       NOT NULL
            CONSTRAINT UQ_Licence_Renewal_draft UNIQUE,
        loginID                    BIGINT       NOT NULL,
        sourceValidUpto            DATE         NOT NULL,
        renewalFrom                DATE         NOT NULL,
        noOfYears                  INT          NOT NULL
            CONSTRAINT CK_Licence_Renewal_years CHECK (noOfYears >= 1),
        sourcePowerHP              DECIMAL(12, 4) NOT NULL
            CONSTRAINT DF_Licence_Renewal_powerHP DEFAULT (0),
        sourceGeneratorHP          DECIMAL(12, 4) NOT NULL
            CONSTRAINT DF_Licence_Renewal_generatorHP DEFAULT (0),
        createdOn                  DATETIME2(0) NOT NULL
            CONSTRAINT DF_Licence_Renewal_createdOn DEFAULT (SYSDATETIME())
    );
    CREATE INDEX IX_Licence_Renewal_source ON dbo.Licence_Renewal(sourceLicenceApplicationID)
        INCLUDE (draftLicenceApplicationID);
    CREATE INDEX IX_Licence_Renewal_login ON dbo.Licence_Renewal(loginID);
    PRINT '[OK] Created Licence_Renewal';
END
ELSE
    PRINT '[SKIP] Licence_Renewal already exists';
GO

/* ---------- 7. Update usp_TradeLicence_CRUD with floorNumber ---------- */
IF EXISTS (SELECT 1 FROM sys.procedures WHERE name = 'usp_TradeLicence_CRUD')
BEGIN
    -- Check if the SP already has floorNumber parameter
    IF NOT EXISTS (
        SELECT 1 FROM sys.parameters p
        JOIN sys.procedures sp ON p.object_id = sp.object_id
        WHERE sp.name = 'usp_TradeLicence_CRUD' AND p.name = '@floorNumber'
    )
    BEGIN
        PRINT '[INFO] usp_TradeLicence_CRUD needs floorNumber parameter - updating...';
        EXEC('
        ALTER PROCEDURE [dbo].[usp_TradeLicence_CRUD]
        (
            @Action                 VARCHAR(30),
            @tradeLicenceID         BIGINT = NULL,
            @applicantName          VARCHAR(200) = NULL,
            @doorNumber             VARCHAR(50) = NULL,
            @floorNumber            VARCHAR(50) = NULL,
            @address1               VARCHAR(200) = NULL,
            @address2               VARCHAR(200) = NULL,
            @address3               VARCHAR(200) = NULL,
            @pincode                VARCHAR(10) = NULL,
            @landLineNumber         VARCHAR(20) = NULL,
            @mobileNumber           VARCHAR(15) = NULL,
            @emailID                VARCHAR(100) = NULL,
            @tradeName              VARCHAR(200) = NULL,
            @zonalClassificationID  INT = NULL,
            @mohID                  INT = NULL,
            @wardID                 INT = NULL,
            @PropertyID             INT = NULL,
            @PIDNumber              VARCHAR(50) = NULL,
            @khathaNumber           VARCHAR(50) = NULL,
            @surveyNumber           VARCHAR(50) = NULL,
            @street                 VARCHAR(200) = NULL,
            @GISNumber              VARCHAR(50) = NULL,
            @licenceNumber          VARCHAR(50) = NULL,
            @licenceCommencementDate DATE = NULL,
            @licenceStatusID        INT = NULL,
            @oldapplicationNumber   VARCHAR(50) = NULL,
            @newlicenceNumber       VARCHAR(50) = NULL,
            @searchText             VARCHAR(200) = NULL
        )
        AS
        BEGIN
            SET NOCOUNT ON;

            IF @Action = ''INSERT''
            BEGIN
                INSERT INTO Licence_Master_Temp
                (applicantName, doorNumber, floorNumber, address1, address2, address3,
                 pincode, landLineNumber, mobileNumber, emailID, tradeName,
                 zonalClassificationID, mohID, wardID, PropertyID,
                 PIDNumber, khathaNumber, surveyNumber, street, GISNumber,
                 licenceNumber, licenceCommencementDate, licenceStatusID,
                 oldapplicationNumber, newlicenceNumber)
                VALUES
                (@applicantName, @doorNumber, @floorNumber, @address1, @address2, @address3,
                 @pincode, @landLineNumber, @mobileNumber, @emailID, @tradeName,
                 @zonalClassificationID, @mohID, @wardID, @PropertyID,
                 @PIDNumber, @khathaNumber, @surveyNumber, @street, @GISNumber,
                 @licenceNumber, @licenceCommencementDate, @licenceStatusID,
                 @oldapplicationNumber, @newlicenceNumber);
                SELECT SCOPE_IDENTITY() AS tradeLicenceID;
                RETURN;
            END

            IF @Action = ''UPDATE''
            BEGIN
                UPDATE Licence_Master_Temp SET
                    applicantName = @applicantName, doorNumber = @doorNumber, floorNumber = @floorNumber,
                    address1 = @address1, address2 = @address2, address3 = @address3,
                    pincode = @pincode, landLineNumber = @landLineNumber, mobileNumber = @mobileNumber,
                    emailID = @emailID, tradeName = @tradeName,
                    zonalClassificationID = @zonalClassificationID, mohID = @mohID, wardID = @wardID,
                    PropertyID = @PropertyID, PIDNumber = @PIDNumber, khathaNumber = @khathaNumber,
                    surveyNumber = @surveyNumber, street = @street, GISNumber = @GISNumber,
                    licenceNumber = @licenceNumber, licenceCommencementDate = @licenceCommencementDate,
                    licenceStatusID = @licenceStatusID,
                    oldapplicationNumber = @oldapplicationNumber, newlicenceNumber = @newlicenceNumber
                WHERE tradeLicenceID = @tradeLicenceID;
                SELECT 1 AS Updated;
                RETURN;
            END

            IF @Action = ''GET_BY_ID''
            BEGIN
                SELECT * FROM Licence_Master_Temp WHERE tradeLicenceID = @tradeLicenceID;
                RETURN;
            END

            IF @Action = ''SEARCH''
            BEGIN
                SELECT TOP 100 * FROM Licence_Master_Temp
                WHERE (@searchText IS NULL
                       OR applicantName LIKE ''%'' + @searchText + ''%''
                       OR tradeName LIKE ''%'' + @searchText + ''%''
                       OR mobileNumber LIKE ''%'' + @searchText + ''%'');
                RETURN;
            END

            IF @Action = ''DELETE_TEMP''
            BEGIN
                DELETE FROM Licence_Master_Temp WHERE tradeLicenceID = @tradeLicenceID;
                SELECT 1 AS Deleted;
                RETURN;
            END

            IF @Action = ''FINAL_SUBMIT''
            BEGIN
                INSERT INTO Licence_Master
                (applicantName, doorNumber, floorNumber, address1, address2, address3,
                 pincode, landLineNumber, mobileNumber, emailID, tradeName,
                 zonalClassificationID, mohID, wardID, PropertyID,
                 PIDNumber, khathaNumber, surveyNumber, street, GISNumber,
                 licenceNumber, licenceCommencementDate, licenceStatusID,
                 oldapplicationNumber, newlicenceNumber)
                SELECT
                    applicantName, doorNumber, floorNumber, address1, address2, address3,
                    pincode, landLineNumber, mobileNumber, emailID, tradeName,
                    zonalClassificationID, mohID, wardID, PropertyID,
                    PIDNumber, khathaNumber, surveyNumber, street, GISNumber,
                    licenceNumber, licenceCommencementDate, licenceStatusID,
                    oldapplicationNumber, newlicenceNumber
                FROM Licence_Master_Temp WHERE tradeLicenceID = @tradeLicenceID;
                DECLARE @newID BIGINT = SCOPE_IDENTITY();
                SELECT @newID AS tradeLicenceID, 1 AS Submitted;
                RETURN;
            END
        END
        ');
        PRINT '[OK] Updated usp_TradeLicence_CRUD with floorNumber';
    END
    ELSE
        PRINT '[SKIP] usp_TradeLicence_CRUD already has floorNumber parameter';
END
ELSE
    PRINT '[WARN] usp_TradeLicence_CRUD not found!';
GO

/* ---------- 8. Update usp_MasterDocument_CRUD ---------- */
IF EXISTS (SELECT 1 FROM sys.procedures WHERE name = 'usp_MasterDocument_CRUD')
    DROP PROCEDURE dbo.usp_MasterDocument_CRUD;
GO

CREATE PROCEDURE dbo.usp_MasterDocument_CRUD
    @Action       VARCHAR(20),
    @DocumentID   INT          = NULL,
    @DocumentName VARCHAR(200) = NULL,
    @IsMandatory  BIT          = NULL,
    @IsActive     BIT          = NULL,
    @SortOrder    INT          = NULL
AS
BEGIN
    SET NOCOUNT ON;

    IF @Action = 'GET_ALL'
    BEGIN
        SELECT DocumentID, DocumentName, IsMandatory, IsActive, SortOrder
        FROM dbo.Master_Document ORDER BY SortOrder, DocumentID;
    END

    ELSE IF @Action = 'GET_ALL_ACTIVE'
    BEGIN
        SELECT DocumentID, DocumentName, IsMandatory, IsActive, SortOrder
        FROM dbo.Master_Document WHERE IsActive = 1 ORDER BY SortOrder, DocumentID;
    END

    ELSE IF @Action = 'GET_BY_ID'
    BEGIN
        SELECT DocumentID, DocumentName, IsMandatory, IsActive, SortOrder
        FROM dbo.Master_Document WHERE DocumentID = @DocumentID;
    END

    ELSE IF @Action = 'INSERT'
    BEGIN
        INSERT INTO dbo.Master_Document (DocumentName, IsMandatory, IsActive, SortOrder)
        VALUES (
            @DocumentName,
            ISNULL(@IsMandatory, 1),
            ISNULL(@IsActive, 1),
            ISNULL(@SortOrder, (SELECT ISNULL(MAX(SortOrder), 0) + 1 FROM dbo.Master_Document))
        );
        SELECT SCOPE_IDENTITY() AS DocumentID;
    END

    ELSE IF @Action = 'UPDATE'
    BEGIN
        UPDATE dbo.Master_Document SET
            DocumentName = ISNULL(@DocumentName, DocumentName),
            IsMandatory  = ISNULL(@IsMandatory, IsMandatory),
            IsActive     = ISNULL(@IsActive, IsActive),
            SortOrder    = ISNULL(@SortOrder, SortOrder)
        WHERE DocumentID = @DocumentID;
    END

    ELSE IF @Action = 'DELETE'
    BEGIN
        DELETE FROM dbo.Master_Document WHERE DocumentID = @DocumentID;
    END
END
GO

PRINT '[OK] usp_MasterDocument_CRUD updated';
GO

/* ---------- VERIFICATION ---------- */
PRINT '';
PRINT '=== Verification ===';
SELECT 'floorNumber (Master)' AS [check],
       CASE WHEN COL_LENGTH('dbo.Licence_Master', 'floorNumber') IS NOT NULL THEN 'OK' ELSE 'MISSING' END AS status
UNION ALL
SELECT 'floorNumber (Temp)',
       CASE WHEN COL_LENGTH('dbo.Licence_Master_Temp', 'floorNumber') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL
SELECT 'Licence_Application_PowerHP',
       CASE WHEN OBJECT_ID('dbo.Licence_Application_PowerHP', 'U') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL
SELECT 'Portal_RequestAudit',
       CASE WHEN OBJECT_ID('dbo.Portal_RequestAudit', 'U') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL
SELECT 'Session_Timeout_Settings',
       CASE WHEN OBJECT_ID('dbo.Session_Timeout_Settings', 'U') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL
SELECT 'Master_Document.IsMandatory',
       CASE WHEN COL_LENGTH('dbo.Master_Document', 'IsMandatory') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL
SELECT 'Licence_Renewal',
       CASE WHEN OBJECT_ID('dbo.Licence_Renewal', 'U') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL
SELECT 'Master_Corporation (GBA)',
       CASE WHEN OBJECT_ID('dbo.Master_Corporation', 'U') IS NOT NULL THEN 'OK' ELSE 'MISSING - run GBA_Corporation_Ward_Migration.sql' END
UNION ALL
SELECT 'Licence_GBALocation (GBA)',
       CASE WHEN OBJECT_ID('dbo.Licence_GBALocation', 'U') IS NOT NULL THEN 'OK' ELSE 'MISSING - run GBA_Corporation_Ward_Migration.sql' END
UNION ALL
SELECT 'vw_LicenceCorporation (GBA)',
       CASE WHEN OBJECT_ID('dbo.vw_LicenceCorporation', 'V') IS NOT NULL THEN 'OK' ELSE 'MISSING - run GBA_Corporation_Ward_Migration.sql' END;

PRINT '';
PRINT '=== Migration complete ===';
GO
