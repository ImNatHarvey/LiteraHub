# Database Schema and Inventory Rules

Updated: December 1, 2026  
Source baseline: `865cefa4b588dec497ba09362f9882aa13e7e975`  
Published release: [`v1.0.0-rc.1`](https://github.com/ImNatHarvey/LiteraHub/releases/tag/v1.0.0-rc.1) · Schema V28.

## Baseline
`LiteraHub.Data/Bootstrap/Migrations.cs` is authoritative. Default instance `.\SQLEXPRESS`, database `LiteraHub`, Windows integrated authentication. No schema change is proposed for documentation or stable packaging.

| Tables | Responsibility |
| --- | --- |
| Roles, RolePermissions, Users | Identity, role grants, credentials and session version |
| SystemOwnerAnchor, OwnerAuthorizationState, OwnerAuthorizationAudit, RecoveryAudit | Protected owner and recovery/authorization history |
| Students, StudentRegistrations, StudentRegistrationThrottle | Borrower records, PSGC addresses and registration lifecycle |
| Authors, Categories, Books, BookStatuses | Catalog metadata and condition definitions |
| BookAuthors, BookCategories | Many-to-many catalog membership |
| BookCopies, BookCopyHistory | Physical stock, eligibility, revisions and history |
| BorrowReturns, BookRequests, LoanRenewals | Loan, reservation and renewal lifecycle |
| FineAssessments, FineLedgerEntries | Fine assessments and payment/waiver records |
| StudentNotifications, StaffNotifications | Per-recipient notifications and read state |
| ActivityAudit, Settings | Audit events and library policies |

## Migration history
| Version | Purpose |
| --- | --- |
| 1–4 | Core schema, seeds, condition rename and multi-category membership |
| 5–10 | Role permissions, recovery, staff names, owner identity and authorization |
| 11–13 | PSGC addresses, sign-in throttling and activity audit |
| 14–16 | Student registrations, isolated permissions, session versions and archive-linked account state |
| 17–21 | Loan lifecycle, reservations, renewals, fines and student reminders |
| 22–23 | Conservative conditions and physical-copy inventory/history |
| 24 | Library configuration permission keys (runtime owner restriction remains authoritative) |
| 25 | Overdue borrowing restriction setting |
| 26 | Separate request and renewal permissions |
| 27 | Separate copy and student-account permissions |
| 28 | Persistent staff notification episodes |

V28 StaffNotifications stores NotificationId (bigint identity), UserId, Kind, EntityId, CreatedAt, ReadAt and ResolvedAt. A filtered unique index prevents duplicate unresolved episodes for a recipient/kind/entity. Kinds: low-stock, overdue, due-today, pending-requests, pending-renewals.

## Physical-copy rules
BookCopies links to Books and condition definitions. CopyId is rendered as CPY-{CopyId:D8}; revision is used for concurrency. States: Available, Borrowed, Reserved, Unavailable, Maintenance, Retired. Eligibility: Standard, Conditional, Blocked. Retired copies are excluded from physical totals. Active loan and ready reservation copy links are unique. Legacy closed loans can lack exact copy IDs. Mixed and Unassessed are derived title summaries; inventory aggregates must be synchronized transactionally.

Pending requests do not consume stock; ready requests reserve an exact standard copy. Pickup converts the commitment into a loan. Cancellation/expiry releases the commitment. Preserve return condition and defect snapshots and history.

## Maintenance
Backup and restore use SQL Server facilities. Verify Backup checks backup readability/structure, not a substitute for actual restoration. Test Restore uses an isolated temporary database. Live restore replaces the operational database state; factory reset deletes it and requires first-time initialization on reopening. Keep external backups/images separately. Never modify applied migrations; next schema change, if needed, is V29.
