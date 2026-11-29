# LiteraHub — File Map and Responsibilities

**Updated:** 2026-11-29

**Verified GitHub master:** `692ce43b28d355306459244486c5ffffd2787aa6` — `feat: complete staff circulation management UI and refine navigation controls` (branch head checked at handoff). **Local acceptance:** V23; 122/122 tests passed, zero failed/skipped, including SQL integration tests, before the final staff UI refinements. User accepted subsequent UI fixes and pushed. F7.1–F7.3 accepted within delivered scope; full student–staff end-to-end circulation testing remains pending. No independent Windows build, SQL execution or current CI success claimed. **Next: F7.4 — Complete Student Portal.**

## Application projects and test project

```text
LiteraHub.slnx
LiteraHub.Core/           # contracts, models, permission definitions
LiteraHub.Data/           # SQL bootstrap, migrations, Dapper repositories
LiteraHub.Services/       # validation, authentication, book/student domain services
LiteraHub.WinForms/       # WinForms program, pages, controls, themes, assets
  Assets/Brand/           # logo and user-provided monochrome Slide1–Slide3 (verify names/extensions)
  Forms/                  # LoginForm, ShellForm, ThemedMessageDialog and specialized dialogs
  Pages/                  # four catalog pages and detail editors
  Controls/               # themed and shared UI components
  Theming/                # palettes, preferences
LiteraHub.Tests/          # F7.0.1 test project (accepted locally)
.github/workflows/        # build.yml
tools/psgc/               # converter
docs/                     # eight maintained Markdown documents
```

## Important exact source paths

| Path | Responsibility |
|---|---|
| `LiteraHub.WinForms/Program.cs` | composition, DB bootstrap, login-to-shell flow |
| `LiteraHub.WinForms/Forms/LoginForm.cs` | split-panel login, carousel, inline recovery and mandatory password change |
| `LiteraHub.WinForms/Forms/ShellForm.cs` | dashboard, sidebar, themes/navigation |
| `LiteraHub.WinForms/Forms/ThemedMessageDialog.cs` | theme-aware modal summaries; dynamic validation height |
| `LiteraHub.WinForms/Pages/BooksPage.cs` | books list, search/filter/sort/paging, View navigation |
| `LiteraHub.WinForms/Pages/BookEditorPage.cs` | book view/edit/add, ISBN, authors/category, inventory, F4 validation |
| `LiteraHub.WinForms/Pages/AuthorsPage.cs` | authors list, filters and navigation |
| `LiteraHub.WinForms/Pages/AuthorDetailsPage.cs` | author editor, gallery and F4 validation |
| `LiteraHub.WinForms/Pages/CategoriesPage.cs` | categories list, filters and navigation |
| `LiteraHub.WinForms/Pages/CategoryDetailsPage.cs` | category editor, gallery and F4 validation |
| `LiteraHub.WinForms/Pages/StudentsPage.cs` | students directory and detail navigation |
| `LiteraHub.WinForms/Pages/StudentDetailsPage.cs` | full student editor and local photo cache; required-field F4 validation |
| `LiteraHub.WinForms/Controls/DetailsPageHeader.cs` | shared detail header / Back |
| `LiteraHub.WinForms/Controls/DetailsActionFooter.cs` | shared detail action placement |
| `LiteraHub.WinForms/Controls/AssociatedBooksGallery.cs` | author/category books and scrollbar behavior |
| `LiteraHub.WinForms/Controls/LoadingHost.cs` | loading-skeleton host used in three catalog lists |
| `LiteraHub.WinForms/Controls/CatalogEmptyState.cs` | reusable empty/error/retry card |
| `LiteraHub.WinForms/Controls/CatalogActionFeedback.cs` | themed CRUD success toast |
| `LiteraHub.WinForms/Controls/CatalogValidationController.cs` | shared hybrid validation |
| `LiteraHub.WinForms/Controls/ThemedTextField.cs` | themed text input + danger border |
| `LiteraHub.WinForms/Controls/ThemedAuthorPicker.cs` | searchable book author selection and aligned padding |
| `LiteraHub.WinForms/Controls/ThemedCategoryPicker.cs` | searchable book category selection |
| `LiteraHub.WinForms/Controls/ThemedFilterDropdown.cs` | selection control |
| `LiteraHub.Services/Security/AuthService.cs` | staff sign-in and password changes |
| `LiteraHub.Services/Students/StudentService.cs` | authoritative required fields and domain validation |
| `LiteraHub.Data/Bootstrap/Migrations.cs` | authoritative current database schema/versions |
| `LiteraHub.Data/Repositories/BookRepository.cs` | book persistence and active-loan inventory rules |
| `LiteraHub.Data/Repositories/StudentRepository.cs` | student SQL and guarded hard-delete |

## F5 source map (verify exact signatures in latest source)

| Path | Responsibility |
|---|---|
| `LiteraHub.WinForms/Pages/UsersPage.cs`, `UserDetailsPage.cs` | Staff directory and permission-aware details; owner/peer protection |
| `LiteraHub.WinForms/Pages/ProfilePage.cs` | Self-service account/security and appearance |
| `LiteraHub.WinForms/Controls/ThemedDialogChrome.cs` | Shared frame and drag behavior |
| `LiteraHub.WinForms/Controls/ThemedWindowControls.cs` | Shared caption controls |
| `LiteraHub.WinForms/Forms/ThemePickerDialog.cs`, `ChangeNameDialog.cs`, `ChangeUsernameDialog.cs` | Profile dialogs |
| `LiteraHub.WinForms/Forms/StaffCredentialsDialog.cs`, `OwnerAuthorizationDialog.cs` | One-time credential display and owner approval |
| `LiteraHub.Core/Interfaces/IProfileService.cs`, `IRecoveryService.cs`, `IStaffUserService.cs`, `IStaffUserRepository.cs` | Security contracts |
| `LiteraHub.Core/Models/ProfileModels.cs`, `StaffUserModels.cs` | Account models |
| `LiteraHub.Services/Security/ProfileService.cs`, `RecoveryService.cs`, `StaffUserService.cs`, `PermissionService.cs` | Security/business rules |
| `LiteraHub.Data/Repositories/ProfileRepository.cs`, `RecoveryRepository.cs`, `StaffUserRepository.cs`, `DelegationGuard.cs`, `RoleRepository.cs` | Transactional security persistence and enforcement |
| `LiteraHub.Data/Bootstrap/Migrations.cs`, `DatabaseBootstrapper.cs` | Automatic schema upgrades and seed |

## F5.7–F7.0.1 source map

| Path | Responsibility |
|---|---|
| `LiteraHub.WinForms/Controls/ThemedSectionCard.cs`, `ResponsiveSectionLayout.cs`, `ResponsiveDetailsPair.cs` | Responsive detail cards |
| `LiteraHub.WinForms/Controls/ModuleSummaryCard.cs`, `ModuleSummaryCardStrip.cs`, `CatalogToolbarExtras.cs` | Summary metrics and list toolbar layout |
| `LiteraHub.WinForms/Controls/ThemedPsgcPicker.cs` | Searchable geographic picker |
| `LiteraHub.Services/Students/PsgcCatalog.cs` | Embedded immutable geographic catalog |
| `LiteraHub.Services/Resources/PSGC/psgc.json`, `SOURCE.md` | Offline data and attribution |
| `tools/psgc/convert_psgc.py` | Reproducible dataset conversion |
| `LiteraHub.Tests/LiteraHub.Tests.csproj`, `PasswordPolicyTests.cs`, `PsgcCatalogTests.cs` | Initial automated tests (accepted locally) |
| `.github/workflows/build.yml` | Windows CI restore/build/test definition; current run unverified |

## F7.0.2–F7.0.3 source map

| Path | Responsibility |
|---|---|
| `LiteraHub.Core/Security/RolePermission.cs` | Stable granular permission keys; inspect before adding grants |
| `LiteraHub.Core/Models/AuditEvent.cs` | Fixed audit module/action/outcome and safe description |
| `LiteraHub.Data/Repositories/AuditWriter.cs` | Transaction-aware audit insertion |
| `LiteraHub.Data/Repositories/UserRepository.cs` | Persistent authentication attempts and selected authentication audit |
| `LiteraHub.Data/Repositories/RecoveryRepository.cs` | Single-use staff recovery, reset and unlock |
| `LiteraHub.Data/Repositories/AuthorCreationRepository.cs`, `CategoryRepository.cs`, `BookRepository.cs`, `StudentRepository.cs` | Transactional catalog audit; PSGC UPDATE fix in StudentRepository |
| `LiteraHub.Data/Repositories/StaffUserRepository.cs`, `RoleRepository.cs`, `ProfileRepository.cs` | Account, role and profile audit |
| `LiteraHub.Data/Bootstrap/Migrations.cs` | V12 login state, V13 audit table |
| `LiteraHub.Tests/AuthServiceTests.cs`, `LoginAttemptPolicyTests.cs`, `AuditEventTests.cs` | Security and audit regression tests |

## Current F7.1–F7.3 source map (inspect exact signatures at current head)
- Core/Models: BookCopyModels.cs, BookModels.cs, CirculationModels.cs, BookRequestModels.cs, InventoryReconciliation.cs; Core/Interfaces: ICirculationRepository.cs and request/renewal/fine/notification contracts.
- Data/Bootstrap/Migrations.cs (V1–V23), DatabaseBootstrapper.cs; Data/Repositories: StudentAccountRepository.cs, StudentPortalRepository.cs, CirculationRepository.cs and its partial files, BookCopyInventory.cs, CopyInventoryRepository.cs, BookRepository.cs, AccountEligibility.cs, AuditWriter.cs.
- Services/Circulation/CirculationService.cs; existing authentication, profile, recovery and permission services.
- WinForms/Program.cs, Forms/ShellForm.cs, student shell routing, CirculationMaintenanceHost.cs; Pages/StudentHomePage.cs, StudentAccountsPage.cs, StudentDetailsPage.cs, BooksPage.cs, BookEditorPage.cs, BorrowReturnPage.cs, LoanEditorPage.cs, CopyInventoryPage.cs, StaffCirculationPage.cs; Controls/ThemedStudentsFilterSort.cs, ThemedBooksFilterSort.cs, ThemedFilterDropdown.cs, CatalogEmptyState.cs, CatalogToolbarExtras.cs, shared section and footer helpers.
- Tests: CirculationSqlTests.cs, BookRequestSqlTests.cs, RenewalWaitlistSqlTests.cs, FineNotificationSqlTests.cs, CirculationMaintenanceSqlTests.cs, CopyInventorySqlTests.cs, InventoryReconciliationTests.cs, BookAvailabilityTests.cs; student account lifecycle tests. 122 last full pass. Exact paths are relative to LiteraHub.<project>; inspect tree for additional partials and interfaces.
- F7.4: inspect student session and own-data APIs first, compose into current shell, reuse existing controls rather than duplicating staff CRUD.
## Mandatory Student Portal UI consistency (acceptance gate)

Student-facing navigation must feel like the SAME LiteraHub application, not a new visual design. Reuse the existing student shell, borderless chrome, theme engine and nine theme presets. Inspect actual shared component APIs and the accepted BooksPage, StudentsPage, StudentAccountsPage, BorrowReturnPage, StaffCirculationPage, CopyInventoryPage, BookEditorPage and LoanEditorPage before editing. Use existing icons (FontAwesome), themed tooltips, controls and layout helpers; no native white scrollbars or default Windows list selection.

- Catalog page: same outer margins, header baseline, summary card strip, search/filter/sort buttons and removable chips, themed grid/gallery, empty/error/loading states, status icons with centered status and final fixed chevron (View Details tooltip), and exact shared pagination alignment. No redundant refresh unless external updates require it. Use two-line selection rows where needed so titles/ISBN/availability do not hide important counts behind ellipses.
- At 1280×720 reference desktop size, standard search/toolbar and tabs are 48px high, header action is 50px high, read-only detail fields 40px; use actual shared sizing/responsive metrics, not magic coordinates. Manage Circulation header aligns left with Sort and right with Borrow Book. Match standard Back width and chevron. Student navigation actions should use comparable sizes.
- Details: shared DetailsPageHeader/DetailsActionFooter, ThemedSectionCard and responsive card layout; align outer card edges with Cancel and right action. Use two/three columns where content fits; maximize natural card width/height; avoid page scroll for short details, use contained history scrolling for long records. No clipping, header overlap, large dead space or intermediate catalog flash when returning. Read-only fields are not editable. Preserve selection on Back, cancel returns to the correct parent, refresh only when needed.
- Reuse CatalogToolbarChrome/CatalogToolbarExtras, ModuleSummaryCardStrip, ThemedDataGridView, CatalogEmptyState, CatalogFilterChips, existing filter/sort controls, ThemedTextField, themed pickers, ScrollHost, CatalogActionFeedback, ThemedMessageDialog, shared validation and footer semantic colors/hover. Confirm identifiers in source. Green positive/approve/edit and red danger/cancel according to accepted palette; use theme accent for normal primary actions and muted disabled state. No white focus borders or arbitrary new styling. Text and icon alignment, filled icons where established, capitalization and tooltips must match.
- Test all nine themes, expanded/collapsed sidebar, compact and actual maximized display, reasonable DPI, long titles and empty data. Do not force 1920×1080 or implement mobile/portrait. Reuse existing components instead of copying them; small shared changes must not regress staff screens.
