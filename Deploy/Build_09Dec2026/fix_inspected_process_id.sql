/* =====================================================================
   FIX: Insert LicenceProcessID 7 (Inspected) into Master_LicenceProcess
   This row is required for Health Supervisor to submit inspection actions.
   Run on production database: TradeLicence_New_V1
   ===================================================================== */

-- Check current state
SELECT * FROM Master_LicenceProcess ORDER BY licenceProcessID;

-- Insert or activate process ID 7
IF NOT EXISTS (SELECT 1 FROM Master_LicenceProcess WHERE licenceProcessID = 7)
BEGIN
    SET IDENTITY_INSERT Master_LicenceProcess ON;
    INSERT INTO Master_LicenceProcess (licenceProcessID, licenceProcessName, isActive)
    VALUES (7, 'Inspected', 'Y');
    SET IDENTITY_INSERT Master_LicenceProcess OFF;
    PRINT 'Inserted LicenceProcessID 7 (Inspected)';
END
ELSE
BEGIN
    UPDATE Master_LicenceProcess SET isActive = 'Y' WHERE licenceProcessID = 7;
    PRINT 'Activated LicenceProcessID 7';
END
GO

-- Verify
SELECT * FROM Master_LicenceProcess ORDER BY licenceProcessID;
