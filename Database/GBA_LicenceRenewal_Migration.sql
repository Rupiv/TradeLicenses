/* =====================================================================================
   GBA - licence renewal link                          PREPARED, NOT RUN. Needs approval.

   Renewal reuses the New Application pipeline end to end (draft -> fee -> Easebuzz payment ->
   FINAL_SUBMIT -> normal officer queues -> approval -> certificate). The only thing that pipeline
   cannot record is WHICH approved licence a renewal draft renews. This table records it.

   Change (additive only):
     dbo.Licence_Renewal - one row per renewal started from the trader portal
       sourceLicenceApplicationID  the approved Licence_Application being renewed
       draftLicenceApplicationID   the renewal's Licence_Application_Temp (draft) id
       sourceValidUpto / renewalFrom / noOfYears / sourcePowerHP / sourceGeneratorHP
                                   fixed when the renewal starts (HP = the licence's recorded
                                   load; a renewal may declare more, never less); the API recomputes the fee
                                   (per-year payable x noOfYears) and forces the draft's period
                                   and years from these values, never from the browser.
     Written by LicenceRenewalController.Start; read by the renewal list, payment initiation and
     draft updates. Status is NOT stored here: it is derived from the draft, its gateway payment
     and the submitted application (LicenceRenewalRules.Stage).

   No existing table, procedure or row is changed. No backfill (renewal did not exist before).

   Order: deploy-safe in either order. Without the table the API answers renewal requests with
   "Online renewal is not enabled yet" and every other feature is unaffected.
   Rollback: GBA_LicenceRenewal_Rollback.sql. Run on STAGING first.
   ===================================================================================== */
SET XACT_ABORT ON;
GO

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
END;
GO

/* Check */
SELECT COUNT(1) AS licence_renewal_rows FROM dbo.Licence_Renewal;
GO
