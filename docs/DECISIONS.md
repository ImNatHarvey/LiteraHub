# LiteraHub — Architecture and Decisions Log

**Updated:** 2026-11-29

**Verified GitHub master:** `692ce43b28d355306459244486c5ffffd2787aa6` — `feat: complete staff circulation management UI and refine navigation controls` (branch head checked at handoff). **Local acceptance:** V23; 122/122 tests passed, zero failed/skipped, including SQL integration tests, before the final staff UI refinements. User accepted subsequent UI fixes and pushed. F7.1–F7.3 accepted within delivered scope; full student–staff end-to-end circulation testing remains pending. No independent Windows build, SQL execution or current CI success claimed. **Next: F7.4 — Complete Student Portal.**

## Foundation and boundaries

- C#/.NET 10 WinForms, SQL Server Express, Dapper; four-project Core / Data / Services / WinForms architecture.
- Core owns interfaces/models/security contracts; Services owns business rules and permissions; Data owns SQL/migrations; WinForms owns presentation; `Program.cs` composes dependencies manually.
- Staff accounts remain distinct from student identities. Desktop Student Portal is now approved product scope (not mandatory academic scope).
- Soft archive is the default; hard-delete requires permission, dependency safeguards, and database referential integrity.
- Developer-approved desktop targets are **1280×720 and maximized actual display size**, with sidebar expanded/collapsed independently. Portrait 390×844 is retired from acceptance testing.
- Nine existing theme presets remain supported; no unexpected horizontal scrollbars, native-white artifacts, inaccessible focus, or clipped dialogs.

## Refactor status

- Reuse `DetailsPageHeader`, `DetailsActionFooter`, `AssociatedBooksGallery`, `LoadingHost` (where adopted), `CatalogEmptyState`, `CatalogActionFeedback`, and `CatalogValidationController` rather than duplicating UI.
- The refactor strategy is **composition**, not mandatory inheritance from one generic catalog page base. Remaining localized duplication is acceptable until a specific feature justifies extraction.
- All four catalog workflows and hybrid validations were developer-reported passed and pushed through commit `852b6a77` on 2026-11-25.

## Authentication and security — accepted F5

- F5.0–F5.2: theme-adaptive split-screen login, three local carousel slides, validation, password visibility, and borderless themed window controls.
- F5.3: staff CRUD, temporary passwords, personal names and Full Name search.
- F5.3.5: granular RBAC, custom roles, permission-based navigation and transactional delegation checks.
- F5.4: Profile & Settings, self-service name/username/password changes, recovery passkey management, nine-card theme picker, Go to Profile from own User Details.
- F5.4.1: shared `ThemedDialogChrome`, 1px outline, flush-left accent stripe, draggable dialogs and themed notification feedback.
- F5.5: offline recovery with hashed single-use 16-character alphanumeric passkeys, five failed attempts/15-minute lockout, issuance and regeneration audits, animated Forgot Password panel swap; mandatory password change stays in right login panel, confirmed sign-out returns to login.
- F5.6: immutable protected System Owner identity for the bootstrap administrator; staff management cannot modify owner account; personal changes remain in Profile.
- F5.6.1: equivalent-authority account changes require operation-specific owner authorization, existing RBAC permission and transactional checks; five failed attempts/15-minute persistent lockout, audit records, role escalation restrictions. Higher/incomparable permissions are blocked for non-owner actors. User-reported tests passed.

The owner is an account identity, not an assignable role. The underlying Admin role remains. Own-account management routes through Profile. Owner approval does not confer missing permissions; approval is tied to a specific operation. The owner personally enters the password without disclosing it; separate owner sign-in is the stronger alternative. Audit records contain no plaintext credentials. Database safeguards do not defend against privileged SQL Server operators.

Use shared composition, theme-aware dialogs, and no native white caption bars. The compact shell is 1280×720; maximize fills the available display rather than forcing fixed 1920×1080. Preserve all nine themes.

## F5.7–F5.8 — Responsive cards (completed)

- F5.7: reusable `ThemedSectionCard`, `ResponsiveSectionLayout`, `ResponsiveDetailsPair`; responsive Book, Student, Author, Category, User and Role details; expandable galleries; three-column Profile & Settings; avatar hover-to-edit. Outer card borders align with actions.
- F5.8: reusable `ModuleSummaryCard` and `ModuleSummaryCardStrip` for Books, Authors, Categories, Students, Users and Roles. Metrics use loaded records, meaningful cards integrate with existing filters, and shared `CatalogToolbarExtras` restores toolbar height and spacing. Circulation metrics deferred until actual loans exist.
- Compact 1280×720 and maximized actual display size; independent sidebar state; nine themes. Existing CRUD, permissions and database retained.

## F6 — PSGC offline address integration (completed)

- PSA 2026-Q3 dataset embedded in Services under `LiteraHub.PSGC.Data`: 18 regions, 82 provinces, 1,642 cities/municipalities, 14 Manila districts and 42,010 barangays. See `LiteraHub.Services/Resources/PSGC/SOURCE.md` for attribution and conversion details.
- Searchable cascading Region → Province (where applicable) → City/Municipality → Barangay; independent cities, NCR and province-free localities supported. ZIP remains manual.
- V11 adds nullable structured address codes and names; legacy addresses are preserved until deliberately converted. Final UI removes ordinary address preview and legacy captions while preserving conversion and error handling.
- Converter is tracked at `tools/psgc/convert_psgc.py`; solution reference is repository-relative.

## F7.0 — Accepted engineering and security baseline

- F7.0.1: `LiteraHub.Tests` xUnit project, Windows GitHub Actions workflow and portable solution references. Initial 13 tests passed locally. CI definition exists; successful CI run on current commit is not independently established. SQL integration tests remain outstanding.
- F7.0.2: secure random initial administrator credential shown through authorized provisioning, no hardcoded universal password; preserve existing credentials. BCrypt input policy uses UTF-8 byte length, not character count. Pending mandatory password change cannot establish an ordinary session before completion.
- F7.0.2.1: five ordinary failed login attempts trigger a 3-minute persistent lockout; recovery and Owner authorization remain five failures/15 minutes. Exact remaining lockout countdown only disclosed when correct credentials are supplied for an eligible locked account. Recovery passkeys are hashed, single-use; successful recovery/unlock clears ordinary login lockout. Existing recovery is staff-only until F7.1 extends it safely.
- V12 adds `Users.LoginFailures` and `LoginLockedUntil` with consistent-state constraint.
- F7.0.3: `AuditEvent` and `AuditWriter` record successful catalog, staff, role and profile mutations in the same SQL transaction, and selected authentication events. Preserve RecoveryAudit and OwnerAuthorizationAudit. Credential verification is not proof of completed mandatory password change. Audit logs contain fixed event descriptions and no secrets.
- V13 adds `dbo.ActivityAudit`. No standalone audit reader/UI yet. Not all denied actions, sign-outs, direct SQL modifications or tamper-resistance are covered. No historical backfill invented.
- StudentRepository UPDATE now persists all six PSGC code/name fields. User verified Central Luzon/Bocaue/Turo codes after editing a legacy record. Legacy unconverted rows can remain NULL.
- Final local acceptance: 29/29 tests, V13 startup, authentication audit, student update and five category lifecycle audit events; deleted category history preserved. Latest pushed commit verified.

## F7.1 — Complete Student Account System (accepted)

- [x] Protected internal `Borrower` role, displayed as Student; isolated staff RBAC, one linked account per student and System Owner safeguards preserved.
- [x] Existing-student registration, staff verification, approval/rejection, direct provisioning, temporary password and recovery passkey; student chooses personal username and password on first sign-in; student ID remains independent.
- [x] Separate Student Shell, profile and recovery support; student archival disables linked account and invalidates sessions; restore only automatically re-enables accounts disabled by record archival (V16).
- [x] Student Accounts unified management UI, shared semantic footer/dialog styles and registration history.
- [x] V14–V16 applied and 71/71 tests passed locally including isolated lifecycle SQL test.
- [ ] Release regression: enrollment verification, throttling, registration concurrency, recovery, role/identity protections, stale sessions, cross-account isolation, nine themes and sidebar states; no secrets in audit. Preserve existing accepted behavior.

## F7.2 — Circulation backend (accepted within delivered scope)

- [x] V17: transactional issue/return, search/sort/pagination, derived loan status, audit, inventory safeguards, return metadata. Account optional for walk-in borrowing; returns allowed for archived records. 90 tests passed locally.
- [x] V18: book requests, reserved stock, approval/rejection, cancellation, pickup and expiry operations. 91 tests passed locally.
- [x] V19: renewal requests and history, FIFO eligible queue, walk-in bypass prevention. 92 tests passed locally.
- [x] V20: fine policy snapshots, decimal assessments, payment/waiver ledger, outstanding restrictions, scoped persistent notifications. Zero fine defaults until institution approves rates. 106 tests passed locally.
- [x] V21: deadline-specific reminders, authorized staff-session maintenance, expiration and configurable automatic FIFO allocation (off by default), catalog history protections. 107/107 tests passed locally including six SQL integration tests; previous transient database creation failures did not recur, root cause unknown.
- [ ] Carry forward limitations: expiry/reallocation separate transactions; maintenance only during authorized staff sessions, not when all instances are closed; visible maintenance status and broader concurrency/rollback coverage pending. Do not expose incomplete workflows as functional.
- [x] Superseded inventory decision: V21 stores title-level condition and aggregate stock; damaged returns leave stock unavailable without changing title condition. F7.3 V23 replaced that limitation with copy-level tracking; retain historical loan/return data and V1–V21 migrations.

## F7.3 — Staff circulation and physical inventory (accepted within delivered scope)

- [x] Borrow & Return list and summary cards; search/filter/sort/chips, status icons, chevrons, pagination, three-column issue/return/details, two-line student/book selectors with visible ISBN/availability and persistent checkmark.
- [x] V22 extended conditions Good/Fair/Poor/Unusable while retaining legacy Damaged; corrected single-copy return condition and calculated lendable availability. V23 supersedes aggregate-only logic.
- [x] V23 `BookCopies`, `BookCopyHistory`, permanent CPY IDs, revision checks, exact-copy links for new loans/ready reservations, issue/return defect snapshots and conditional acknowledgment. Legacy returned loans retain unknown IDs; provisional active commitments assigned distinctly, uncertain stock preserved. Physical total excludes retired copies; stock synchronization transactional. Mixed/Unassessed title summary, legacy reconciliation and safe stock guards.
- [x] Standard Good/Fair, Poor conditional only after assessment/defect disclosure, acknowledgment and enabled policy. `Blocked` displayed Not Borrowable. Damaged/Unusable/Unassessed withheld until valid reassessment; no automatic damage fines. ConditionalLendingEnabled=0 default. No automatic conditional reservations or conditional renewal approval.
- [x] Books → View Book → Manage Copies → Copy Details; add, inspect, maintenance, repair/reassess, retire, history, Copy ID clipboard; Verified replaces Provisional UI label. Physical tagging/reconciliation is still staff responsibility. Borrowed/reserved/retired cannot be edited through inspection. Condition drives allowed status options and automatic eligibility. Copy/Student ID buttons, compact student account details, consistent empty states and direct navigation.
- [x] Manage Circulation under Borrow & Return: Requests & Reservations (pending/ready queue, approve/reject/cancel/expire/pickup), Renewals, Fines (payments/waivers and ledger), existing permissions and repository validation. Waiting queue browsing uses chronological order, not a guaranteed calculated position. Header and tabs matched to accepted shared sizing. User accepted UI and pushed final commit.
- [x] Last full automated run: 122 passed, 0 failed/skipped at V23, before UI-only changes; later UI accepted by user. No new migrations after V23. Fresh demo database reset/seed was explicitly requested earlier; do not reset again for F7.4.
- [ ] Student-to-staff end-to-end tests of requests, pickup, renewals, cancellation/expiry, fines and notices deferred to F7.4; do not claim all staff actions were exercised against real records yet. Final mandatory search/report, concurrency, all-theme and release regression still pending. Physical label printing/barcode hardware optional. Older SQL test classes may retain isolated databases; consolidate cleanup later.

## F7.4 — Complete Student Portal (NEXT; approved)

Deliver a usable student self-service portal using existing V23 backend and student session guards. Inspect current repository APIs, not assumptions from historical docs. Do not create new staff modules or duplicate services. Prefer one coherent delivery; if required, at most three substantial deliveries (prerequisites, integrated backend, UI), not artificial A/B milestones. Do not delay actual code for another plan.

- [ ] Student Home: real personal active loans, due/overdue, pending requests, ready pickups and outstanding fines; useful contextual actions and recent notices. Full analytics remain F8.1. Show loading/error separately from zero.
- [ ] Browse Books: cover gallery using existing cover cache and gallery components; searchable title, author, category and ISBN; filters and sort, pagination, clear availability indicator, title condition and read-only Book Details. No staff CRUD, inventory administration, private copy history or other borrowers' data.
- [ ] Request Book: title-level request; no immediate checkout or stock decrement. Existing eligible FIFO pending queue; approval reserves exact standard copy, staff pickup issues loan. Show pending/ready/picked up/rejected/cancelled/expired, pickup deadline, own queue information if supported accurately; cancellation/leave only when permitted. Never invent queue position; explain if only chronological order is available.
- [ ] My Borrowings: active and returned history, exact Copy ID when known, due/return dates, condition snapshots, remarks appropriate for student viewing. No self-issue or self-return. Renewal request and status, limits and eligibility enforced by existing backend; staff approval changes existing loan.
- [ ] My Fines: own assessed, paid, waived and outstanding amounts, ledger/history in PHP. No student payment mutation, waiver or online payment gateway. Staff records payments. Zero default fine policy remains unchanged.
- [ ] Notifications: own persistent notices, unread count and mark read/all read using existing repository; contextual navigation when safe. Full cross-role notification center/header polish remains F8.4. No external notifications.
- [ ] Preserve student Profile & Settings, username/student-ID sign-in, password/recovery, independent immutable student identity, protected Borrower role (display Student), session invalidation and archive/restore semantics.
- [ ] Conditional stock: policy off by default. Do not present conditional copies as ordinary available stock. No automatic conditional reservations or unsupported consent path; any new exact-copy conditional request must disclose defects, record explicit consent and revalidate policy, identity and copy revision. Staff checkout remains authorized. Never lend unsafe/unassessed copies.
- [ ] Security: derive StudentId from authenticated session in repository/service, validate current role, account/student active status and session version; no arbitrary student IDs or staff APIs in student UI. Test cross-account IDs, stale sessions, archived users, duplicate submissions, concurrent last-copy allocation and atomic audit. Desktop trusted library workstation/kiosk only; API required before untrusted remote deployment.
- [ ] End-to-end acceptance: create/approve student account, sign in as student, browse/request, staff approve and reserve, student sees pickup, staff verifies exact copy and issues, student sees loan and requests renewal, staff approves/rejects, staff returns, student sees history/fine/notice; cancellation/expiry and FIFO, two separate students, permissions and data isolation. Verify nine themes, compact/maximized, sidebar states, keyboard navigation and empty/error states. Final F7.3 cross-role regression closes here.

## Mandatory Student Portal UI consistency (acceptance gate)

Student-facing navigation must feel like the SAME LiteraHub application, not a new visual design. Reuse the existing student shell, borderless chrome, theme engine and nine theme presets. Inspect actual shared component APIs and the accepted BooksPage, StudentsPage, StudentAccountsPage, BorrowReturnPage, StaffCirculationPage, CopyInventoryPage, BookEditorPage and LoanEditorPage before editing. Use existing icons (FontAwesome), themed tooltips, controls and layout helpers; no native white scrollbars or default Windows list selection.

- Catalog page: same outer margins, header baseline, summary card strip, search/filter/sort buttons and removable chips, themed grid/gallery, empty/error/loading states, status icons with centered status and final fixed chevron (View Details tooltip), and exact shared pagination alignment. No redundant refresh unless external updates require it. Use two-line selection rows where needed so titles/ISBN/availability do not hide important counts behind ellipses.
- At 1280×720 reference desktop size, standard search/toolbar and tabs are 48px high, header action is 50px high, read-only detail fields 40px; use actual shared sizing/responsive metrics, not magic coordinates. Manage Circulation header aligns left with Sort and right with Borrow Book. Match standard Back width and chevron. Student navigation actions should use comparable sizes.
- Details: shared DetailsPageHeader/DetailsActionFooter, ThemedSectionCard and responsive card layout; align outer card edges with Cancel and right action. Use two/three columns where content fits; maximize natural card width/height; avoid page scroll for short details, use contained history scrolling for long records. No clipping, header overlap, large dead space or intermediate catalog flash when returning. Read-only fields are not editable. Preserve selection on Back, cancel returns to the correct parent, refresh only when needed.
- Reuse CatalogToolbarChrome/CatalogToolbarExtras, ModuleSummaryCardStrip, ThemedDataGridView, CatalogEmptyState, CatalogFilterChips, existing filter/sort controls, ThemedTextField, themed pickers, ScrollHost, CatalogActionFeedback, ThemedMessageDialog, shared validation and footer semantic colors/hover. Confirm identifiers in source. Green positive/approve/edit and red danger/cancel according to accepted palette; use theme accent for normal primary actions and muted disabled state. No white focus borders or arbitrary new styling. Text and icon alignment, filled icons where established, capitalization and tooltips must match.
- Test all nine themes, expanded/collapsed sidebar, compact and actual maximized display, reasonable DPI, long titles and empty data. Do not force 1920×1080 or implement mobile/portrait. Reuse existing components instead of copying them; small shared changes must not regress staff screens.

## Development delivery contract (mandatory)

- Inspect latest pushed GitHub branch and relevant files before changes; compare newest attached ZIP and identify conflicts. Current verified code wins over old docs. Use exact paths. Never overwrite accepted local work unknowingly.
- On Proceed / Continue / Pushed, begin actual approved coding in the same response. No repeated roadmap, approval request, or promises of background work. Produce the largest coherent installable batch possible, explain incomplete scope and verification honestly. Prefer one substantial batch, at most three deliveries when dependencies demand (prerequisites/backend/UI). Avoid repeated replacement of shared files and artificial sub-milestones.
- Deliver complete individual downloadable .cs files with destination paths and New/Replace labels; Designer only when required; precise snippets for tiny fixes. No implementation ZIP. Documentation-only ZIP permitted. User tests and commits/pushes, assistant verifies next baseline.
- Preserve .NET 10, SQL Server, Dapper, BCrypt, all existing projects, V1–V23 applied migrations, data, role keys, System Owner and peer safeguards, exact-copy inventory, transactional audit and security. New migration only if necessary (next V24); never reset DB to fix migration or modify an applied migration. Explicitly approved local development reset is separate from upgrades. Never destructively test production data.
- Simplified testing: visual-only changes → rebuild + affected screens; UI workflow → focused runtime checks; business logic → relevant Test Explorer tests; migrations/transactions → SQL integration run (with cd and env var); SSMS only for actual SQL errors or targeted verification, not routine screenshots. Full suite at milestone acceptance or cross-cutting changes. Report actual counts, not guesses. Include cleanup of isolated test databases after success where appropriate; keep failed fixtures for diagnosis. No automatic deletion of unrelated databases.
- Never claim files generated unless exact paths verified; never claim compile/runtime/SQL/CI success without evidence. Keep docs current and state remaining limitations.
