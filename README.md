# WorkOps

A self-hosted, WorkOps-style work tracking app: projects, issues (with hierarchy and board-style status columns), comments, and user accounts. Built as an ASP.NET Core **Razor Pages** app with **SQL Server** for storage and **JWT** tokens delivered via **HTTP-only cookies** (with a sliding session).

## Stack

| Area | Technology |
|------|------------|
| Runtime | .NET 9 |
| Web | ASP.NET Core Razor Pages + SignalR |
| Data | Microsoft.Data.SqlClient → SQL Server |
| Auth | JWT Bearer + cookies (BCrypt password hashing) |
| Extras | ClosedXML (spreadsheet export), WebPush, SMTP email |

## Prerequisites

- [.NET 9 SDK](https://dotnet.microsoft.com/download)
- [SQL Server](https://www.microsoft.com/sql-server) (or LocalDB) reachable from the machine that runs the app
- A Windows, Linux, or macOS environment supported by the SDK (SQL connection string must match your environment)

## Configuration

### Connection string

Set `ConnectionStrings:DefaultConnection` in `WorkOps/appsettings.json` (or override with environment variables / user secrets). The app must be able to create the database if it does not exist and then apply schema and seed data on startup.

**Local development (Visual Studio / `dotnet run`):** `WorkOps/appsettings.Development.json` overrides the connection to **SQL Server LocalDB** so you do not need the remote server in `appsettings.json`:

```json
"ConnectionStrings": {
  "DefaultConnection": "Data Source=(localdb)\\MSSQLLocalDB;Initial Catalog=WorkOpsDb;Integrated Security=True;Encrypt=True;TrustServerCertificate=True"
}
```

On first run the app creates `WorkOpsDb`, applies schema, and seeds the admin user (`admin@contecglobal.com` / `Test@123`).

Optional helper (Windows):

```powershell
cd WorkOps
.\scripts\setup-localdb.ps1
```

Production or shared SQL Server: keep your server connection in `appsettings.json` only; Development overrides it automatically when `ASPNETCORE_ENVIRONMENT=Development`.

### JWT signing key

`Program.cs` requires `Jwt:SigningKey` to be at least **32 bytes** in UTF-8. Set via environment variable `JWT__SIGNINGKEY`.

### Web Push (VAPID)

Web Push is **opt-in**. It only runs when `WebPush:Enabled` is `true` **and** VAPID keys are set.

```json
"WebPush": {
  "Enabled": true,
  "Subject": "mailto:admin@workops.local",
  "PublicKey": "...",
  "PrivateKey": "..."
}
```

Environment variables (double underscore):

- `WEBPUSH__ENABLED=true`
- `WEBPUSH__PUBLICKEY`
- `WEBPUSH__PRIVATEKEY`

**Local setup:** VAPID keys live in `WorkOps/appsettings.json` under `WebPush`. Set `WebPush:Enabled` to `true` to activate (already enabled when keys are present).

Environment variable overrides (optional): `WEBPUSH__ENABLED`, `WEBPUSH__PUBLICKEY`, `WEBPUSH__PRIVATEKEY`

### Email (SMTP)

Email is **opt-in**. Outbound mail is bypassed unless `Email:Enabled` is `true` **and** SMTP host/from address are configured.

```json
"Email": {
  "Enabled": true,
  "Host": "smtp.example.com",
  "Port": 587,
  "UseSsl": true,
  "Username": "user",
  "Password": "secret",
  "FromAddress": "noreply@example.com",
  "FromName": "WorkOps"
}
```

Configure SMTP and GitHub OAuth in `WorkOps/appsettings.json`. Set `Email:Enabled` or `GitHub:Enabled` to `true` when ready; integrations are bypassed while disabled.

Health check (authenticated): `GET /api/admin/health/integrations`

### GitHub integration

GitHub is **opt-in**. OAuth and webhook processing are bypassed unless `GitHub:Enabled` is `true` **and** OAuth app credentials are set.

```json
"GitHub": {
  "Enabled": true,
  "ClientId": "YOUR_GITHUB_APP_CLIENT_ID",
  "ClientSecret": "YOUR_GITHUB_APP_CLIENT_SECRET",
  "CallbackPath": "/api/integrations/github/callback"
}
```

Environment variables: `GITHUB__ENABLED`, `GITHUB__CLIENTID`, `GITHUB__CLIENTSECRET`

**Webhook URL** (when enabled): `POST /api/integrations/github/webhook`  
Configure in GitHub repo → Settings → Webhooks. Use the per-project webhook secret from **Projects → Integrations**.

**OAuth:** Use **Connect with GitHub OAuth** on the Integrations page after credentials are configured.

## Run the app

```bash
cd WorkOps
dotnet run
```

Default dev URLs: HTTP `http://localhost:5231`, HTTPS `https://localhost:7066`

## Features

### Core
- Account: sign up, log in, log out, profile, password reset
- Projects: list, create, edit, team access, custom workflows, metadata (labels/components/versions)
- Issues: create/edit, hierarchy (Epic→Story→Task/Bug), comments with @mentions, attachments, issue linking, archive
- Kanban board with drag-and-drop status updates
- Work items list with filters, Excel export, bulk status update
- Global search across accessible projects

### Scrum
- Sprint backlog, sprint board, burndown and velocity reports (Scrum delivery model)

### Notifications
- In-app inbox with unread badge
- SignalR realtime notifications
- Web Push (VAPID) when configured
- Email notifications when SMTP enabled
- Issue watchers

### Integrations
- GitHub commit linking via webhooks
- Slack outbound notify API
- REST API v1 (`/api/v1/projects`, `/api/v1/issues/{id}`)
- API keys (`POST /api/v1/apikeys`, use `X-Api-Key` header)
- Outbound webhooks (configured in database)

### Real-time collaboration
- Presence and edit locks on issue description (SignalR `/hubs/collaborations`)
- Yjs update relay for future co-editing

### Admin & audit
- User onboarding and admin edit
- Issue activity timeline on issue details (from `AuditEvents`)
- Admin audit export by issue key

### Enterprise (foundation)
- Password reset tokens, TOTP secret storage, backup codes columns
- Automation rules table and execution engine
- API key authentication middleware

## Project layout

| Path | Purpose |
|------|---------|
| `WorkOps/Pages/` | Razor Pages UI |
| `WorkOps/Services/` | Data access, notifications, email |
| `WorkOps/Hubs/` | SignalR hubs (notifications, collaboration) |
| `WorkOps/Database/fresh-db.sql` | Optional full database script |

## License

Personal learning project.
