# Component 6: Appointment management, verification

Traceability from the SRS (Section 3.6, REQ-FUNC-6.1 to 6.7, with REQ-FUNC-8.2) to code and tests. All test names exist in `HealthTrack.Tests`
(`Services/AppointmentServiceTests.cs`, `Services/AppointmentRequestRulesTests.cs`, `Services/AppointmentTransitionTests.cs`, `Services/AppointmentClientCancelTests.cs`,
`Services/AppointmentListTests.cs`, `Services/AppointmentProviderListTests.cs`, `Services/AppointmentNotificationTests.cs`, `Services/AppointmentConcurrencyTests.cs`,
`Web/AppointmentRequestTests.cs`, `Web/AppointmentActionTests.cs`, `Web/AppointmentClientWebTests.cs`, `Web/AppointmentUiTests.cs`,
`Web/LayeringGuardTests.cs`, `Data/ModelMetadataTests.cs`, `Data/EncryptedColumnStorageTests.cs`).

Where the logic lives: `Services/AppointmentService.cs` (requests, the overlap test, status changes, the Client and provider lists).
`Controllers/AppointmentsController.cs` only binds, calls the service and picks the response. Other files:
`ViewModels/AppointmentRequestViewModel.cs`, `AppointmentRow.cs` (with `ProviderAppointmentLists`), `ClientAppointmentRow.cs`, `ProviderOption.cs`;
`Views/Appointments/Index.cshtml`, `Form.cshtml`, `_RequestForm.cshtml`; `wwwroot/js/appointments.js`.

## How to run the tests

```bash
dotnet test
dotnet test --filter "FullyQualifiedName~Appointment"
dotnet test --filter "TestCategory!=Database"
```

The database tests need SQL Server LocalDB (`sqllocaldb start MSSQLLocalDB`); they report Inconclusive when it is unreachable.

## Traceability

TC ids (TC-BB-APPT, TC-WB-APPT): assigned in the team test plan. The SRS (Appendix F) lists only the id ranges.

| Requirement | Tests | Status |
| --- | --- | --- |
| REQ-FUNC-6.1 request: provider, date, time, 30/45/60 minutes, reason required and at most 500, past date refused | Form: `GivenPastDate_WhenSubmitted_ThenItIsRejected`, `GivenDurationNotAllowed_WhenSubmitted_ThenItIsRejected`, `GivenAllowedDuration_WhenSubmitted_ThenItIsAccepted`, `GivenNoReason_WhenSubmitted_ThenItIsRejected`, `GivenReasonOver500Characters_WhenSubmitted_ThenItIsRejected`, `GivenNoProvider_WhenSubmitted_ThenItIsRejected`, `GivenPastDate_WhenClientSubmitsTheForm_ThenErrorIsShownAndNoAppointmentIsSaved` (`AppointmentRequestTests`). Service: `GivenStartInThePast_WhenRequested_ThenItIsRefusedAndNothingIsSaved`, `GivenWrongDuration_WhenRequested_ThenItIsRefusedAndNothingIsSaved`, `GivenMissingDateOrTime_WhenRequested_ThenItIsRefusedWithoutAnException`, `GivenBadReason_WhenRequested_ThenItIsRefusedAndNothingIsSavedOrNotified`, `GivenReasonOf500Characters_WhenRequested_ThenItIsSaved` (`AppointmentRequestRulesTests`). Markup: `GivenRequestForm_WhenRendered_ThenItHasValidationAttributesSpansAndTheSameFieldNames` | Done |
| REQ-FUNC-6.2 saved as Pending, provider notified | `GivenValidRequest_WhenClientSubmits_ThenItIsSavedAsPendingWithEncryptedReason`, `GivenValidRequest_WhenClientSubmits_ThenTheProviderIsNotified`, `GivenProviderWhoIsNotATrainer_WhenSubmitted_ThenItIsRejectedAndNothingIsSaved`, `GivenClientRequests_WhenRedirected_ThenThePageShowsTheSuccessText` | Done |
| REQ-FUNC-6.3 and BR-05 status changes | Every pair: `GivenEveryStatusPair_WhenChecked_ThenOnlyTheAllowedChangesPass`. Approve, Reject, Cancel, Complete, Update: `GivenRejectedAppointment_WhenApproved_ThenItIsRefused`, `GivenApprovedAppointment_WhenRejected_ThenItIsRefused`, `GivenPendingOrApprovedAppointment_WhenCancelled_ThenItIsCancelled`, `GivenCompletedAppointment_WhenCancelled_ThenItIsRefused`, `GivenApprovedAppointment_WhenCompleted_ThenItIsCompleted`, `GivenPendingAppointment_WhenCompleted_ThenItIsRefused`, `GivenApprovedNotStarted_WhenCompleted_ThenItIsRefusedWithNoNotificationOrAudit`, `GivenApprovedStarted10MinutesAgo_WhenCompleted_ThenClientIsNotifiedAndAuditWritten`, `GivenCancelledAppointment_WhenUpdated_ThenItIsRefused`, `GivenPendingAppointment_WhenRejectedWithNote_ThenItIsRejectedAndTheNoteIsSaved`, `GivenNoteOf501Characters_WhenRejectedCancelledOrUpdated_ThenItIsRefusedAndNothingChanges`, `GivenNoteOf500Characters_WhenRejectedCancelledOrUpdated_ThenItIsAccepted`, `GivenDatabaseRefusesTheSave_WhenProviderRejects_ThenAFriendlyResultIsReturned`; web: `GivenPendingRequest_WhenProviderApproves_ThenItIsApproved`, `GivenPendingRequest_WhenProviderRejects_ThenItIsRejected`, `GivenApprovedAppointment_WhenProviderCancels_ThenItIsCancelled`, `GivenStartedApproved_WhenTrainerCompletes_ThenCompletedAndMessageShown`, `GivenFutureApproved_WhenTrainerCompletes_ThenItStaysApprovedWithAnErrorBanner`, `GivenRejectWithNote_WhenPosted_ThenNoteIsSavedAndTheClientSeesIt`, `GivenProviderCancelsWithNote_WhenPosted_ThenCancelledAndNoteSaved`, `GivenClientCancelsWithANoteField_WhenPosted_ThenProviderNoteStaysNull`; audit: `GivenProviderChange_WhenSaved_ThenExactlyOneAuditEntryIsWrittenForTheProvider`, `GivenRefusedReject_WhenTried_ThenNoAuditEntryIsWritten`; Pending update: `GivenPendingAndApproved_WhenTrainerOpensThePage_ThenBothHaveAnUpdateButtonAndDialog`, `GivenPendingRequest_WhenTrainerUpdatesIt_ThenItMovesStaysPendingAndClientIsNotifiedAndAudited`, `GivenPendingMovedOntoAnApprovedSlot_WhenApproved_ThenItIsRefusedWithTheConflictBanner` | Done |
| REQ-FUNC-6.4, BR-04, Appendix C.1 no overlapping Approved appointments | Rule: `GivenApprovedAppointment_WhenRangeOverlaps_ThenItIsAConflict`, `GivenApprovedAppointment_WhenRangeCoversIt_ThenItIsAConflict`, `GivenApprovedAppointment_WhenBackToBack_ThenThereIsNoConflict`, `GivenNonApprovedAppointment_WhenRangeOverlaps_ThenItIsIgnored`, `GivenStartNotBeforeEnd_WhenChecked_ThenItIsRejected`, `GivenAnotherProvider_WhenSameTime_ThenThereIsNoConflict`, `GivenSameAppointmentIsExcluded_WhenChecked_ThenItDoesNotConflictWithItself` (`AppointmentServiceTests`). At approval and update: `GivenOverlappingApprovedAppointment_WhenApproved_ThenItIsRefusedAndStaysPending`, `GivenBackToBackRequest_WhenApproved_ThenItBecomesApproved`, `GivenApprovedAppointment_WhenUpdatedOntoAnotherApprovedOne_ThenItIsRefused`, `GivenOverlapWithApproved_WhenProviderApproves_ThenItStaysPending`, `GivenMoveWouldOverlap_WhenProviderUpdates_ThenTheTimeIsNotChanged`. At request: `GivenOverlapWithApproved_WhenRequested_ThenItIsRefusedWithoutRevealingTheOtherClient`, `GivenBackToBackWithApproved_WhenRequested_ThenItIsSavedAsPending`, `GivenOverlapWithNonApproved_WhenRequested_ThenItIsSavedAsPending`, `GivenApprovedAtSameTimeForAnotherProvider_WhenRequested_ThenItIsSavedAsPending`. Index: `ModelMetadataTests` (`IX_Appointments_ProviderId_StartUtc_EndUtc`). Race: `GivenTwoOverlappingPendingRequests_WhenApprovedAtTheSameTime_ThenOnlyOneIsApproved` (5 rounds). Real SQL: `HasOverlapAsync_SendsOneParameterisedQuery_WithStrictRangeAndNoEncryptedColumn`, `FindConflictAsync_SendsOneParameterisedQuery_WithoutSelectingReasonEnc`, `ApproveAsync_ConflictCheck_IsOneQueryThatNeverReadsAnEncryptedColumn`, `FindConflictAsync_WithExcludeId_AddsAnIdNotEqualParameterPredicate` (`AppointmentQueryShapeTests`) | Done |
| REQ-FUNC-6.5 Client cancels at least 2 hours before, own appointment only, Pending or Approved only | `GivenApprovedStartsIn90Minutes_WhenClientCancels_ThenItIsRefused`, `GivenLessThan2HoursLeft_WhenClientCancels_ThenItIsRefused`, `GivenAtLeast2HoursLeft_WhenClientCancels_ThenItIsCancelled`, `GivenSomeoneElse_WhenTheyTryToCancel_ThenItIsForbiddenAndNothingChanges`, `GivenFinishedStatus_WhenClientCancels_ThenItIsRefused`, `GivenClientCancels_WhenSaved_ThenAnAuditEntryIsRecorded`; web: `GivenOwnApprovedAppointment_WhenClientCancelsInTime_ThenItIsCancelled`, `GivenStartsIn90Minutes_WhenClientCancels_ThenItStaysApproved`, `GivenAnotherClientsAppointment_WhenClientCancels_ThenAccessIsDenied`, `GivenLessThan2HoursLeft_WhenClientOpensThePage_ThenThereIsNoCancelButton`; button rule: `GivenUpcomingAppointment_WhenListed_ThenCanCancelFollowsThe2HourRule`, `GivenPastAppointments_WhenListed_ThenNoneCanBeCancelled` | Done |
| REQ-FUNC-6.6 Client Upcoming and Past; provider Pending queue and agenda ordered by time | Client: `GivenAppointmentsInEveryState_WhenListed_ThenTheyAreSplitIntoUpcomingAndPast`, `GivenAppointmentInProgress_WhenListed_ThenItIsUpcoming`, `GivenSeveralUpcoming_WhenListed_ThenSoonestIsFirst`, `GivenSeveralPast_WhenListed_ThenNewestIsFirst`, `GivenAppointment_WhenListed_ThenTheRowShowsLocalTimeLengthStatusAndProvider`, `GivenProviderNotes_WhenListed_ThenRowsCarryTheNoteOrNull`. Provider: `GivenPendingAppointments_WhenProviderListed_ThenQueueHasOnlyUnendedOnesSoonestFirst`, `GivenApprovedAppointments_WhenProviderListed_ThenAgendaKeepsEndedOnesAndIsSoonestFirst`, `GivenAppointments_WhenProviderListed_ThenCanCompleteIsTrueOnlyForStartedApproved`, `GivenRejectedCancelledAndCompleted_WhenProviderListed_ThenNeitherListShowsThem`, `GivenAppointment_WhenProviderListed_ThenRowShowsClientLocalTimeLengthStatusAndNote`, `GivenUsersOfEveryKind_WhenProvidersListed_ThenOnlyActiveTrainersAreReturnedByName`, `GivenSpecialty_WhenProvidersListed_ThenDisplayNameIncludesItOnlyWhenNotBlank`. Pages: `GivenClientHasAppointments_WhenTheyOpenThePage_ThenUpcomingPastStatusAndCancelAreShown`, `GivenPendingRequest_WhenTrainerOpensTheAppointmentsPage_ThenItIsListedWithApproveAndReject`, `GivenTrainerPage_WhenRendered_ThenBadgesCompleteFormsAndSharedDialogsAreThere`, `GivenEveryStatus_WhenClientOpensThePage_ThenEachHasItsSharedBadge`, `GivenProviderNotes_WhenClientOpensThePage_ThenNotesShowHtmlEncoded` | Done |
| REQ-FUNC-6.7 and REQ-FUNC-8.2 the other party is notified; same transaction; rollback on failure | `GivenProviderApproves_WhenSaved_ThenTheClientIsToldItWasApproved`, `GivenProviderRejects_WhenSaved_ThenTheClientIsToldItWasRejected`, `GivenProviderCancels_WhenSaved_ThenTheClientIsToldItWasCancelled`, `GivenProviderCompletes_WhenSaved_ThenTheClientIsToldItWasCompleted`, `GivenProviderMovesIt_WhenSaved_ThenTheClientIsToldTheNewTime`, `GivenClientCancels_WhenSaved_ThenTheProviderIsToldItWasCancelled`, `GivenChangesAreRefused_WhenTried_ThenNobodyIsNotified`, `GivenNotificationFails_WhenProviderApproves_ThenTheApprovalIsUndone`, `GivenNotificationFails_WhenProviderRejects_ThenTheRejectionIsUndone`, `GivenNotificationFails_WhenClientCancels_ThenTheCancellationIsUndone`, `GivenNotificationFails_WhenProviderMovesIt_ThenTheOldTimeIsKept`, `GivenNotificationsAreBlocked_WhenClientRequests_ThenNoAppointmentIsKeptAndAFriendlyErrorIsShown`, `GivenTrainerApproves_WhenRedirected_ThenThePageShowsTheSuccessText` | Done |
| REQ-NF-SEC-3.3 reason encrypted at rest, decrypted only in the service | `Column_StoresCiphertext_ThatDecryptsToOriginal` (`ReasonEnc` row, `EncryptedColumnStorageTests`), `GivenValidRequest_WhenClientSubmits_ThenItIsSavedAsPendingWithEncryptedReason`, `GivenEncryptedReason_WhenProviderListed_ThenReasonIsReturnedDecrypted`, `AppointmentsController_DoesNotTakeDbContextOrEncryption`, `NoController_TakesIEncryptionService` | Done |
| BR-02 and BR-03 own data only | `GivenAnotherClientsAppointments_WhenListed_ThenTheyAreNotShown`, `GivenAnotherProvidersAppointments_WhenProviderListed_ThenNeitherListShowsThem`, `GivenClientAndTrainer_WhenTheyOpenThePage_ThenEachSeesTheirOwnLists`, `GivenAnotherProvider_WhenApproving_ThenItIsForbiddenAndStaysPending`, `GivenAnotherProvider_WhenRejectingCancellingOrUpdating_ThenAccessIsDeniedAndNothingChanges`, `GivenClientOrOtherTrainer_WhenCompleting_ThenAccessIsDeniedAndStatusUnchanged`, `GivenClient_WhenTryingToApprove_ThenAccessIsDeniedAndStatusIsUnchanged` | Done |
| BR-08 Administrator has no access | `GivenAdministratorOrAnonymous_WhenUsingAppointments_ThenAdminIsDeniedAndAnonymousGoesToLogin` (page and all six actions), `AuthorizationConventionTests` (the controller carries `[Authorize]`) | Done |
| Anti-forgery on every state-changing POST | `GivenNoAntiforgeryToken_WhenTrainerPosts_ThenItIsRejectedAndNothingChanges`, `GlobalAntiforgeryFilter_IsRegistered`, `NoAction_IgnoresAntiforgery` | Done |

## Gherkin scenarios of this task

| Scenario | Test |
| --- | --- |
| Overlapping approval is refused and the request stays Pending (Approved 10:00-11:00, Pending 10:30-11:00) | `GivenOverlappingApprovedAppointment_WhenApproved_ThenItIsRefusedAndStaysPending`, `GivenOverlapWithApproved_WhenProviderApproves_ThenItStaysPending` |
| Back-to-back appointments are allowed | `GivenBackToBackRequest_WhenApproved_ThenItBecomesApproved`, `GivenBackToBackWithApproved_WhenRequested_ThenItIsSavedAsPending` |
| A date in the past is refused and nothing is saved | `GivenPastDate_WhenClientSubmitsTheForm_ThenErrorIsShownAndNoAppointmentIsSaved`, `GivenStartInThePast_WhenRequested_ThenItIsRefusedAndNothingIsSaved` |
| A Client cancelling 90 minutes before the start is refused | `GivenApprovedStartsIn90Minutes_WhenClientCancels_ThenItIsRefused`, `GivenStartsIn90Minutes_WhenClientCancels_ThenItStaysApproved` |
| Approving notifies the Client | `GivenProviderApproves_WhenSaved_ThenTheClientIsToldItWasApproved` |

## Business rules in force

- **Status lifecycle (BR-05).** Pending goes to Approved, Rejected or Cancelled. Approved goes to Completed or Cancelled. Every other change is refused.
- **Overlap (BR-04, Appendix C.1).** Two appointments of one provider overlap when `A.start < B.end AND A.end > B.start`. Back-to-back (one ends exactly when the next starts) is allowed. Only Approved appointments block; Pending, Rejected, Cancelled and Completed never do. The check and the save run in one Serializable transaction, so two simultaneous approvals cannot both succeed.
- **Provider update (REQ-FUNC-6.3).** A provider may update (date, time, note) a Pending request as well as an Approved appointment. No overlap check happens for a Pending request; the overlap is checked when it is approved.
- **Client cancel (REQ-FUNC-6.5).** Only the Client's own Pending or Approved appointment, at least 2 hours before the start. A Client cancel never carries a note.
- **D1 (team decision).** A request that overlaps an Approved appointment of the same provider is refused when it is made, not only when it is approved. The message does not name the other appointment.
- **D2 (team decision).** Approved to Completed is allowed only once the appointment has started.
- **D3 (team decision).** An Approved appointment that has ended stays on the provider's agenda until it is marked Completed. Pending requests that have ended are hidden.
- **Who is notified.** Request: the provider. Approve, Reject, Complete, provider Cancel and Update: the Client. Client Cancel: the provider. The change and its notification are saved in one transaction; if the notification fails, the change is undone.
- **Provider note.** Optional, at most 500 characters, set with Reject, provider Cancel or Update. It is shown on the Client's Appointments page only (Upcoming and Past) and is never put in a notification (`Notification.Message` holds 300 characters).

## Manual smoke checklist

Accounts: use the seed accounts in README.md, section "Seed accounts". Start the app as in README.md, "Running the application".

1. Sign in as the Client. Open `/Appointments`, choose **Request appointment**, pick yesterday as the date: the error appears next to the date field and nothing is saved.
2. Send a valid request (tomorrow, 10:00, 45 minutes, a reason): the green message "Appointment requested, waiting for approval." shows, and the request is under Upcoming with a yellow Pending badge.
3. Sign in as the Trainer. The request is under **Pending requests** with a Pending badge. The bell counter has gone up by one.
4. Overlap at approval (the Gherkin case): as the Client, send two requests for the same Trainer and day, 10:00 for 60 minutes and 10:30 for 30 minutes (both are accepted while nothing is Approved). As the Trainer, approve the 10:00 one, then approve the 10:30 one: a red banner names the conflicting range and the second request stays Pending. Now request 10:30 again as the Client: it is refused at request time (D1).
5. Back-to-back: a request for 11:00 to 11:30 can be approved after the 10:00 to 11:00 appointment.
6. Choose **Reject** on a Pending request: a dialog asks for confirmation and an optional note. Reject with a note. As the Client, the request shows as Rejected with the note under it, and the bell counter has gone up.
7. As the Client, an Approved appointment starting in less than 2 hours has no Cancel button.
8. As the Client, **Cancel** on an appointment more than 2 hours away asks "Cancel this appointment?" first. Confirm: it moves to Past as Cancelled.
9. As the Trainer, the agenda **Cancel** asks for confirmation ("This cannot be undone.") with an optional note. Open the dialog for one appointment, type a note, close it and open it for another: the note box is empty.
10. **Mark completed** appears only on an Approved appointment that has started. Use it: the Client sees Completed and gets a notification.
11. After each event above, the other person's bell counter increases by one.
12. Overlap query plan (manual, because a plan on a tiny test table is not stable enough to assert in a test): in SQL Server Management Studio, switch on "Include Actual Execution Plan" and run the overlap query shape (a provider id, a start and an end) on an `Appointments` table with a few hundred rows. Confirm it seeks on `IX_Appointments_ProviderId_StartUtc_EndUtc`; a key lookup for `Status` is expected.
13. Open `docs/verify-encryption.sql` in SQL Server Management Studio. The `Appointments.ReasonEnc` rows show Base64 text, never the reason you typed.

## Security notes

- The reason is encrypted by `AppointmentService` through `EncryptionService` and decrypted only there. The controller takes neither `ApplicationDbContext` nor `IEncryptionService` (`AppointmentsController_DoesNotTakeDbContextOrEncryption`).
- Ownership: Client actions are matched on `ClientId`, provider actions on `ProviderId`. A missing appointment and someone else's give the same Access Denied response.
- Anti-forgery: every POST form carries the token and the global `AutoValidateAntiforgeryToken` filter checks it.
- The Administrator is excluded from the whole controller (BR-08) and sees only counts on the dashboard.
- Notes, reasons and names are written by Razor with encoding. There is no `Html.Raw` on user data.

## Known limitations and questions for the team

a. `UpdateAsync` reads the appointment before it opens the Serializable transaction, so a very unlikely race could move an appointment that was cancelled a moment earlier. The overlap guarantee itself is not affected.
b. Only save errors and SQL Server deadlocks (error 1205) become the friendly "Please try again" message. Lock or command timeouts would show the generic error page.
c. A Pending request whose time has passed is hidden from the provider queue but stays Pending in the Client's Past list. There is no auto-expiry (the SRS is silent).
d. The provider dropdown lists every active Trainer. The SRS does not say whether a Client may book only an assigned Trainer. Question for the team.
e. D1, D2 and D3 are team decisions that are not written in the SRS. Suggested sentences to add:
   - REQ-FUNC-6.4: "The system shall also refuse a new appointment request that overlaps an Approved appointment of the same provider."
   - REQ-FUNC-6.3: "A provider may mark an Approved appointment as Completed only after its start time."
   - REQ-FUNC-6.6: "An Approved appointment whose end time has passed shall remain on the provider's agenda until the provider marks it Completed."
f. Times use the server's local time zone. The appointment lists are not paginated.
g. There is no row version, so two simultaneous changes to the same appointment (for example a Client cancel at the same moment as a provider approve) are last-write-wins. The overlap guarantee itself is not affected.
h. The three dashboards now read live data, including the Client's next appointments and the Trainer's pending requests (see [dashboards-verification.md](dashboards-verification.md)). The seeded demo data holds one appointment in every status.
