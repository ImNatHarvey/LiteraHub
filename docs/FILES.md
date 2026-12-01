# File Map and Responsibilities

Updated: December 1, 2026  
Source baseline: `5022b9f5036d30733b663418946d4e467ed73677`  
Published release: [`v1.0.0`](https://github.com/ImNatHarvey/LiteraHub/releases/tag/v1.0.0) · Schema V28.

Paths are relative to repository root.

| Path | Responsibility |
| --- | --- |
| LiteraHub.WinForms/Program.cs | Composition, bootstrap, login/shell flow |
| LiteraHub.WinForms/appsettings.json | Database server and name |
| LiteraHub.WinForms/Forms/LoginForm.cs | Authentication UI |
| LiteraHub.WinForms/Forms/ShellForm.cs | Staff shell |
| LiteraHub.WinForms/Forms/StudentShellForm.cs | Student shell |
| LiteraHub.WinForms/Pages/BooksPage.cs, BookEditorPage.cs, CopyInventoryPage.cs | Catalog and physical inventory |
| LiteraHub.WinForms/Pages/AuthorsPage.cs, AuthorDetailsPage.cs, CategoriesPage.cs, CategoryDetailsPage.cs | Catalog metadata |
| LiteraHub.WinForms/Pages/StudentsPage.cs, StudentDetailsPage.cs, StudentAccountsPage.cs | Student and account administration |
| LiteraHub.WinForms/Pages/BorrowReturnPage.cs, LoanEditorPage.cs, StaffCirculationPage.cs | Circulation |
| LiteraHub.WinForms/Pages/StudentHomePage.cs, StudentPortalPage.cs, StudentProfilePage.cs | Student experience |
| LiteraHub.WinForms/Pages/ReportsPage.cs, CatalogReportDocument.cs | Reports and PDF |
| LiteraHub.WinForms/Pages/ActivityLogPage.cs, StaffNotificationsPage.cs | Activity and staff notices |
| LiteraHub.WinForms/Pages/StaffSettingsPage.cs, ProfilePage.cs, LibraryConfigurationPage.cs, DatabaseManagementPage.cs | Account and owner settings |
| LiteraHub.WinForms/Forms/DatabaseAuthorizationDialog.cs | Maintenance confirmation |
| LiteraHub.Data/Bootstrap/Migrations.cs, DatabaseBootstrapper.cs, DatabaseMaintenanceLock.cs | Schema, bootstrap and coordination |
| LiteraHub.Data/Repositories/ | SQL persistence and authorization |
| LiteraHub.Core/ | Models, interfaces and policies |
| LiteraHub.Services/ | Domain services and validation |
| LiteraHub.Tests/ | Unit and SQL integration tests |
| .github/workflows/build.yml | CI definition |
| tools/deployment/LiteraHub.Manual.iss | Stable installer script with configurable publish and release directories |

## Shared WinForms controls
`DetailsPageHeader`, `DetailsActionFooter`, `ThemedPaginationFooter`, `ThemedSearchBox`, `ThemedDataGridView`, `CatalogToolbarExtras`, `CatalogEmptyState`, `CatalogValidationController`, `CatalogActionFeedback`, `ThemedFilterDropdown`, `ModuleSummaryCard`, `ModuleSummaryCardStrip`, `ThemedSectionCard`, `ResponsiveSectionLayout`, `ResponsiveDetailsPair`, `ScrollHost`, `GridScrollBar`, `ThemedDialogChrome`, `ShellAccountControls` and `SidebarNav` are existing reuse points under `LiteraHub.WinForms/Controls/`. Inspect exact APIs before extending them.

Brand assets are in `LiteraHub.WinForms/Assets/Brand/`, including `LiteraHub-Logo.png`, `LiteraHub-Logo.ico` and carousel slides. The executable remains `LiteraHub.WinForms.exe`.
