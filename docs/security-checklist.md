# HealthTrack security checklist (apply to every new feature)

## Before you merge

- [ ] POST/PUT/PATCH/DELETE actions bind a ViewModel, never an entity, `ApplicationUser` or Identity type.
- [ ] No privileged property on a bound ViewModel (`Role`, `Roles`, `IsActive`, `TrainerId`, `UserId`, `ClientId`, `Id`, `PrivacyConsentAt`). The owner id comes from the signed-in principal.
- [ ] The action checks `ModelState.IsValid` and the ViewModel has server-side DataAnnotations.
- [ ] Every `<form method="post">` uses a form tag helper (`asp-action`) or `@Html.AntiForgeryToken()`. No `[IgnoreAntiforgeryToken]`; the global filter stays.
- [ ] AJAX/fetch POSTs send the token (`RequestVerificationToken` header or form field).
- [ ] No `Html.Raw` / `HtmlString` on user data. No string-built SQL: use LINQ or `FromSqlInterpolated`.
- [ ] Controller or action has `[Authorize(Roles = AppRoles.X)]`; Administrator is never allowed on actions that serve individual client data (BR-08).
- [ ] Trainer-facing client data: check assignment (`IAccessScopeService.IsAssignedAsync` / `CanAccessClientAsync`), then call `IAuditService.Record(trainerId, clientId)` inside the service method, before returning data.
- [ ] Notes, blood pressure, heart rate, appointment reasons and trainer feedback are encrypted inside the service (`IEncryptionService`), never in a controller, with a raw-column storage test.
- [ ] Missing and forbidden records give the same response (`Forbid()`).
- [ ] Call `IAuditService.Record` BEFORE staging other changes: it saves the whole context (or call it inside a transaction you own).
- [ ] Pages are `no-store` globally. Do not add `[ResponseCache]` overrides that allow caching on authenticated pages.
- [ ] Run the app with either launch profile (`https` or `http`); both serve HTTPS and redirect HTTP to HTTPS.

## Component 5 (workout and diet management)

- [x] Every plan and log query starts from `IAccessScopeService.ScopeToCurrentUser` or checks `CanAccessClientAsync` inside `PlanService` / `LogService`; the user id comes from the signed-in principal.
- [x] A Trainer plans only for assigned, active Clients (`PlanService.CanPlanForAsync`), and may edit or archive only plans they wrote; archived plans cannot be edited.
- [x] Notes, blood pressure and heart rate are encrypted and decrypted in `LogService` only; no controller of Component 5 takes `IEncryptionService` or `ApplicationDbContext` (`PlanAndLogControllers_DoNotTakeDbContextOrEncryption`).
- [x] Plan and log forms bind ViewModels; the record `Id` is `[BindNever]` and comes from the route. `ClientId` on the plan ViewModels is the Trainer's client choice and is allow-listed in `SourceScanTests` with its justification.
- [x] A posted plan item id is only matched against the items of the plan being edited, so another plan's item cannot be changed by posting its id.
- [x] The Administrator has no access to plans or logs (`[Authorize(Roles = ...)]` leaves the role out).
- [x] Missing and forbidden plans and logs give the same response (`Forbid()`).
- [ ] Viewing a Client's plans does not call `IAuditService.Record`; `PlanService` writes audit rows for create, edit and archive only.

## Guard tests that must stay green

`AuthorizationConventionTests`, `SourceScanTests`, `LayeringGuardTests`, `EncryptedColumnStorageTests`, `AuditRecordTests`, `ClientDataAccessTests`, `Stage4WebTests`.
Allowlists live at the top of `SourceScanTests` (Html.Raw, IgnoreAntiforgery, privileged properties) and `AuthorizationConventionTests` (public controllers, personal-data controllers, clientId actions).

## Deferred security tests (pending until the feature services exist)

- Service-based encryption storage and read-back tests (ProgressService, AppointmentService, feedback service).
- Update-through-service test: a changed value stores a new ciphertext.
- BR-08 throwing-double test: `ReportService` works with an `IEncryptionService` that throws if called.
- "Assigned trainer view creates exactly one audit row" and "unassigned trainer creates zero rows", against a real trainer-facing service method.
- Real-URL Administrator 403 test, replacing the test-only route `/__test/clients/{clientId}/workout-logs`.

## Known limitations (state them in the report/Viva)

- Encryption has no associated data, so a ciphertext copied between rows or fields would still decrypt.
- There is no key rotation: changing `Encryption:Key` makes existing encrypted data unreadable.
- Seeded demo accounts use well-known passwords (the SRS requires them to be listed in the README). They are for demonstration only.
- Registration reveals whether an email is already registered (needed for the unique-email rule).
- There is no in-app "request deactivation" button; requests go to an Administrator (admin deactivation is REQ-FUNC-4.3, a later feature).
