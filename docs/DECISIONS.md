# Architecture and Decisions

Updated: December 1, 2026  
Source baseline: `865cefa4b588dec497ba09362f9882aa13e7e975`  
Published release: [`v1.0.0-rc.1`](https://github.com/ImNatHarvey/LiteraHub/releases/tag/v1.0.0-rc.1) · Schema V28.

## Architecture
Core defines contracts/models and policies; Data implements Dapper repositories, SQL migrations and bootstrap; Services implements business logic and validation; WinForms presents staff/student workflows; Tests covers unit and SQL integration behavior. Program.cs composes dependencies.

## Security
- Separate staff and student identities and own-data access. System Owner is a protected identity, not an ordinary assignable role.
- Role permissions, delegation safeguards, password/recovery protections, session checks and repository authorization are retained. Hiding navigation is not a substitute for backend authorization.
- Archive is the default; deletion must respect dependencies and historical integrity.
- Treat direct SQL access as a separate trust boundary; trusted workstations only without an additional service boundary.

## Inventory and circulation
Physical copy records are authoritative for initialized stock. Title-level conditions are summaries, not independent bulk edits. Reserve and lend exact copies; preserve loan and return snapshots, transactional stock updates and audit history. Standard, conditional and blocked eligibility remain distinct. Unsafe or unassessed copies cannot be treated as ordinary available stock.

## UI standards
Use existing shared themed controls, headers, action footers, pagination, filter/sort/search feedback, empty states, validation and semantic actions. Preserve nine themes, 1280×720 and actual maximized window sizes, independent sidebar collapse and reasonable DPI scaling. Avoid native-white artifacts, clipped content and unnecessary horizontal scrolling. Prefer small shared fixes over duplicated local components.

## Database and distribution
V1–V28 migrations are immutable after application. Use the same operational database name LiteraHub. Destructive maintenance requires owner confirmation and a verified backup; test restoration is isolated. Auto backup operates during owner sessions. Keep SQL backups and external images protected separately.

Use self-contained win-x64 folder publishing, no trimming or single-file bundling, branded executable and per-user Inno Setup installer. Keep appsettings.json on upgrades/uninstall, do not package private data, and attach binaries to GitHub Releases rather than Git source history. RC1 is unsigned; stable packaging remains pending.

## Maintenance contract
Inspect current source before changing it. Preserve accepted behavior, use versioned migrations only when necessary, test affected workflows and full regression for cross-cutting changes. Report actual verification and never silently reset live data.
