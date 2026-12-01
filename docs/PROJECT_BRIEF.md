# Project Brief and Academic Scope

Updated: December 1, 2026  
Source baseline: `865cefa4b588dec497ba09362f9882aa13e7e975`  
Published release: [`v1.0.0-rc.1`](https://github.com/ImNatHarvey/LiteraHub/releases/tag/v1.0.0-rc.1) · Schema V28.

## Objective
Deliver a scaled-down C# and Microsoft SQL Server library system for STI Balagtas (Case Study #5), with accurate catalog and borrowing records. Enhancements are subordinate to academic requirements.

| Required area | Required data and search | Implementation evidence |
| --- | --- | --- |
| Books | Title, description, ISBN, category, author, available copies, condition; search ISBN/title/author/category/status | BooksPage, BookEditorPage, BookRepository |
| Authors | ID, first/middle/last name, birth date, gender; search ID/name/gender | AuthorsPage, AuthorDetailsPage |
| Students | ID, names, house/street/municipality/city or province/ZIP, birth date, gender, mobile/landline/email; search ID/name | StudentsPage, StudentDetailsPage |
| Categories | ID, name, description | CategoriesPage, CategoryDetailsPage |
| Borrow and Return | Student ID, borrow/return dates, remarks, ISBN; search dates, first/last name, ISBN | BorrowReturnPage, CirculationRepository |
| Summary lists | All Books, Books per Category, Author and Status | ReportsPage, ReportRepository |
| Technology | C# and Microsoft SQL Server | WinForms and Data projects |

All required modules and search paths were identified in the RC1 source review. The developer accepted final regression; the date-format and gender substring limitations are documented in OPEN_QUESTIONS.md. This is not an independent execution of every requirement.

## Extended scope
Physical copy inventory, student accounts and portal, reservations, renewals, fines, staff permissions, owner-only settings, notifications, activity log, operational PDF reports, nine themes, PSGC selection, backup and recovery, installer and portable release.

## Scope boundaries
No mobile/web client or payment gateway is required. The direct-SQL desktop architecture is intended for trusted workstations. Institutional fine rates, lending policy and data retention require library approval before real deployment.
