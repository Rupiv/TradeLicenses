STAGING CANDIDATE - NOT VERIFIED FOR PRODUCTION

Contains current frontend with GBA branding and API with a possible supporting-document upload fix. The exact cause of the reported 500 has not been confirmed by server logs. The API publish contains all current working-tree changes; review the release diff.

00 report definitions: read-only export. The report procedures and report results were not available for verification. Not Renewed remains unavailable. Non-admin officer report access remains restricted.
01 document configuration recovery: replaces the failed prior migration; review the existing procedure definition and back up database and procedure first. It does not deactivate document ID 5. Run the entire script in TradeLicence_New_V1 only after staging review. If already applied successfully, check current state before running again.
02 application date range: replaces the entire admin search procedure; compare against the live definition and preserve production-only changes before running. Required before using date filtering.
03 document upload diagnostic: read-only. Document ID 11 and the description column were present in the supplied production screenshot.

Back up database, application files, configuration, and uploads. Review scripts and validate on staging before production. Preserve existing server appsettings, environment variables, IIS configuration, and Uploads folder; settings are excluded from this ZIP. Verify login, report totals, date boundaries, document management, upload/download, and payment initiation. Review existing supporting-document records before retrying a failed upload to avoid duplicates. No migrations or deployments have been performed.
