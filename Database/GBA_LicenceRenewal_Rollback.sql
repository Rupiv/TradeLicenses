/* Rollback for GBA_LicenceRenewal_Migration.sql.
   After dropping the table the API answers renewal requests with "Online renewal is not enabled
   yet". Renewal drafts / applications already created stay as ordinary applications (their
   link to the renewed licence is lost). Back up the table first if its rows are needed. */
IF OBJECT_ID('dbo.Licence_Renewal', 'U') IS NOT NULL
    DROP TABLE dbo.Licence_Renewal;
GO
