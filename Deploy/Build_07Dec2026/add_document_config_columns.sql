-- ============================================================
-- Migration: Add IsMandatory, IsActive, SortOrder to Master_Document
-- Also updates usp_MasterDocument_CRUD to handle new columns
-- Run on PRODUCTION database: TradeLicence_New_V1
-- ============================================================

BEGIN TRANSACTION;
BEGIN TRY

-- 1. Add columns if they don't already exist
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('Master_Document') AND name = 'IsMandatory')
    ALTER TABLE dbo.Master_Document ADD IsMandatory BIT NOT NULL CONSTRAINT DF_MasterDoc_IsMandatory DEFAULT 1;

IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('Master_Document') AND name = 'IsActive')
    ALTER TABLE dbo.Master_Document ADD IsActive BIT NOT NULL CONSTRAINT DF_MasterDoc_IsActive DEFAULT 1;

IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('Master_Document') AND name = 'SortOrder')
    ALTER TABLE dbo.Master_Document ADD SortOrder INT NOT NULL CONSTRAINT DF_MasterDoc_SortOrder DEFAULT 0;

PRINT 'Columns added (or already exist).';

-- 2. Set SortOrder for existing rows based on current DocumentID order
UPDATE dbo.Master_Document SET SortOrder = DocumentID WHERE SortOrder = 0;

-- 3. Deactivate "Commencement certificate details" (DocumentID = 5)
UPDATE dbo.Master_Document SET IsActive = 0 WHERE DocumentID = 5;
PRINT 'Deactivated DocumentID 5 (Commencement certificate details).';

-- 4. Recreate the stored procedure
IF OBJECT_ID('dbo.usp_MasterDocument_CRUD', 'P') IS NOT NULL
    DROP PROCEDURE dbo.usp_MasterDocument_CRUD;

COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH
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
        FROM dbo.Master_Document
        ORDER BY SortOrder, DocumentID;
    END

    ELSE IF @Action = 'GET_ALL_ACTIVE'
    BEGIN
        SELECT DocumentID, DocumentName, IsMandatory, IsActive, SortOrder
        FROM dbo.Master_Document
        WHERE IsActive = 1
        ORDER BY SortOrder, DocumentID;
    END

    ELSE IF @Action = 'GET_BY_ID'
    BEGIN
        SELECT DocumentID, DocumentName, IsMandatory, IsActive, SortOrder
        FROM dbo.Master_Document
        WHERE DocumentID = @DocumentID;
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
        UPDATE dbo.Master_Document
        SET DocumentName = ISNULL(@DocumentName, DocumentName),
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

PRINT 'usp_MasterDocument_CRUD recreated with IsMandatory, IsActive, SortOrder support.';
