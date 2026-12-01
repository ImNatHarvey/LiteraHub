# Development Progress and Acceptance Evidence

Updated: December 1, 2026  
Source baseline: `865cefa4b588dec497ba09362f9882aa13e7e975`  
Published release: [`v1.0.0-rc.1`](https://github.com/ImNatHarvey/LiteraHub/releases/tag/v1.0.0-rc.1) · Schema V28.

| Phase | State |
| --- | --- |
| F1–F6 | Catalog, shared UI, authentication, roles, student addresses completed |
| F7 | Student accounts, circulation, exact copies, student portal and policy enhancements completed |
| F8 | Dashboards, reports, activity, notifications and profile enhancements completed |
| F9.1–F9.2 | Security and owner-only database maintenance completed |
| F9.2.1–F9.2.2 | UI consolidation and reliability/security corrections accepted |
| F9.2.3 | Self-contained publishing, branded installer and portable release published |
| F9.3.1 | Final Release regression accepted; minor search issues deferred by developer |
| F9.3.2 | Backup, verification, isolated test restore and live restore reported passed; factory-reset result not explicitly recorded |
| F9.3.3 | Documentation update delivered for review/commit |
| F9.3.4 | Stable metadata, reproducible installer path, packaging and V1.0 publication pending |

## Evidence
- Release test screenshot, December 1: 162 total, 162 succeeded, 0 failed, 0 skipped, 82.1 seconds (build 87.7 seconds). SQL test server environment variable was set to `.\SQLEXPRESS`.
- Developer reported standalone checks and final system regression passed.
- GitHub RC1 tag verified published, pre-release true, three assets uploaded: installer, portable ZIP and SHA256SUMS.txt. Binary contents and checksum matches not independently inspected.
- Developer reported non-destructive recovery checks passed. Database screenshot showed V28/V28 and automatic backup enabled.
- Developer reported live restoration passed and the test category disappeared after restoring the earlier backup.
- Developer chose to reset the database and proceed; successful factory-reset/first-run details have not been separately confirmed. Record actual outcome before stable release.

No independent Windows compilation, SQL execution, full DPI/theme matrix or CI run is claimed by this documentation. Preserve the historical record in Git.
