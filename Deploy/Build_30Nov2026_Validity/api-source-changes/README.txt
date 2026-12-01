API source changes are based on origin/Dev_Rupendra commit e7ba904.
Apply tracked-changes.patch to that revision. Place LicenceValiditySettings.cs in
src/Gba.TradeLicense.Api/Services and LicenceValiditySettingsController.cs in
src/Gba.TradeLicense.Api/Controllers/Admin. Run the separate database migration
GBA_LicenceValidity_Settings.sql before using the validity setting.