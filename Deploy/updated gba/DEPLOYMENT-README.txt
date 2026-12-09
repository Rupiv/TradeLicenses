GBA deployment candidate - 8 December 2026

This package contains the current workspace builds. Validate in a staging environment before production. Builds alone do not establish production readiness.

Deploy frontend and API together. Preserve the existing server's appsettings files, IIS web.config, uploaded documents, and other environment-specific configuration; these are not supplied as replacement settings. Back up the database and application before changes. Never run every SQL file automatically.

Database scripts: review each against the target database and existing procedure definitions before applying. GBA_PowerHP_Migration.sql addresses the previously reported missing HP table. Portal_RequestAudit.sql creates request-audit storage. GBA_AdminSearch_DateRange.sql replaces a stored procedure; compare it with the live definition first. fix_document_configuration_recovery.sql also replaces a stored procedure and is only applicable if its changes are needed; inspect its database-name guard and existing procedure first. The remaining scripts are read-only diagnostics. Do not use the earlier failed document configuration script.

Verify on staging: restore and delete drafts (including linked records and payment attempts), upload documents and errors for files over 2 MB, save horsepower and check the fee and payment amount, payment flow, report access and date filters, and audit access and download. Exercise concurrent deletion/payment attempts. Existing data and live database state can affect results.

Audit records request-level activity, not guaranteed complete field-level history or direct database changes; audit persistence is best effort, and existing historical activity is not reconstructed. Define retention and access controls before use. Review report procedures against the production definitions; production integration and reporting coverage have not been verified by this package.
