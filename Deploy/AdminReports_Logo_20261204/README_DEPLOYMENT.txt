STAGING CANDIDATE - NOT VERIFIED FOR PRODUCTION

The frontend is built for /gba/ and includes the updated landing-page logo. The API is published from the current working tree, including other existing local changes. Review the full release diff before deployment.

SQL scripts:
00_report_definitions_READ_ONLY.sql exports the existing report and application procedure definitions for review. Run first with read-only database permissions.
01_document_configuration_REVIEW.sql is the existing document configuration migration. It deactivates document ID 5 and drops/recreates a stored procedure across batches. Review and adapt to the target database and test on staging; do not run blindly or rerun after configuration is in use.
02_application_date_range_REVIEW.sql replaces the entire admin search procedure. Compare against the live definition and preserve any production-only changes. The date filter requires the reviewed migration.

Before deployment back up the database, current application files, server settings, secrets, and uploaded documents. Apply reviewed scripts to staging and verify report results, role restrictions, date range, document settings, upload/download and exports. Preserve server appsettings, environment variables, IIS configuration and Uploads directory when deploying.

Report procedure definitions and production data were unavailable: Control Sheet, Ward-wise and Revenue reports have not been verified. Not Renewed is unavailable and hidden. Non-admin officer report access remains restricted. Required documents are checked in the application form, not independently enforced at API submission. No migration or deployment has been performed.
