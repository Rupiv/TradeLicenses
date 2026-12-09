IF OBJECT_ID(N'dbo.Portal_RequestAudit', N'U') IS NULL
BEGIN
  CREATE TABLE dbo.Portal_RequestAudit (
    AuditId bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
    OccurredUtc datetime2(3) NOT NULL,
    ActorLoginId bigint NULL,
    ActorRole nvarchar(100) NULL,
    HttpMethod varchar(12) NOT NULL,
    RoutePattern nvarchar(400) NOT NULL,
    RecordId bigint NULL,
    StatusCode int NOT NULL,
    CorrelationId varchar(100) NOT NULL,
    DurationMs bigint NOT NULL
  );
  CREATE INDEX IX_Portal_RequestAudit_OccurredUtc ON dbo.Portal_RequestAudit(OccurredUtc DESC, AuditId DESC);
END;
