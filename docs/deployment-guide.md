# Deploying Tamkeen on ministry servers — guide for IT

Tamkeen is a standard ASP.NET Core 10 web application with a SQL Server database and Microsoft Entra ID sign-in. It runs on either of the ministry's Microsoft platforms with the same package; only the settings differ.

| | On-premises | Azure |
|---|---|---|
| Web server | Windows Server 2019/2022/2025, IIS, **ASP.NET Core 10 Hosting Bundle** | App Service (Windows or Linux), .NET 10 runtime |
| Database | SQL Server 2019 or later: one empty database and a login with db_owner on it | Azure SQL Database |
| Sign-in | One app registration in the ministry's Entra ID tenant | Same |
| Address | An HTTPS address and certificate, for example `https://tamkeen.msdf.gov.qa` | Same, or the default `*.azurewebsites.net` address |
| Outbound access | HTTPS to `login.microsoftonline.com` (sign-in) | Built in |
| Backups | Include the database in the normal SQL Server backups. Attachments are stored in the database, so one backup covers everything | Built into Azure SQL |

Sizing: about 50 projects and 50–100 users. One small VM or App Service plan (2 vCPU, 4 GB RAM) and a database of a few GB are enough.

## 1. Decide the address first
The sign-in registration needs the final address. Everything below uses `https://<address>`.

## 2. Register Tamkeen in Entra ID
Entra admin centre → **App registrations → New registration**:
- Name: `Tamkeen`. Supported account types: this organisation only.
- Redirect URI (platform **Web**): `https://<address>/signin-oidc`.
- Front-channel logout URL: `https://<address>/signout-callback-oidc`.
- **Certificates & secrets**: create a client secret (or, better, upload a certificate). Note the expiry date.
- Note the **Directory (tenant) ID** and **Application (client) ID**.
- No API permissions are needed for sign-in. (Email and Teams reminders, planned for later, will need `Mail.Send` and Teams permissions.)

## 3. Build the package
On any machine with the .NET 10 SDK, from the repository:
```
dotnet publish src/MKAsh.Api -c Release -o out
```
`out/` holds the server, all screens (`wwwroot`) and an IIS `web.config`.

## 4a. Install on IIS (on-premises)
1. Install the **ASP.NET Core 10 Hosting Bundle** and restart IIS (`iisreset`).
2. Create an application pool `Tamkeen`: **.NET CLR version: No Managed Code**, pipeline Integrated.
3. Create the site pointing to the copied `out/` folder, with an **HTTPS binding** and the certificate.
4. Give the application pool identity read access to the folder. If the database uses Windows authentication, give that identity a login on SQL Server; otherwise use a SQL login in the connection string.
5. Enter the settings (section 5) as environment variables on the application pool (IIS Manager → Configuration Editor → `system.applicationHost/applicationPools` → environmentVariables), or as `<environmentVariable>` entries inside the `aspNetCore` element of `web.config`. Keep secrets out of files where possible.
6. `web.config` already allows imports of full backups up to 2 GB (IIS's own default is 30 MB).

## 4b. Install on Azure App Service
1. Create an App Service (runtime stack **.NET 10**) and an Azure SQL Database in the **Qatar Central** region.
2. Deploy `out/` (zip deploy, Azure DevOps or GitHub Actions).
3. Enter the settings (section 5) under **Configuration → Application settings**. Put the client secret and the connection string in **Key Vault** and reference them.
4. Turn on **HTTPS only**. Set **Health check** path to `/health`.
5. App Service passes requests through its own front end: set `Hosting__BehindProxy=true`.

## 5. Settings
Environment variables use a double underscore for each level (`AzureAd__TenantId`).

| Setting | Example | Notes |
|---|---|---|
| `ConnectionStrings__Pms` | `Server=sql01;Database=Tamkeen;User Id=tamkeen_app;Password=…;Encrypt=True;TrustServerCertificate=True` | Azure SQL: the connection string from the portal |
| `Auth__Mode` | `EntraId` | Never `Development` in production (the server refuses to start) |
| `AzureAd__TenantId` | the tenant ID | From step 2 |
| `AzureAd__ClientId` | the application ID | From step 2 |
| `AzureAd__ClientSecret` | the secret | From step 2; store as a secret |
| `Pms__Owners__0` | `head.pmo@msdf.gov.qa` | The owner (head of the PMO). Add `Pms__Owners__1` and so on for more |
| `Pms__KpiEditors__0__Email` | `wyhmed@msdf.gov.qa` | Optional: people who edit every KPI. Added to the Users list on start (as Executive if new). `appsettings.json` already lists Wided; add `__1__Email` and so on for more |
| `Hosting__BehindProxy` | `true` / `false` | `true` when HTTPS ends at a gateway, load balancer or App Service front end. Only when the server can't be reached directly |
| `Hosting__AllowedForwardedHosts__0` | `tamkeen.msdf.gov.qa` | Optional with `BehindProxy`: accept only this address from the gateway |
| `Hosting__HttpsRedirection` | `true` | Default `true`. Set `false` only if the gateway already redirects to HTTPS |
| `Seed__OnStartup` | `false` | Leave `false` when moving data from the test system (step 6) |

The server creates its tables on first start (`Docs`, `Assets`, `DocHistory`). No scripts to run.

## 6. Move the data from the test system
1. On the test system, sign in as PMO → **Data → System tools → Backup and data transfer → Download full backup (zip)**. The zip holds every record and every attachment.
2. Start the new server once and sign in as the owner (`Pms__Owners__0`).
3. Open `https://<address>/system/import.html`, choose the zip and click **Import**. Importing twice changes nothing.
4. Check **Overview**: 50 active projects and the same budget total as the test system.

## 7. Go-live checklist
- [ ] `https://<address>/health` returns `{"status":"ok","database":"ok"}`
- [ ] Opening `http://<address>` goes to `https://`
- [ ] The owner signs in with their ministry account, with no second password
- [ ] A project manager, a sector lead and an executive each sign in and see only their own pages and projects
- [ ] Someone not added to Tamkeen sees "This email isn't registered"
- [ ] An attachment from before the move opens (evidence or a change-request charter)
- [ ] **Data → System tools → Change history** shows the import
- [ ] Database backups run, and one test restore has been done
- [ ] The client secret's expiry date is in IT's calendar
- [ ] The test system (Codespace) is stopped and deleted after a few days of parallel running

## 8. Running it
- **Monitoring**: `/health` returns 200 when the server and database are up, 503 if the database is unreachable. No sign-in needed.
- **Logs**: standard ASP.NET Core logging. On IIS set `stdoutLogEnabled="true"` in `web.config` temporarily to troubleshoot start-up; on Azure use Log stream or Application Insights.
- **Updates**: publish the new package and replace the files (IIS: stop the app pool first, or drop an `app_offline.htm`). New tables are added automatically on start.
- **Rollback**: keep the previous `out/` folder; restore it and restart. Database changes are additive only.
- **Backups**: the database is the only thing to back up; attachments are inside it. The PMO can also download a full backup zip from **Data → System tools** at any time.
- **Audit**: every save, deletion and import is kept in the `DocHistory` table (who, when, before and after). Rows are never changed by the application. Keep it as long as the ministry's records policy requires (at least to 2030).

## Security notes
- Every page, record and file requires sign-in; only people registered in Tamkeen get any data.
- Permissions are enforced by the server (per project and sector), not only by the screens.
- Two people editing the same record can't overwrite each other: the server refuses a save based on an older version.
- Uploads: PDF, Word, Excel and images only, 20 MB each.
- HTTPS only in production, with HSTS (browsers remember to use HTTPS for a year).
- Secrets (connection string, client secret) belong in environment variables or Key Vault, never in files in the repository.
