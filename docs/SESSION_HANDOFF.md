# Maintenance and Release Handoff

Updated: December 1, 2026  
Source baseline: `865cefa4b588dec497ba09362f9882aa13e7e975`  
Published release: [`v1.0.0-rc.1`](https://github.com/ImNatHarvey/LiteraHub/releases/tag/v1.0.0-rc.1) · Schema V28.

## Current checkpoint
F9.3.3 documentation delivered. RC1 release is public; latest confirmed automated count is 162/162. V28 remains the schema baseline. Live recovery was reported successful. Factory reset was requested, but record its successful outcome before closing the recovery milestone.

## Next action
Review documentation, commit and push. Then complete F9.3.4: check current repository head, reconcile installer paths, set stable version metadata, rebuild/publish, run regression, test fresh installation and upgrades, generate hashes and publish v1.0.0. No new business features, migrations or redesigns are approved.

## Preserve
Same operational database name LiteraHub; owner-only maintenance; exact-copy inventory; session and role checks; student isolation; audit history; nine themes and shared UI controls. Do not alter applied migrations or silently erase records. Backup before destructive operations.

## Delivery and testing
Use exact source paths and complete replacement files for substantial changes; precise snippets for small fixes. Documentation ZIP is acceptable. Use developer-reported results accurately; distinguish source inspection from Windows/SQL execution. Commit source, not compiled release assets or private data. Update current documentation when stable publication is verified.
