<div align="center">
  <img src="LiteraHub.WinForms/Assets/Brand/LiteraHub-Logo.png" alt="LiteraHub logo" width="120" />
  <h1>LiteraHub</h1>
  <p>A desktop library management system for educational institutions.</p>
  <img src="https://img.shields.io/badge/version-1.0.0--rc.1-blue" alt="Release candidate" />
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10" />
  <img src="https://img.shields.io/badge/platform-Windows-0078D4" alt="Windows" />
  <img src="https://img.shields.io/badge/database-SQL%20Server-CC2927" alt="SQL Server" />
</div>

## Overview

LiteraHub centralizes library catalog management, physical book inventory, student services and circulation in a responsive Windows desktop application. It provides distinct staff and student experiences, role-based permissions and nine application themes.

**Release status:** Release candidate. Final installer validation and destructive database recovery testing are pending.

## Features

| Module | Capabilities |
| --- | --- |
| Staff dashboard | Operational metrics, borrowing trends, alerts and quick actions |
| Catalog | Books, authors, categories, ISBN lookup and cover previews |
| Physical inventory | Individual copy identifiers, condition tracking and copy history |
| Students | Student records, PSGC address selection and account approval |
| Circulation | Borrowing, returns, reservations, renewals and fines |
| Student portal | Book discovery, personal borrowing history, requests and notifications |
| Reports | Catalog and operational reports with PDF export |
| Security | BCrypt password hashing, recovery, session validation and role-based access |
| Activity log | Auditable library and security events |
| System settings | Owner-only library policies, backup, verification, restoration and factory reset |
| Interface | Shared themed controls, responsive layouts and nine themes |

Automatic backup checks run during an active System Owner session; they do not run while the application is closed. SQL backups exclude external image files.

## Technology stack

- C# and Windows Forms, .NET 10
- Microsoft SQL Server and Dapper
- BCrypt password hashing
- xUnit unit and SQL integration tests
- Git and GitHub Actions

## Project structure

```text
LiteraHub/
├── LiteraHub.Core/       # Models, interfaces and policies
├── LiteraHub.Data/       # SQL repositories, bootstrap and migrations
├── LiteraHub.Services/   # Business logic and validation
├── LiteraHub.WinForms/   # Desktop interface, themes and shared controls
├── LiteraHub.Tests/      # Automated tests
├── docs/                 # Project documentation
├── tools/                # Development and deployment utilities
└── LiteraHub.slnx
```

## Getting started

### Development prerequisites

- Windows x64 compatible with .NET 10
- Visual Studio with the .NET desktop development workload and .NET 10 support
- SQL Server Express or an accessible compatible SQL Server instance
- Git (for cloning the repository)
- SQL Server Management Studio (optional)

### Run from Visual Studio

1. Clone the repository:

   ```powershell
   git clone https://github.com/ImNatHarvey/LiteraHub.git
   cd LiteraHub
   ```

2. Open `LiteraHub.slnx` in Visual Studio.
3. Restore NuGet packages and set `LiteraHub.WinForms` as the startup project.
4. Check the database settings in `LiteraHub.WinForms/appsettings.json`. The development default is `.\SQLEXPRESS`, database `LiteraHub`, using Windows integrated authentication.
5. Rebuild the solution and run the application.
6. On a new database, follow the first-time System Owner setup. Existing databases are opened without intentionally resetting their records.

The configured SQL Server must be reachable, and the Windows account must have appropriate permissions. Database initialization and maintenance may require additional SQL privileges. Do not grant unrestricted SQL administrator access to ordinary users.

## Testing

From the repository root, run:

```powershell
$env:LITERAHUB_TEST_SQL_SERVER = ".\SQLEXPRESS"
dotnet test
```

Use a development/test SQL Server instance, not a production server. SQL integration tests create isolated test databases and require suitable database creation and cleanup permissions. Without the environment variable, SQL integration tests may be skipped.

Latest developer-reported regression: **162 passed, 0 failed, 0 skipped**. Database schema baseline: **V28**.

## Publishing and deployment

Publish `LiteraHub.WinForms` through Visual Studio using the Release configuration, `win-x64`, and self-contained deployment. Keep single-file publishing and trimming disabled. Distribute the entire published folder, including configuration, assets and dependencies.

A self-contained release does not require Visual Studio or a separately installed .NET runtime on the destination computer. SQL Server access is still required. The Windows installer is a separate deployment step.

## Security and recovery

System Owner privileges are protected separately from ordinary assignable roles. Database maintenance requires owner authorization. Keep verified recovery backups in a protected location and test restoration on a disposable SQL Server instance before using destructive maintenance on live records. Direct SQL Server access remains a separate security boundary from application permissions.

## Documentation

See the [docs directory](docs/) for development notes, architecture, schema and progress records. Some historical documents may describe earlier development baselines.

## Project status

LiteraHub is in final pre-release validation. Remaining work includes installation testing, full visual regression, isolated live restore and factory-reset validation, and final documentation reconciliation.

## Credits

Developed as an educational library management system project by the LiteraHub development team.
