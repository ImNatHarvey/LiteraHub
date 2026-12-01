# Installation, Publishing and Recovery Guide

Updated: December 1, 2026  
Source baseline: `865cefa4b588dec497ba09362f9882aa13e7e975`  
Published release: [`v1.0.0-rc.1`](https://github.com/ImNatHarvey/LiteraHub/releases/tag/v1.0.0-rc.1) · Schema V28.

## Install on another Windows PC
1. Install SQL Server Express Database Engine if no compatible accessible server exists. Use named instance SQLEXPRESS for the default configuration; ensure the intended Windows account has appropriate SQL permissions, including creation/bootstrap rights for first use. SQL Server installation may require elevation. Keep the SQL service running; SSMS is optional.
2. Download the installer or portable ZIP from https://github.com/ImNatHarvey/LiteraHub/releases. Verify the SHA256 hash against SHA256SUMS.txt. Extract the complete ZIP if using portable mode.
3. Install using Setup.exe (per-user default `%LocalAppData%\Programs\LiteraHub`), or launch `LiteraHub.WinForms.exe` from the extracted folder. No separate .NET runtime or Visual Studio is needed.
4. For a fresh database, save the generated System Owner credentials securely and complete the first-time account flow. Existing databases must not be reset just to install the app.

Default appsettings.json: Database.Server = `.\SQLEXPRESS`; Database.Name = `LiteraHub`. Windows integrated authentication is used. If the server is different, edit the installed configuration to match; do not publish private server settings. A fresh machine without SQL Server cannot run the application's database workflows until SQL Server is installed or reachable.

### Troubleshooting
- Connection failure: verify SQL Server (SQLEXPRESS) service in Windows Services, correct instance name, reachability and Windows account authorization.
- Creation/migration failure: ask the SQL administrator for appropriate bootstrap permissions; do not grant all ordinary users unrestricted server admin.
- Missing assets or DLLs: reinstall or extract the entire archive. Do not copy only the executable.
- Unsigned installer warning: verify origin and checksum. Do not disable system-wide protection.

## Build and package (developer)
Visual Studio: select Release; publish LiteraHub.WinForms to Folder, net10.0-windows, self-contained, win-x64. Disable single file, trimming and ReadyToRun for the established release process. Test executable with Visual Studio closed. Keep all runtime files and Assets together.

The tested manual script is `tools/deployment/LiteraHub.Manual.iss`. Copy it into a separate deployment workspace's Installer folder along with the repository ICO. This is a reference script, not currently directly compilable from its repository location. Actual repo tree does not contain the previously proposed automated build script.

```text
LiteraHub/                 # external deployment workspace
  Installer/
    LiteraHub.Manual.iss
    LiteraHub-Logo.ico
  Publish/                 # full self-contained output
  Releases/                # setup, archive, checksums
```

Compile using Inno Setup (developer used 7.1.1). Preserve AppId=LiteraHub.Desktop and PrivilegesRequired=lowest. Numeric VersionInfoProductVersion must be 1.0.0.0; textual version may contain -rc.1. Script preserves appsettings.json during upgrade and uninstall. Existing SQL database is not removed by installer/uninstaller. Stable release should reconcile paths and version fields.

For the existing RC1 workspace, execute each PowerShell line individually:

```powershell
$root = Join-Path $HOME "Documents\Deployed Projects\LiteraHub"
Compress-Archive -Path "$root\Publish\*" -DestinationPath "$root\Releases\LiteraHub-1.0.0-rc.1-win-x64-portable.zip" -CompressionLevel Optimal -Force
Set-Location "$root\Releases"
Get-ChildItem -File | Where-Object { $_.Extension -in ".exe", ".zip" } | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())  $($_.Name)" } | Set-Content -Encoding ascii SHA256SUMS.txt
```

Use a clean release folder containing only the intended current version assets. Verify archive extraction, installation, upgrade, uninstall/reinstall and data/configuration preservation. Remove private files and credentials from the payload before public upload. PDB symbols are optional and excluded by the installer. GitHub Releases receives the installer, portable ZIP and checksums; Git source receives code and scripts only.

## Database recovery
Owner settings: Create Backup, Verify Backup, Test Restore, Restore Database, Factory Reset. Copy verified backups to separate protected storage on the SQL Server host or an authorized backup location. Test recovery before live operations. Auto backup is not a background service when the application is closed. External images require separate backups. Live restore overwrites newer records; factory reset erases the operational database and recreates it on restart. Confirm the target and close other sessions before destructive maintenance. Do not perform these tests against irreplaceable production data.
