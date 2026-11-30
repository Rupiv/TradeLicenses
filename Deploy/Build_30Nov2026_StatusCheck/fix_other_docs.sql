/*
  FIX: "Other Supporting Documents" (DocumentID=11) cannot be saved

  ROOT CAUSE: Master_Document table has only documentIDs 1-10.
  Licence_Application_Document has FK_AppDoc_Doc -> Master_Document(documentID),
  so INSERT with DocumentID=11 fails with a foreign key violation.
  The frontend silently swallows this error.

  FIX: Add the missing master data row.
*/

INSERT INTO Master_Document (documentID, documentName)
VALUES (11, 'Other Supporting Document');
