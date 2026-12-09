-- Migration: Session_Timeout_Settings table
-- Allows admin to configure JWT session timeout from the UI

IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'Session_Timeout_Settings')
BEGIN
    CREATE TABLE dbo.Session_Timeout_Settings (
        SettingsId      INT        NOT NULL PRIMARY KEY DEFAULT 1,
        TimeoutMinutes  INT        NOT NULL DEFAULT 120,
        ModifiedOn      DATETIME2  NOT NULL DEFAULT SYSUTCDATETIME(),
        ModifiedBy      INT        NULL,
        CONSTRAINT CK_SessionTimeout_Range CHECK (TimeoutMinutes BETWEEN 15 AND 1440)
    );

    INSERT INTO dbo.Session_Timeout_Settings (SettingsId, TimeoutMinutes)
    VALUES (1, 120);
END
GO
