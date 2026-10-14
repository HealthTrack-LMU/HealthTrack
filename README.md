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

2. Restore NuGet packages:

   ```bash
   dotnet restore
   ```

3. Client-side libraries (Bootstrap, jQuery, Chart.js) are committed under `wwwroot/lib`, so `libman restore` is not needed. Run it only if that folder is ever removed from the repository.

4. Set the secrets with the .NET Secret Manager (nothing secret is committed). The connection string key matches `appsettings.json`:

   ```bash
   dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=(localdb)\MSSQLLocalDB;Database=HealthTrack;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True" --project HealthTrack.csproj
   dotnet user-secrets set "<ENCRYPTION_KEY_CONFIG_NAME>" "<PLACEHOLDER_BASE64_256_BIT_KEY>" --project HealthTrack.csproj
   ```

   The configuration key name for the AES encryption key is not yet decided; replace `<ENCRYPTION_KEY_CONFIG_NAME>` once the `EncryptionService` subtask fixes it, and use a real random key, never the placeholder.

5. Create the database. Once migrations exist, apply them with:

   ```bash
   dotnet ef database update --project HealthTrack.csproj
   ```

6. Run the application and the tests:

   ```bash
   dotnet run --project HealthTrack.csproj
   dotnet test
   ```

## Seed accounts

To be filled in by the Create Migrations and Seed Method subtask.

## Project structure

| Folder | Purpose |
| --- | --- |
| `Controllers/` | Thin MVC controllers; each calls a service and returns a view or JSON |
| `Services/` | Business logic (appointments, progress, notifications, reports, audit, encryption) |
| `Data/` | `ApplicationDbContext`, EF Core configuration, migrations and seed |
| `Models/` | Entity classes mapped to the database |
| `ViewModels/` | Classes shaped for individual views and forms, with validation attributes |
| `Views/` | Razor views and shared layout |
| `wwwroot/` | Static files and client-side libraries |
| `HealthTrack.Tests/` | MSTest unit tests |

## Branching and pull requests

**PROPOSED, for the team to confirm.**

- `main` is protected: no direct pushes, changes arrive only through pull requests.
- One branch per SRS Section 3 component, named `feature/c<N>-<short-name>` (for example `feature/c1-registration-login`).
- Each pull request needs one reviewer approval before merging.
