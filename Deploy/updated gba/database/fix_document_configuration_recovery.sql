/* Recovery for the failed document-configuration script.
   Run the COMPLETE file in SSMS, in the intended database, after backing up
   dbo.Master_Document and the current definition of dbo.usp_MasterDocument_CRUD.
   Review the replacement procedure against the current definition first.
   No document is explicitly deactivated by this script.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME() <> N'TradeLicence_New_V1'
    THROW 50000, 'Wrong database. Select TradeLicence_New_V1 before running.', 1;
IF OBJECT_ID(N'dbo.Master_Document', N'U') IS NULL
    THROW 50001, 'dbo.Master_Document not found; no changes made.', 1;

BEGIN TRY
    BEGIN TRANSACTION;
    IF COL_LENGTH(N'dbo.Master_Document', N'IsMandatory') IS NULL
        ALTER TABLE dbo.Master_Document ADD IsMandatory BIT NOT NULL CONSTRAINT DF_MasterDoc_IsMandatory DEFAULT 1;
    IF COL_LENGTH(N'dbo.Master_Document', N'IsActive') IS NULL
        ALTER TABLE dbo.Master_Document ADD IsActive BIT NOT NULL CONSTRAINT DF_MasterDoc_IsActive DEFAULT 1;
    DECLARE @AddedSortOrder BIT = 0;
    IF COL_LENGTH(N'dbo.Master_Document', N'SortOrder') IS NULL
    BEGIN
        ALTER TABLE dbo.Master_Document ADD SortOrder INT NOT NULL CONSTRAINT DF_MasterDoc_SortOrder DEFAULT 0;
        SET @AddedSortOrder = 1;
    END;

    -- Dynamic compilation happens after ALTER TABLE, within the same transaction.
    IF @AddedSortOrder = 1
        EXEC sys.sp_executesql N'UPDATE dbo.Master_Document SET SortOrder = DocumentID WHERE SortOrder = 0;';
    EXEC sys.sp_executesql N'CREATE OR ALTER PROCEDURE dbo.usp_MasterDocument_CRUD
    @Action       VARCHAR(20),
    @DocumentID   INT          = NULL,
    @DocumentName VARCHAR(200) = NULL,
    @IsMandatory  BIT          = NULL,
    @IsActive     BIT          = NULL,
    @SortOrder    INT          = NULL
AS
BEGIN
    SET NOCOUNT ON;

    IF @Action = ''GET_ALL''
    BEGIN
        SELECT DocumentID, DocumentName, IsMandatory, IsActive, SortOrder
        FROM dbo.Master_Document
        ORDER BY SortOrder, DocumentID;
    END

    ELSE IF @Action = ''GET_ALL_ACTIVE''
    BEGIN
        SELECT DocumentID, DocumentName, IsMandatory, IsActive, SortOrder
        FROM dbo.Master_Document
        WHERE IsActive = 1
        ORDER BY SortOrder, DocumentID;
    END

    ELSE IF @Action = ''GET_BY_ID''
    BEGIN
        SELECT DocumentID, DocumentName, IsMandatory, IsActive, SortOrder
        FROM dbo.Master_Document
        WHERE DocumentID = @DocumentID;
    END

    ELSE IF @Action = ''INSERT''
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

    ELSE IF @Action = ''UPDATE''
    BEGIN
        UPDATE dbo.Master_Document
        SET DocumentName = ISNULL(@DocumentName, DocumentName),
            IsMandatory  = ISNULL(@IsMandatory, IsMandatory),
            IsActive     = ISNULL(@IsActive, IsActive),
            SortOrder    = ISNULL(@SortOrder, SortOrder)
        WHERE DocumentID = @DocumentID;
    END

    ELSE IF @Action = ''DELETE''
    BEGIN
        DELETE FROM dbo.Master_Document WHERE DocumentID = @DocumentID;
    END
END';
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;

SELECT DB_NAME() AS DatabaseName, c.name AS ColumnName
FROM sys.columns c
WHERE c.object_id = OBJECT_ID(N'dbo.Master_Document')
  AND c.name IN (N'IsMandatory', N'IsActive', N'SortOrder')
ORDER BY c.name;
SELECT OBJECT_ID(N'dbo.usp_MasterDocument_CRUD', N'P') AS ProcedureObjectId;
