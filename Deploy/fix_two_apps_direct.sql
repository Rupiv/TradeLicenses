-- ============================================================
-- DIRECT FIX: Generate application numbers for the two apps
-- Run on PRODUCTION database
-- ============================================================

-- Step 1: Check sequence table and ensure it has a row
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'Licence_ApplicationNumber_Sequence')
BEGIN
    CREATE TABLE Licence_ApplicationNumber_Sequence (
        ID INT IDENTITY(1,1) PRIMARY KEY,
        CurrentValue BIGINT NOT NULL
    );
    PRINT 'Created Licence_ApplicationNumber_Sequence table';
END

IF NOT EXISTS (SELECT 1 FROM Licence_ApplicationNumber_Sequence)
BEGIN
    DECLARE @MaxSeq BIGINT;
    SELECT @MaxSeq = ISNULL(MAX(
        TRY_CAST(SUBSTRING(applicationNumber, 8, LEN(applicationNumber)) AS BIGINT)
    ), 1000)
    FROM Licence_Application
    WHERE applicationNumber LIKE 'N______%' AND LEN(applicationNumber) > 7;

    INSERT INTO Licence_ApplicationNumber_Sequence (ID, CurrentValue) VALUES (1, @MaxSeq);
    PRINT 'Inserted seed row with CurrentValue = ' + CAST(@MaxSeq AS VARCHAR);
END

SELECT * FROM Licence_ApplicationNumber_Sequence;
GO

-- Step 2: Fix app 1125942 (Sijo George)
DECLARE @Seq1 BIGINT;
UPDATE Licence_ApplicationNumber_Sequence SET CurrentValue = CurrentValue + 1;
SELECT @Seq1 = CurrentValue FROM Licence_ApplicationNumber_Sequence;

DECLARE @AppNo1 VARCHAR(75) = 'N' + FORMAT(GETDATE(), 'yyMMdd') + CAST(@Seq1 AS VARCHAR);

UPDATE Licence_Application
SET applicationNumber = @AppNo1
WHERE licenceApplicationID = 1125942 AND (applicationNumber IS NULL OR applicationNumber = '');

EXEC dbo.GENERATE_ACKNOWLEDGE_FOR_ONLINE_APPLCATION @AppNo1;
PRINT 'Fixed 1125942 (Sijo George) -> ' + @AppNo1;
GO

-- Step 3: Fix app 1125943 (NIRDESH SAINI)
DECLARE @Seq2 BIGINT;
UPDATE Licence_ApplicationNumber_Sequence SET CurrentValue = CurrentValue + 1;
SELECT @Seq2 = CurrentValue FROM Licence_ApplicationNumber_Sequence;

DECLARE @AppNo2 VARCHAR(75) = 'N' + FORMAT(GETDATE(), 'yyMMdd') + CAST(@Seq2 AS VARCHAR);

UPDATE Licence_Application
SET applicationNumber = @AppNo2
WHERE licenceApplicationID = 1125943 AND (applicationNumber IS NULL OR applicationNumber = '');

EXEC dbo.GENERATE_ACKNOWLEDGE_FOR_ONLINE_APPLCATION @AppNo2;
PRINT 'Fixed 1125943 (NIRDESH SAINI) -> ' + @AppNo2;
GO

-- Step 4: Verify
SELECT licenceApplicationID, applicationNumber, applicationSubmitDate, tradeLicenceID
FROM Licence_Application
WHERE licenceApplicationID IN (1125942, 1125943);
