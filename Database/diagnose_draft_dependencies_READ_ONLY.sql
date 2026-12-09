/* Read only: foreign keys referencing the draft application table. */
SET NOCOUNT ON;
SELECT fk.name AS ForeignKeyName, OBJECT_SCHEMA_NAME(fkc.parent_object_id) AS ChildSchema,
       OBJECT_NAME(fkc.parent_object_id) AS ChildTable,
       COL_NAME(fkc.parent_object_id, fkc.parent_column_id) AS ChildColumn,
       COL_NAME(fkc.referenced_object_id, fkc.referenced_column_id) AS DraftColumn,
       fk.delete_referential_action_desc, fk.is_disabled
FROM sys.foreign_keys fk JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id=fk.object_id
WHERE fkc.referenced_object_id=OBJECT_ID(N'dbo.Licence_Application_Temp')
ORDER BY ChildSchema, ChildTable, ForeignKeyName;
