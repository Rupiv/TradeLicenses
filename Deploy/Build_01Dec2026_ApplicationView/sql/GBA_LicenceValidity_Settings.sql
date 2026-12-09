-- Install once in the application database. Existing settings are preserved on rerun.
IF OBJECT_ID(N'dbo.Licence_Validity_Settings', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Licence_Validity_Settings (
        SettingsId tinyint NOT NULL CONSTRAINT PK_Licence_Validity_Settings PRIMARY KEY,
        ValidityYears int NOT NULL CONSTRAINT CK_Licence_Validity_Years CHECK (ValidityYears BETWEEN 1 AND 99),
        ModifiedOn datetime2 NOT NULL CONSTRAINT DF_Licence_Validity_Modified DEFAULT SYSUTCDATETIME(),
        ModifiedBy bigint NULL,
        CONSTRAINT CK_Licence_Validity_Singleton CHECK (SettingsId = 1)
    );
END;
IF NOT EXISTS (SELECT 1 FROM dbo.Licence_Validity_Settings WHERE SettingsId = 1)
    INSERT dbo.Licence_Validity_Settings (SettingsId, ValidityYears) VALUES (1, 1);