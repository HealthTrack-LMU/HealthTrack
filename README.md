# HealthTrack

HealthTrack is a role-based personal health and fitness web application built with ASP.NET Core MVC and C# for the CS6004ES Application Development Coursework 2 (2026). Clients log workouts, meals and health measurements and follow plans; Trainers create plans, review progress and manage appointments; Administrators manage accounts, trainer assignments and system-wide reports. Data is stored in SQL Server through Entity Framework Core (Code First), and authentication uses ASP.NET Core Identity.

## Prerequisites

- Visual Studio 2022 or newer with the ASP.NET and web development workload
- The .NET SDK matching the project's `TargetFramework` (currently `net10.0`, see `HealthTrack.csproj`)
- SQL Server LocalDB (installed with Visual Studio)
- Git

## Getting started

1. Clone the repository and open the folder:

   ```bash
   git clone https://github.com/HealthTrack-LMU/HealthTrack.git
   cd HealthTrack
   ```

2. Restore NuGet packages and the local .NET tools (this installs `dotnet-ef` from `dotnet-tools.json`):

   ```bash
   dotnet restore
   dotnet tool restore
   ```

   Once per machine, trust the local HTTPS development certificate (Windows and macOS ask you to confirm; this is not supported on Linux, where you should use the `http` profile instead):

   ```bash
   dotnet dev-certs https --trust
   ```

3. Client-side libraries (Bootstrap, jQuery, Chart.js) are committed under `wwwroot/lib`, so `libman restore` is not needed. Run it only if that folder is ever removed from the repository.

4. Set the secrets with the .NET Secret Manager (nothing secret is committed). The connection string key matches `appsettings.json`:

   ```bash
   dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=(localdb)\MSSQLLocalDB;Database=HealthTrack;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True" --project HealthTrack.csproj
   dotnet user-secrets set "Encryption:Key" "<base64-32-bytes>" --project HealthTrack.csproj
   ```

   Optional: create an extra Administrator at startup (both keys are required; if either is missing, no admin is created and a warning is logged):

   ```bash
   dotnet user-secrets set "SeedAdmin:Email" "<your-admin-email>" --project HealthTrack.csproj
   dotnet user-secrets set "SeedAdmin:Password" "<a-strong-password>" --project HealthTrack.csproj
   ```

   Generate the key as described in [Local setup](#local-setup); use a real random key, never a placeholder.

5. The database is created for you: on startup the application applies the EF Core migrations and seeds the roles, demo accounts and sample data (safe to run repeatedly). To apply the migrations manually instead:

   ```bash
   dotnet ef database update --project HealthTrack.csproj
   ```

6. Run the tests (to start the application, see [Running the application](#running-the-application)):

   ```bash
   dotnet test
   ```

## Local setup

The quickest way: run the setup script once per machine and Windows user, then start the app. It sets the LocalDB connection string and generates the encryption key, only for keys that are missing, and prints just "set" or "already set":

```powershell
.\scripts\setup-dev-secrets.ps1
dotnet run --project HealthTrack.csproj --launch-profile https
```

Both `--launch-profile https` and `--launch-profile http` serve HTTPS (https://localhost:7277) and redirect HTTP (http://localhost:5219) to HTTPS; both set `ASPNETCORE_ENVIRONMENT=Development`, which is what loads user-secrets.

User-secrets are stored per user and per machine (outside the repository), so every developer and every computer needs to run the script once. The manual steps below do the same thing.

Secrets never go into committed files. `appsettings.Sample.json` shows the structure with placeholders only. Run these once per machine from the repository folder (the web project already has a `UserSecretsId`, so `init` is only needed on a fresh project):

```bash
dotnet user-secrets init --project HealthTrack.csproj
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=(localdb)\MSSQLLocalDB;Database=HealthTrack;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True" --project HealthTrack.csproj
```

Generate an AES-256 key (32 random bytes, Base64) in PowerShell (works in 5.1 and 7), then store it:

```powershell
$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)
```

```bash
dotnet user-secrets set "Encryption:Key" "<value>" --project HealthTrack.csproj
```

> **Warning:** losing or changing `Encryption:Key` makes all existing encrypted data unreadable. Never commit or share the key, and keep a private backup of it. The app refuses to start when the key or the connection string is missing or invalid.

Both launch profiles serve HTTPS, and HTTP requests are redirected to HTTPS, so accept the development certificate first with `dotnet dev-certs https --trust`.

## Running the application

Run with HTTPS (the browser opens automatically; otherwise open https://localhost:7277):

```bash
dotnet run --project HealthTrack.csproj --launch-profile https
```

Reload automatically while editing:

```bash
dotnet watch run --project HealthTrack.csproj --launch-profile https
```

In Visual Studio, choose the `https` profile in the dropdown next to the Run button, then press F5 (debug) or Ctrl+F5 (without debugging).

To stop the application, press Ctrl+C in the terminal.

### First run

The first start creates the `HealthTrack` database in LocalDB, applies the migrations and seeds the demo accounts. Look for these lines in the console:

```
Database migrations applied.
Seeding finished: 3 role(s) and 3 user(s) created, 3 role(s) and 3 user(s) present.
```

If you see `Database migration or seeding failed` instead, start LocalDB and check the connection string:

```bash
sqllocaldb start MSSQLLocalDB
```

Optional check that the seed ran (needs `sqlcmd` installed); it should list the three seed emails from [Seed accounts](#seed-accounts):

```bash
sqlcmd -S "(localdb)\MSSQLLocalDB" -d HealthTrack -Q "SELECT Email FROM AspNetUsers"
```

### Pages to try

- `/` is the home page.
- `/Error/AccessDenied` is the access denied (403) page.
- Any unknown URL, for example `/does-not-exist`, shows the page not found (404) page.

Other pages (login, dashboards, plans and so on) appear as their components are built; the planned routes are in the SRS, Section 4.1 "User Interfaces" (primary views table).

### Common problems

- **Port already in use:** stop the other running instance, or change the ports in `Properties/launchSettings.json`.
- **Browser certificate warning:** run `dotnet dev-certs https --trust` again, or restart the app after trusting the certificate.
- **`dotnet ef` not found:** run `dotnet tool restore`.

## Seed accounts

The application seeds these accounts on startup for the Viva demonstration:

| Email                       | Role          | Password        |
| --------------------------- | ------------- | --------------- |
| `admin@healthtrack.local`   | Administrator | `Admin@12345`   |
| `trainer@healthtrack.local` | Trainer       | `Trainer@12345` |
| `client@healthtrack.local`  | Client        | `Client@12345`  |

> **Demo credentials only.** These passwords are public in this repository. Never use them, or accounts like them, anywhere other than a local demonstration database, and do not keep them in any real deployment.

The demo Client is assigned to the demo Trainer and has a sample workout plan, diet plan and some logged history.

## Project structure

| Folder               | Purpose                                                                            |
| -------------------- | ---------------------------------------------------------------------------------- |
| `Controllers/`       | Thin MVC controllers; each calls a service and returns a view or JSON              |
| `Services/`          | Business logic (appointments, progress, notifications, reports, audit, encryption) |
| `Data/`              | `ApplicationDbContext`, EF Core configuration and the seeder                       |
| `Migrations/`        | EF Core migrations (generated)                                                     |
| `Models/`            | Entity classes mapped to the database                                              |
| `ViewModels/`        | Classes shaped for individual views and forms, with validation attributes          |
| `Views/`             | Razor views and shared layout                                                      |
| `wwwroot/`           | Static files and client-side libraries                                             |
| `HealthTrack.Tests/` | MSTest unit tests                                                                  |

## Authorization conventions

Rules for every new controller (REQ-FUNC-1.6, REQ-NF-SEC-3.5):

- Every controller or action carries `[Authorize(Roles = AppRoles.X)]` or an explicit `[AllowAnonymous]`. A fallback policy denies anonymous users on anything unmarked, and `AuthorizationConventionTests` fails the build if an action has neither attribute. Public controllers must also be added to its allow-list with a reason.
- Every query on personal data goes through `IAccessScopeService` (`ScopeToCurrentUser` and `CanAccessClientAsync`). The user id comes from the signed-in principal, never from a query string, form field or route value.
- Administrators get aggregate methods only (`GetAggregateCountsAsync`); the row-level filter returns nothing for them (BR-08). Controllers that hold individual logs must not allow the Administrator role.
- A record that does not exist and a record the user may not see produce the same response: `return Forbid();` (Access Denied, 403). Never return `NotFound()` for an ownership failure.
- Deactivated users (BR-09) are signed out on their next request by the cookie validator.

## Known limitations (authentication)

- Admin-created staff are not forced to change the temporary password at first login (the SRS does not require it).
- Registration reveals that an email is already registered (needed for the unique-email rule); only the login page hides it.
- A locked-out account returns faster than a wrong password.

## Branching and pull requests

**PROPOSED, for the team to confirm.**

- `main` is protected: no direct pushes, changes arrive only through pull requests.
- One branch per SRS Section 3 component, named `feature/c<N>-<short-name>` (for example `feature/c1-registration-login`).
- Each pull request needs one reviewer approval before merging.
