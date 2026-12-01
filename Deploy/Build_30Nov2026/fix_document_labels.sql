-- Fix: JOIN Master_Document in GET action so documentName label is returned to the frontend
ALTER PROCEDURE [dbo].[usp_LicenceApplication_Document_CRUD]
(
    @Action                  VARCHAR(30),
    @ApplicationDocumentID   INT          = NULL,
    @LicenceApplicationID    BIGINT       = NULL,
    @DocumentID              INT          = NULL,
    @FileName                VARCHAR(500) = NULL,
    @FilePath                VARCHAR(1000)= NULL,
    @FileExtension           VARCHAR(10)  = NULL,
    @FileSizeKB              INT          = NULL,
    @EntryLoginID            INT          = NULL,
    @DocumentDescription     VARCHAR(200) = NULL
)
AS
BEGIN
    SET NOCOUNT ON;

    IF @Action = 'INSERT'
    BEGIN
        INSERT INTO Licence_Application_Document
        (LicenceApplicationID, DocumentID, FileName, FilePath, FileExtension, FileSizeKB, EntryLoginID, EntryDate, IsActive, DocumentDescription)
        VALUES
        (@LicenceApplicationID, @DocumentID, @FileName, @FilePath, @FileExtension, @FileSizeKB, @EntryLoginID, GETDATE(), 1, @DocumentDescription);

        SELECT SCOPE_IDENTITY() AS ApplicationDocumentID;
        RETURN;
    END

    IF @Action = 'UPDATE'
    BEGIN
        UPDATE Licence_Application_Document
        SET FileName = @FileName,
            FilePath = @FilePath,
            FileExtension = @FileExtension,
            FileSizeKB = @FileSizeKB,
            EntryLoginID = @EntryLoginID,
            EntryDate = GETDATE(),
            DocumentDescription = ISNULL(@DocumentDescription, DocumentDescription)
        WHERE ApplicationDocumentID = @ApplicationDocumentID;

        SELECT @ApplicationDocumentID AS ApplicationDocumentID;
        RETURN;
    END

    IF @Action = 'GET'
    BEGIN
        SELECT LAD.*, MD.documentName
        FROM Licence_Application_Document LAD
        LEFT JOIN Master_Document MD ON MD.documentID = LAD.DocumentID
        WHERE LAD.LicenceApplicationID = @LicenceApplicationID
          AND LAD.IsActive = 1
        ORDER BY LAD.DocumentID, LAD.ApplicationDocumentID;
        RETURN;
    END

    IF @Action = 'DELETE'
    BEGIN
        UPDATE Licence_Application_Document
        SET IsActive = 0,
            EntryLoginID = @EntryLoginID,
            EntryDate = GETDATE()
        WHERE ApplicationDocumentID = @ApplicationDocumentID;

        SELECT 1 AS Deleted;
        RETURN;
    END
END
