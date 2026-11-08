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

   Once per machine, trust the local HTTPS development certificate (Windows and macOS ask you to confirm). Both launch profiles serve HTTPS and redirect HTTP to HTTPS. On Linux the development certificate cannot be trusted automatically, so accept the browser's certificate warning instead:

   ```bash
   dotnet dev-certs https --trust
   ```

3. Client-side libraries (Bootstrap, jQuery, Chart.js) are committed under `wwwroot/lib`, so `libman restore` is not needed. Run it only if that folder is ever removed from the repository.

4. Set the secrets with the .NET Secret Manager (nothing secret is committed). On Windows, run the setup script once; it sets the connection string and generates the encryption key:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\setup-dev-secrets.ps1
   ```

   For the manual steps (and other platforms) see [Local setup](#local-setup).

   Optional: create an extra Administrator at startup (both keys are required; if either is missing, no admin is created and a warning is logged):

   ```bash
   dotnet user-secrets set "SeedAdmin:Email" "<your-admin-email>" --project HealthTrack.csproj
   dotnet user-secrets set "SeedAdmin:Password" "<a-strong-password>" --project HealthTrack.csproj
   ```

5. The database is created for you: on startup the application applies the EF Core migrations and seeds the roles, demo accounts and sample data (safe to run repeatedly). To apply the migrations manually instead:

   ```bash
   dotnet ef database update --project HealthTrack.csproj
   ```

6. Run the tests (to start the application, see [Running the application](#running-the-application)):

   ```bash
   dotnet test
   ```

   Tests tagged `Database` need SQL Server LocalDB and report Inconclusive (skipped) when it is unreachable. To skip them on purpose:

   ```bash
   dotnet test --filter "TestCategory!=Database"
   ```

## Local setup

The quickest way: run the setup script once per machine and Windows user, then start the app. It sets the LocalDB connection string and generates the encryption key, only for keys that are missing, and prints just "set" or "already set":

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\setup-dev-secrets.ps1
dotnet run --project HealthTrack.csproj --launch-profile https
```

Default Windows PowerShell policy blocks running the script directly, which is why the command above bypasses it for this one run. The script is Windows-only because it reads `%APPDATA%`; on other platforms use the manual commands below.

Both `--launch-profile https` and `--launch-profile http` serve HTTPS (https://localhost:7277) and redirect HTTP (http://localhost:5219) to HTTPS. Both set `ASPNETCORE_ENVIRONMENT=Development`, which is what loads user-secrets.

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

Accept the development certificate first with `dotnet dev-certs https --trust`.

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

### Verify encryption

Run the app once, then open `docs/verify-encryption.sql` in SQL Server Management Studio against `(localdb)\MSSQLLocalDB`, database `HealthTrack`. The five encrypted columns (`NotesEnc`, `BloodPressureEnc`, `HeartRateEnc`, `ReasonEnc`, `MessageEnc`) should show Base64 text, never plaintext. Rows seeded before encryption existed stay null until the database is reset.

### Reset the database

```bash
dotnet ef database drop --force --project HealthTrack.csproj
```

Then start the app to re-migrate and re-seed. This is also required after changing `Encryption:Key`.

### Pages to try

| URL                   | Needs                                                      |
| --------------------- | ---------------------------------------------------------- |
| `/`                   | Anyone (signed-in users are redirected to their dashboard) |
| `/Account/Login`      | Anyone                                                     |
| `/Account/Register`   | Anyone (creates a Client account)                          |
| `/Dashboard/Client`   | Client                                                     |
| `/Dashboard/Trainer`  | Trainer                                                    |
| `/Dashboard/Admin`    | Administrator                                              |
| `/Manage`             | Any signed-in user (change password)                       |
| `/Admin/Users`        | Administrator (search, deactivate/reactivate, assign trainers) |
| `/Admin/Users/Create` | Administrator (create Trainer or Administrator)            |
| `/Home/Privacy`       | Anyone                                                     |
| `/Error/AccessDenied` | Anyone (the 403 page)                                      |
| `/does-not-exist`     | Anyone (any unknown URL shows the 404 page)                |
| `/WorkoutPlans`       | Trainer or Client (plans of assigned Clients / own plans)  |
| `/WorkoutPlans/Create` | Trainer (new workout plan for an assigned Client)          |
| `/DietPlans`          | Trainer or Client (plans of assigned Clients / own plans)  |
| `/DietPlans/Create`   | Trainer (new diet plan for an assigned Client)             |
| `/WorkoutLogs`        | Client (own workout logs)                                  |
| `/MealLogs`           | Client (own meal logs)                                     |
| `/Measurements`       | Client (own health measurements)                           |
| `/Appointments`       | Client (request, Upcoming and Past) or Trainer (requests and agenda) |

The plan and log pages above belong to Component 5 and `/Appointments` to Component 6. The other feature pages (progress, reports, notifications) belong to their own components; all routes are listed in the SRS, Section 4.1 "User Interfaces" (primary views table).

### Common problems

- **"Connection string 'DefaultConnection' was not found" or "'Encryption:Key' is missing":** run the setup script (see [Local setup](#local-setup)). User-secrets load only in the Development environment, so start the app through a launch profile (not `--no-launch-profile` and not Production).
- **`EncryptionException` after changing the key:** the existing data was encrypted with the old key; reset the database (see [Reset the database](#reset-the-database)).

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

## Security

Details and the per-feature checklist are in [docs/security-checklist.md](docs/security-checklist.md).

- HTTP is redirected to HTTPS, and HSTS is enabled outside Development.
- The sign-in cookie (and the anti-forgery cookie) are HttpOnly, Secure and SameSite=Lax.
- Notes, blood pressure, heart rate, appointment reasons and trainer feedback are encrypted at rest with AES-256-GCM through `EncryptionService`; the key comes from configuration (user-secrets), never source code.
- Anti-forgery validation is applied globally to unsafe requests, and forms bind to ViewModels, never entities.
- Role checks (`[Authorize(Roles = ...)]`), ownership checks through `IAccessScopeService`, and aggregate-only access for Administrators.
- A Trainer's access to client data is recorded in an audit log through `IAuditService.Record`. The service exists and is tested; the real Trainer-view calls apply as the feature services are built.
- Registration records privacy consent (`PrivacyConsentAt`); there is a privacy notice at `/Home/Privacy` and a medical notice in the page footer.
- Pages are served `no-store`, so Back after logout cannot show health data.
- Secrets are kept in user-secrets, not in committed files.

## Notifications and reminders

- Reminders are created when a signed-in user loads a page. There is no background job, so nothing is created while nobody is signed in.
- Each user switches workout, meal and appointment reminders on or off under **Profile & settings** (`/Manage`, "Reminder settings"). A switched-off type creates nothing.
- Alerts (appointment changes, new or updated plans) are created with the change itself and are always on.
- Email copies of appointment reminders are optional and off while `Smtp:Host` is empty; only in-app notifications are created. To enable them, set the keys with user-secrets (placeholders shown, use your own values):

  ```bash
  dotnet user-secrets set "Smtp:Host" "<smtp-host>" --project HealthTrack.csproj
  dotnet user-secrets set "Smtp:Port" "587" --project HealthTrack.csproj
  dotnet user-secrets set "Smtp:User" "<smtp-user>" --project HealthTrack.csproj
  dotnet user-secrets set "Smtp:Password" "<smtp-password>" --project HealthTrack.csproj
  dotnet user-secrets set "Smtp:SenderEmail" "<from-address>" --project HealthTrack.csproj
  dotnet user-secrets set "Smtp:EnableSsl" "true" --project HealthTrack.csproj
  ```

  A mail that cannot be sent never stops a page or the in-app reminder (the whole send is cut off after 5 seconds).

## Workout and diet management

- The rules and queries live in `PlanService` (workout and diet plans) and `LogService` (workout logs, meal logs, measurements); the five controllers only bind, validate and choose the response.
- Archived plans are read-only: they stay in the history but cannot be edited, and archiving twice changes nothing.
- Editing a plan updates its items in place, so logs linked to an exercise or meal keep their link. Removing a row keeps its logs with the link cleared.
- A workout exercise needs reps or a duration. Notes, blood pressure and heart rate are encrypted by `LogService`.
- Verification notes and test mapping: [docs/workout-diet-verification.md](docs/workout-diet-verification.md).

## Appointments

- The rules and queries live in `AppointmentService`; `AppointmentsController` only binds, calls the service and chooses the response. The page is `/Appointments`.
- A Client requests an appointment (30, 45 or 60 minutes, a reason) and sees Upcoming and Past; a Trainer approves, rejects, cancels, moves or completes appointments where they are the provider. Administrators have no access.
- Status lifecycle: Pending to Approved, Rejected or Cancelled; Approved to Completed or Cancelled.
- A provider never has two overlapping Approved appointments; back-to-back is allowed. The check and the save run in one Serializable transaction.
- A Client can cancel only their own appointment, at least 2 hours before it starts.
- D1: a request that overlaps an Approved appointment of the same provider is refused when it is made.
- D2: an appointment can be marked Completed only after it has started.
- D3: an Approved appointment that has ended stays on the provider's agenda until it is marked Completed.
- The provider's optional note is shown to the Client on the Appointments page only, not in notifications.
- D1 to D3 are team decisions; the SRS does not state them. Verification notes, test mapping and the manual checklist: [docs/appointment-verification.md](docs/appointment-verification.md).

## Project structure

| Folder               | Purpose                                                                            |
| -------------------- | ---------------------------------------------------------------------------------- |
| `Controllers/`       | Thin MVC controllers; each calls a service and returns a view                      |
| `Services/`          | Business logic (plans, logs, appointments, progress, notifications, reports, audit, encryption) |
| `Data/`              | `ApplicationDbContext`, EF Core configuration and the seeder                       |
| `Migrations/`        | EF Core migrations (generated)                                                     |
| `Models/`            | Entity classes mapped to the database                                              |
| `ViewModels/`        | Classes shaped for individual views and forms, with validation attributes          |
| `Views/`             | Razor views and shared layout                                                      |
| `wwwroot/`           | Static files and client-side libraries                                             |
| `HealthTrack.Tests/` | MSTest unit and integration tests                                                  |
| `docs/`              | Security checklist and the encryption verification SQL script                      |
| `scripts/`           | Development secrets setup script                                                   |

## Authorization conventions

Rules for every new controller (REQ-FUNC-1.6, REQ-NF-SEC-3.5):

- Every controller or action carries `[Authorize(Roles = AppRoles.X)]` or an explicit `[AllowAnonymous]`. A fallback policy denies anonymous users on anything unmarked, and `AuthorizationConventionTests` fails the build if an action has neither attribute. Public controllers must also be added to its allow-list with a reason.
- Every query on personal data goes through `IAccessScopeService` (`ScopeToCurrentUser` and `CanAccessClientAsync`). The user id comes from the signed-in principal, never from a query string, form field or route value.
- Administrators get aggregate methods only (`GetAggregateCountsAsync`); the row-level filter returns nothing for them (BR-08). Controllers that hold individual logs must not allow the Administrator role.
- A record that does not exist and a record the user may not see produce the same response: `return Forbid();` (Access Denied, 403). Never return `NotFound()` for an ownership failure.
- Deactivated users (BR-09) are signed out on their next request by the cookie validator.

### Security conventions

The full list is in [docs/security-checklist.md](docs/security-checklist.md). In short:

- Encrypt and decrypt only in services, never in controllers.
- Bind ViewModels only, never entities.
- Never use `Html.Raw` on user data.
- Call `IAuditService.Record` before staging other changes (it saves the whole context).

## Known limitations

- **Security and privacy:** see the limitations list in [docs/security-checklist.md](docs/security-checklist.md).
- Admin-created staff are not forced to change the temporary password at first login (the SRS does not require it).
- Registration reveals that an email is already registered (needed for the unique-email rule); only the login page hides it.
- A locked-out account returns faster than a wrong password.
- The plan-link dropdown on the log forms offers today's plan items only.
- A Client can have several active plans at the same time.
- **Appointment System:** see the limitations list in [docs/appointment-verification.md](docs/appointment-verification.md).

## Branching and pull requests

**PROPOSED, for the team to confirm.**

- `main` is protected: no direct pushes, changes arrive only through pull requests.
- One branch per SRS Section 3 component, named `feature/c<N>-<short-name>` (for example `feature/c1-registration-login`).
- Each pull request needs one reviewer approval before merging.
