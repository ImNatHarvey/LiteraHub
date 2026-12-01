<div align="center">
  <img src="LiteraHub.WinForms/Assets/Brand/LiteraHub-Logo.png" alt="LiteraHub logo" width="120" />
  <h1>LiteraHub</h1>
  <p>A Windows desktop library management system for educational institutions.</p>
  <a href="https://github.com/ImNatHarvey/LiteraHub/releases/tag/v1.0.0"><img src="https://img.shields.io/badge/release-1.0.0-blue" alt="Stable release" /></a>
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10" />
  <img src="https://img.shields.io/badge/platform-Windows%20x64-0078D4" alt="Windows x64" />
  <img src="https://img.shields.io/badge/database-SQL%20Server-CC2927" alt="SQL Server" />
</div>

## Overview

Developed for STI College Balagtas Case Study #5, LiteraHub brings catalog management, physical copy inventory, circulation and student services together in a responsive, themeable desktop application. It includes separate staff and student portals, granular permissions and protected owner-only maintenance.

## Download and install

**[Download LiteraHub from GitHub Releases](https://github.com/ImNatHarvey/LiteraHub/releases)**

| Download | Purpose |
| --- | --- |
| Windows Setup (.exe) | Per-user installation with Start menu and optional desktop shortcuts |
| Portable ZIP | Extract the entire folder and run `LiteraHub.WinForms.exe` |
| SHA256SUMS.txt | Verify the downloaded installer or archive |

### Requirements

- Supported Windows x64 environment compatible with .NET 10.
- Microsoft SQL Server Express installed locally or an accessible compatible SQL Server instance.
- Sufficient Windows-integrated SQL permissions for the intended operations.

**SSMS is optional.** Visual Studio, Git, NuGet and a separate .NET runtime are not required by the self-contained release. SQL Server itself is not bundled.

For a new standalone installation, install SQL Server Express with the named instance `SQLEXPRESS` and ensure the service is running. Install LiteraHub, launch it and follow the first-time System Owner credential setup. The application creates and migrates the `LiteraHub` database when the configured server and permissions allow it. Closing SQL Server's installer or SSMS does not stop the database service.

The default configuration is `appsettings.json`:

```json
{
  "Database": {
    "Server": ".\\SQLEXPRESS",
    "Name": "LiteraHub"
  }
}
```

Use the actual instance name if it differs. See the [installation and deployment guide](docs/DEPLOYMENT.md) for troubleshooting and upgrade instructions.

## Features

| Area | Capabilities |
| --- | --- |
| Staff dashboard | Operational metrics, alerts and quick actions |
| Catalog | Books, authors, categories, ISBN lookup and cover previews |
| Physical inventory | Individual copy IDs, conditions, eligibility and history |
| Students | Student records, offline PSGC addresses and account approval |
| Circulation | Borrowing, returns, reservations, renewals, fines and payment records |
| Student portal | Browse, request, personal loans, renewals, fines, notifications and profile |
| Reports | All Books, Books per Category, Author and Status; operational reports and PDF export |
| Security | BCrypt, recovery passkeys, role-based permissions and session validation |
| Activity and notifications | Auditable operations, persistent notices and read states |
| Owner settings | Library policies, backup, verification, test restore, live restore and factory reset |
| Interface | Nine themes, reusable controls, compact and maximized layouts, branded taskbar icons |

## Architecture and technology

C# · .NET 10 · Windows Forms · SQL Server · Dapper · BCrypt · xUnit · Inno Setup

```text
LiteraHub/
├── LiteraHub.Core/       # Models, policies and contracts
├── LiteraHub.Data/       # SQL repositories, bootstrap and migrations
├── LiteraHub.Services/   # Business logic, validation and security
├── LiteraHub.WinForms/   # Desktop UI, controls, themes and assets
├── LiteraHub.Tests/      # Unit and SQL integration tests
├── docs/                # Project and deployment documentation
├── tools/               # Utilities and installer reference
└── LiteraHub.slnx
```

## Development

Clone the repository, open `LiteraHub.slnx` in Visual Studio with .NET 10 desktop support, restore packages, set `LiteraHub.WinForms` as startup project and rebuild. Configure the SQL instance in the project's `appsettings.json` if required. Run the application and complete owner setup for a new database.

```powershell
git clone https://github.com/ImNatHarvey/LiteraHub.git
cd LiteraHub
```

Run regression tests from the repository root on a development SQL Server instance with test database creation/cleanup permissions:

```powershell
$env:LITERAHUB_TEST_SQL_SERVER = ".\SQLEXPRESS"; dotnet test -c Release
```

Latest developer-reported Release regression (December 1, 2026): **162 passed, 0 failed, 0 skipped**. Without SQL configuration, integration tests may be skipped. Manual standalone, recovery, and final release acceptance were reported successful by the developer.

## Security and recovery

System Owner authorization is distinct from assignable roles. Use trusted library workstations; direct SQL access is a separate security boundary. Do not expose a privileged SQL connection to untrusted clients. Keep backups in protected storage and verify recovery before destructive operations. SQL backups do not include externally stored images. Automatic backup checks run during active owner sessions, not while the application is closed.

## Documentation

- [Project brief and case-study compliance](docs/PROJECT_BRIEF.md)
- [Architecture decisions](docs/DECISIONS.md)
- [Database schema](docs/SCHEMA.md)
- [File map](docs/FILES.md)
- [Installation and deployment](docs/DEPLOYMENT.md)
- [Progress and acceptance evidence](docs/PROGRESS.md)
- [Development roadmap](docs/ENHANCEMENT_ROADMAP.md)
- [Known limitations and open questions](docs/OPEN_QUESTIONS.md)
- [Maintenance handoff](docs/SESSION_HANDOFF.md)

## Release status

**Stable v1.0.0 was published December 1, 2026.** The installer, portable ZIP and SHA256 checksums are available on the [official release page](https://github.com/ImNatHarvey/LiteraHub/releases/tag/v1.0.0). RC1 remains available for release history. The planned initial development scope is complete; minor search-format and gender-substring issues are deferred to maintenance.

## Development team

- Josh Harvey Crisologo
- Christian John Flores
- John Eric Dela Cruz

STI College Balagtas · Bachelor of Science in Information Technology
