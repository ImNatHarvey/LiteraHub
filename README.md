<div align="center">

<img src="LiteraHub.WinForms/Assets/Brand/LiteraHub-Logo.png" alt="LiteraHub logo" width="100" />

# LiteraHub

**A Windows desktop library management system for educational institutions**

[Repository](https://github.com/ImNatHarvey/LiteraHub) · [Download v1.0.0](https://github.com/ImNatHarvey/LiteraHub/releases/tag/v1.0.0) · [Deployment guide](docs/DEPLOYMENT.md)

</div>

## Overview

LiteraHub brings catalog management, physical copy inventory, circulation and student services into a responsive, themeable desktop application. Developed for STI College Case Study, the system includes separate staff and student portals, granular permissions and protected owner-only maintenance.

**Release:** Stable v1.0.0, published December 1, 2026. Installer, portable ZIP and SHA256 checksums are available from [GitHub Releases](https://github.com/ImNatHarvey/LiteraHub/releases).

## 👥 Collaborators

<!-- Before publishing: replace each MEMBER placeholder everywhere with the correct GitHub username (without @). -->
<div align="center">

<table>
  <tr>
    <td align="center"><a href="https://github.com/ImNatHarvey"><img src="https://github.com/ImNatHarvey.png" width="76" alt="@ImNatHarvey"/><br/><sub><b>@ImNatHarvey</b></sub></a></td>
    <td align="center"><a href="https://github.com/xtyannn"><img src="https://github.com/xtyannn.png" width="76" alt="@xtyannn"/><br/><sub><b>@xtyannn</b></sub></a></td>
    <td align="center"><a href="https://github.com/Leizelx"><img src="https://github.com/Leizelx.png" width="76" alt="@n4viii"/><br/><sub><b>@Leizelx</b></sub></a></td>
  </tr>
</table>

STI College · Bachelor of Science in Information Technology

</div>

## Project preview

<!-- INSERT PROJECT COVER HERE: Login screen. Drag the image onto a blank line below this comment in the GitHub editor. -->
<img width="1080" height="630" alt="LiteraHub_Login" src="https://github.com/user-attachments/assets/0998f890-fc9f-4f89-a7db-488075e3c982" />
<img width="1920" height="1080" alt="LiteraHub_StudentDashboard" src="https://github.com/user-attachments/assets/20bb3c1d-e271-4c4a-b562-01384834f6bf" />
<img width="1920" height="1080" alt="LiteraHub_StudentBooks" src="https://github.com/user-attachments/assets/96b66a38-219d-4f5b-a0c3-96342c2ee7d4" />
<img width="1920" height="1080" alt="LiteraHub_AdminDashboard" src="https://github.com/user-attachments/assets/7e9b4ef8-78e3-4370-8888-759fd94927e5" />
<!-- ADD OR REPLACE GALLERY IMAGES: Administrator dashboard; Student dashboard; Student books. Keep only distinct, privacy-cleared images. -->

## Features

| Module | Capabilities |
| --- | --- |
| Staff dashboard | Operational metrics, alerts and quick actions |
| Catalog | Books, authors, categories, ISBN lookup and cover previews |
| Physical inventory | Individual copy IDs, conditions, eligibility and history |
| Students | Records, offline PSGC addresses and account approval |
| Circulation | Borrowing, returns, reservations, renewals, fines and payment records |
| Student portal | Browse, request, loans, renewals, fines, notifications and profile |
| Reports | Books, category, author and status reports; operational reports and PDF export |
| Security | BCrypt, recovery passkeys, role-based permissions and session validation |
| Maintenance | Owner-only backup, verification, test restore, live restore and factory reset |
| Interface | Nine themes, reusable controls, compact and maximized layouts |

## Technology stack

| Layer | Technologies |
| --- | --- |
| Desktop | C#, .NET 10, Windows Forms |
| Data | SQL Server, Dapper |
| Security | BCrypt |
| Testing and delivery | xUnit, Inno Setup |

## Architecture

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

## Getting started

### Install the release

Requirements: supported Windows x64 environment and a local SQL Server Express or accessible compatible SQL Server instance. Sufficient Windows-integrated SQL permissions are required. SSMS is optional; Visual Studio, Git, NuGet and a separate .NET runtime are not required by the self-contained release. SQL Server is not bundled.

1. Download the installer or portable ZIP from [Releases](https://github.com/ImNatHarvey/LiteraHub/releases). Verify against `SHA256SUMS.txt` if desired.
2. Install SQL Server Express with the `SQLEXPRESS` instance for a new standalone installation and start its service.
3. Install or extract LiteraHub, launch it and complete first-time System Owner setup. The app creates and migrates its database when the configured permissions allow it.

Default `appsettings.json`:

```json
{
  "Database": {
    "Server": ".\\SQLEXPRESS",
    "Name": "LiteraHub"
  }
}
```

Use the actual SQL instance name if different. See the [deployment guide](docs/DEPLOYMENT.md) for configuration and upgrade details.

### Build from source

```powershell
git clone https://github.com/ImNatHarvey/LiteraHub.git
cd LiteraHub
```

Open `LiteraHub.slnx` in Visual Studio with .NET 10 desktop support. Restore NuGet packages, select `LiteraHub.WinForms` as the startup project, rebuild and run. Configure SQL and complete first-time owner setup as required.

## Validation and maintenance

```powershell
$env:LITERAHUB_TEST_SQL_SERVER = ".\SQLEXPRESS"
dotnet test -c Release
```

Use a development SQL Server with test-database creation and cleanup permissions. The December 1, 2026 developer-reported Release regression was **162 passed, 0 failed, 0 skipped**; integration tests may skip without SQL configuration. This is a recorded result, not a new test run.

Use trusted workstations. Direct SQL access is a separate security boundary. Store backups securely and verify recovery before destructive operations. Database backups exclude externally stored images. Automatic backup checks run during active owner sessions. Minor search-format and gender-substring issues remain deferred to maintenance.

## Documentation

- [Project brief and case-study compliance](docs/PROJECT_BRIEF.md)
- [Architecture decisions](docs/DECISIONS.md)
- [Database schema](docs/SCHEMA.md)
- [File map](docs/FILES.md)
- [Installation and deployment](docs/DEPLOYMENT.md)
- [Progress and acceptance evidence](docs/PROGRESS.md)
- [Enhancement roadmap](docs/ENHANCEMENT_ROADMAP.md)
- [Known limitations](docs/OPEN_QUESTIONS.md)
- [Maintenance handoff](docs/SESSION_HANDOFF.md)
