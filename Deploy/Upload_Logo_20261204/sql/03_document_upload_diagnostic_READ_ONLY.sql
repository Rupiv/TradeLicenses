/* Read-only diagnostics for Other Supporting Document upload failures.
   Run the whole script in the target database; share results without customer data. */
SET NOCOUNT ON;
SELECT DB_NAME() AS DatabaseName,
       OBJECT_ID(N'dbo.Master_Document', N'U') AS MasterDocumentTableId,
       OBJECT_ID(N'dbo.Licence_Application_Document', N'U') AS ApplicationDocumentTableId,
       COL_LENGTH(N'dbo.Licence_Application_Document', N'DocumentDescription') AS DescriptionColumnLength,
       COLUMNPROPERTY(OBJECT_ID(N'dbo.Master_Document'), N'DocumentID', 'IsIdentity') AS DocumentIdIsIdentity;

SELECT DocumentID, DocumentName FROM dbo.Master_Document WHERE DocumentID IN (10, 11);

SELECT fk.name AS ForeignKeyName, fk.is_disabled, fk.is_not_trusted,
       COL_NAME(fkc.parent_object_id, fkc.parent_column_id) AS DocumentColumn,
       OBJECT_SCHEMA_NAME(fkc.referenced_object_id) AS ReferencedSchema,
       OBJECT_NAME(fkc.referenced_object_id) AS ReferencedTable,
       COL_NAME(fkc.referenced_object_id, fkc.referenced_column_id) AS ReferencedColumn
FROM sys.foreign_keys fk
JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
WHERE fk.parent_object_id = OBJECT_ID(N'dbo.Licence_Application_Document')
  AND COL_NAME(fkc.parent_object_id, fkc.parent_column_id) = N'DocumentID';
