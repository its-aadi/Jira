# JiraClone

A self-hosted, Jira-style work tracking app: projects, issues (with hierarchy and board-style status columns), comments, and user accounts. Built as an ASP.NET Core **Razor Pages** app with **SQL Server** for storage and **JWT** tokens delivered via **HTTP-only cookies** (with a sliding session).

## Stack

| Area | Technology |
|------|------------|
| Runtime | .NET 9 |
| Web | ASP.NET Core Razor Pages |
| Data | Microsoft.Data.SqlClient → SQL Server |
| Auth | JWT Bearer + cookies (BCrypt password hashing) |
| Extras | ClosedXML (spreadsheet export where used) |

## Prerequisites

- [.NET 9 SDK](https://dotnet.microsoft.com/download)
- [SQL Server](https://www.microsoft.com/sql-server) (or LocalDB) reachable from the machine that runs the app
- A Windows, Linux, or macOS environment supported by the SDK (SQL connection string must match your environment)

## Configuration

### Connection string

Set `ConnectionStrings:DefaultConnection` in `JiraClone/appsettings.json` (or override with environment variables / user secrets). The app must be able to create the database if it does not exist and then apply schema and seed data on startup (see [Database](#database)).

Example shape (adjust server name and auth mode):

```json
"ConnectionStrings": {
  "DefaultConnection": "Data Source=YOUR_SERVER;Initial Catalog=JiraCloneDb;Integrated Security=True;Encrypt=True;TrustServerCertificate=True"
}
```

For SQL authentication, use `User ID` and `Password` instead of `Integrated Security`, and follow your security policy for secrets (prefer [User Secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets) or environment variables, not committed files).

### JWT signing key

`Program.cs` requires `Jwt:SigningKey` to be at least **32 bytes** in UTF-8. Set it in configuration or override with the environment variable:

`JWT__SIGNINGKEY` (on Windows you can set `JWT__SIGNINGKEY` in the environment; double underscores map to nested `Jwt:SigningKey`).

Other JWT options (`Issuer`, `Audience`, token lifetimes) live under the `Jwt` section in `appsettings.json`. Replace any sample signing key with a long random value for non-local use.

## Run the app

From the repository root:

```bash
cd JiraClone
dotnet run
```

Or open `JiraClone.slnx` in Visual Studio / Rider and start the **http** or **https** profile.

Default dev URLs (see `JiraClone/Properties/launchSettings.json`):

- HTTP: [http://localhost:5231](http://localhost:5231)
- HTTPS: [https://localhost:7066](https://localhost:7066)

Unauthenticated users are sent to `/login`. After sign-in, the home route redirects to `/Dashboard`.

## Database

On startup, `SqlJiraRepository.InitializeAsync()`:

1. Creates the database if it is missing
2. Ensures the schema
3. Runs seed data

You can also apply or inspect the full script manually: `JiraClone/Database/fresh-db.sql` (e.g. in SQL Server Management Studio). Keep the catalog name in sync with your connection string’s `Initial Catalog` if you use a different database name.

## Features (high level)

- **Account**: sign up, log in, log out, profile
- **Workspace**: dashboard with project summaries and issues grouped by status
- **Projects**: list, create, edit, project details, work item views
- **Issues**: create and view details, parent links (e.g. epic/story)
- **API** (authorized): session ping, user search, project link options for issue creation
- **Audit** tables and triggers in the SQL model for change tracking (see `fresh-db.sql`)

## Project layout

| Path | Purpose |
|------|---------|
| `JiraClone/` | Web application |
| `JiraClone/Pages/` | Razor Pages UI |
| `JiraClone/Services/` | Data access and JWT |
| `JiraClone/Database/fresh-db.sql` | Optional full database script |
| `JiraClone.slnx` | Solution |

## License

This repository is a personal learning project; add a `LICENSE` file if you need explicit terms.
