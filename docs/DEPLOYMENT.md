# Installation, Publishing and Recovery Guide

Updated: December 1, 2026  
Source baseline: `5022b9f5036d30733b663418946d4e467ed73677`  
Published release: [`v1.0.0`](https://github.com/ImNatHarvey/LiteraHub/releases/tag/v1.0.0) · Schema V28.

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

The stable script is `tools/deployment/LiteraHub.Manual.iss`. Open it directly from the repository in Inno Setup 7.1.1 and compile with Ctrl+F9. It references the repository ICO and defaults to the external deployment workspace below. Override `PublishDir` and `ReleaseDir` via ISCC /D for another workspace. Preserve AppId=LiteraHub.Desktop, PrivilegesRequired=lowest and numeric VersionInfoProductVersion=1.0.0.0. The installer preserves appsettings.json and does not delete the SQL database.

```text
Documents/Deployed Projects/LiteraHub/
  Publish-V1.0/             # full self-contained stable output
  Releases/v1.0.0/          # installer, portable archive, checksums
```

Execute each PowerShell line individually after publishing and compiling:

```powershell
$root = Join-Path $HOME "Documents\Deployed Projects\LiteraHub"
Compress-Archive -Path "$root\Publish-V1.0\*" -DestinationPath "$root\Releases\v1.0.0\LiteraHub-1.0.0-win-x64-portable.zip" -CompressionLevel Optimal -Force
Set-Location "$root\Releases\v1.0.0"
Get-ChildItem -File | Where-Object { $_.Extension -in ".exe", ".zip" } | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())  $($_.Name)" } | Set-Content -Encoding ascii SHA256SUMS.txt
```

Use a clean release folder containing only the intended current version assets. Verify archive extraction, installation, upgrade, uninstall/reinstall and data/configuration preservation. Remove private files and credentials from the payload before public upload. PDB symbols are optional and excluded by the installer. GitHub Releases receives the installer, portable ZIP and checksums; Git source receives code and scripts only.

## Database recovery
Owner settings: Create Backup, Verify Backup, Test Restore, Restore Database, Factory Reset. Copy verified backups to separate protected storage on the SQL Server host or an authorized backup location. Test recovery before live operations. Auto backup is not a background service when the application is closed. External images require separate backups. Live restore overwrites newer records; factory reset erases the operational database and recreates it on restart. Confirm the target and close other sessions before destructive maintenance. Do not perform these tests against irreplaceable production data.
