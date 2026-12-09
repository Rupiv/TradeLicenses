-- ============================================================
-- FIX: Generate application numbers for applications that
-- were submitted via reconciliation but got NULL applicationNumber.
-- Run this on the PRODUCTION database (TradeLicence_New_V1)
-- ============================================================

-- Step 0: Check if the sequence table exists, create if not
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'Licence_ApplicationNumber_Sequence')
BEGIN
    CREATE TABLE Licence_ApplicationNumber_Sequence (
        ID INT IDENTITY(1,1) PRIMARY KEY,
        CurrentValue BIGINT NOT NULL
    );
    -- Start from a safe number (check the highest existing app number first)
    DECLARE @MaxSeq BIGINT;
    SELECT @MaxSeq = ISNULL(MAX(
        TRY_CAST(SUBSTRING(applicationNumber, 8, LEN(applicationNumber)) AS BIGINT)
    ), 0)
    FROM Licence_Application
    WHERE applicationNumber LIKE 'N______%';

    INSERT INTO Licence_ApplicationNumber_Sequence (CurrentValue) VALUES (@MaxSeq + 1);
    PRINT 'Created Licence_ApplicationNumber_Sequence with start value: ' + CAST(@MaxSeq + 1 AS VARCHAR);
END

-- Step 1: Show applications with missing application numbers (submitted recently)
SELECT
    la.licenceApplicationID,
    la.applicationNumber,
    la.applicationSubmitDate,
    la.tradeLicenceID,
    lm.applicantName,
    lm.tradeName
FROM Licence_Application la
LEFT JOIN Licence_Master lm ON la.tradeLicenceID = lm.tradeLicenceID
WHERE (la.applicationNumber IS NULL OR la.applicationNumber = '' OR la.applicationNumber = '-')
  AND la.applicationSubmitDate > '2026-12-01'
ORDER BY la.applicationSubmitDate DESC;

-- Step 2: Fix each one — generate application number and acknowledgement
DECLARE @AppId BIGINT;
DECLARE @TradeLicId BIGINT;
DECLARE @Seq BIGINT;
DECLARE @AppNumber VARCHAR(75);
DECLARE @SeqTable TABLE (Seq BIGINT);

DECLARE fix_cursor CURSOR LOCAL FAST_FORWARD FOR
    SELECT licenceApplicationID, tradeLicenceID
    FROM Licence_Application
    WHERE (applicationNumber IS NULL OR applicationNumber = '' OR applicationNumber = '-')
      AND applicationSubmitDate > '2026-12-01';

OPEN fix_cursor;
FETCH NEXT FROM fix_cursor INTO @AppId, @TradeLicId;

WHILE @@FETCH_STATUS = 0
BEGIN
    -- Generate next sequence number
    DELETE FROM @SeqTable;
    UPDATE dbo.Licence_ApplicationNumber_Sequence
    SET CurrentValue = CurrentValue + 1
    OUTPUT INSERTED.CurrentValue INTO @SeqTable;

    SELECT TOP 1 @Seq = Seq FROM @SeqTable;

    SET @AppNumber = 'N' + FORMAT(GETDATE(), 'yyMMdd') + CAST(@Seq AS VARCHAR);

    -- Update the application number
    UPDATE Licence_Application
    SET applicationNumber = @AppNumber
    WHERE licenceApplicationID = @AppId;

    -- Generate acknowledgement
    EXEC dbo.GENERATE_ACKNOWLEDGE_FOR_ONLINE_APPLCATION @AppNumber;

    PRINT 'Fixed: appID=' + CAST(@AppId AS VARCHAR) + ' -> ' + @AppNumber;

    FETCH NEXT FROM fix_cursor INTO @AppId, @TradeLicId;
END

CLOSE fix_cursor;
DEALLOCATE fix_cursor;

-- Step 3: Verify the fix
SELECT
    la.licenceApplicationID,
    la.applicationNumber,
    la.applicationSubmitDate,
    lm.applicantName,
    lm.tradeName
FROM Licence_Application la
LEFT JOIN Licence_Master lm ON la.tradeLicenceID = lm.tradeLicenceID
WHERE la.applicationSubmitDate > '2026-12-01'
ORDER BY la.applicationSubmitDate DESC;
