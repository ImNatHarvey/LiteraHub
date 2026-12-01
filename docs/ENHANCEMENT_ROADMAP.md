# Final Roadmap and Release Checklist

Updated: December 1, 2026  
Source baseline: `5022b9f5036d30733b663418946d4e467ed73677`  
Published release: [`v1.0.0`](https://github.com/ImNatHarvey/LiteraHub/releases/tag/v1.0.0) · Schema V28.

## Accepted scope
- [x] Catalog, student records, authentication and reusable UI foundations
- [x] Staff and student circulation, exact-copy inventory, reservations, renewals and fines
- [x] Reports, activity log, notifications and profile settings
- [x] Security and owner-only database management
- [x] UI consolidation and reliability corrections
- [x] RC1 Windows installer and portable GitHub release
- [x] Developer-reported final regression and live restoration

## Completed release gates (developer-reported acceptance and verified publication)
- [x] Record explicit factory-reset and fresh initialization acceptance (same LiteraHub database, V28, new owner, defaults).
- [x] Review and commit F9.3.3 documentation.
- [x] Reconcile manual installer paths for reproducible builds without changing AppId or upgrade behavior.
- [x] Set application and installer version to 1.0.0; update documentation release links/status at actual publication.
- [x] Clean Release build and SQL regression; publish self-contained win-x64 folder.
- [x] Compile branded installer, package portable ZIP, generate SHA256 checksums.
- [x] Test new installation, RC1 upgrade, extracted ZIP and fresh SQL Express machine without SSMS; confirm configuration preservation and no private data.
- [x] Commit/push, tag v1.0.0 at matching source, upload verified assets and publish stable release.

## Post-release maintenance
Defer accepted minor date-search format and gender substring issues; monitor actual defects. Institutional policies, untrusted remote deployment, code signing and unattended backup scheduling are separate future scope, not prerequisites invented for academic completion.
