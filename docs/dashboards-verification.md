# Dashboards verification (Administrator, Client, Trainer)

This file maps each dashboard sub-task to its requirement and business-rule ids, the files that implement it, the tests that cover it and the SRS Gherkin scenarios. Anything without an automated test is marked **manual**. Test names are the MSTest method names; the class is given once per group.

Conventions used by all three dashboards:

- Controller -> Service -> `ApplicationDbContext`. `DashboardController`, `AdminUsersController`, `TrainerController` and `FeedbackController` take services only (`LayeringGuardTests`).
- "Today" is the local date from the injected `TimeProvider`; times are stored in UTC and shown in local time (SRS Section 6).
- Counts and charts are computed in SQL (REQ-NF-PERF-1.3). The Administrator never receives an individual workout, meal, measurement, feedback or appointment reason (BR-08).

## 1. Administrator

### 1.1 KPI overview (REQ-FUNC-4.1, 4.2; BR-08; REQ-NF-PERF-1.1, 1.3)

- **Files:** `Services/ReportService.cs` (`GetAdminOverviewAsync`, `AdminOverviewDto`), `Services/DashboardService.cs` (`GetAdminAsync`), `Controllers/DashboardController.cs` (`Admin`), `ViewModels/AdminKpiViewModel.cs`, `Views/Dashboard/Admin.cshtml`.
- **Tests:** `AdminOverviewTests` (`RoleCounts_CountOnlyActiveAccounts_AndDeactivatedIsSeparate`, `ActiveUsers7Days_BoundaryIsInclusive_NullAndDeactivatedNeverCount`, `AppointmentsByStatus_HasAllFiveStatuses_ZeroFilled_InEnumOrder`, `LogsThisWeek_CountsPerDayAndType_AcrossClients_ExcludingOtherWeeks`, `Overview_IsNullForEveryoneButTheAdministrator`, `AdminOverviewDto_ExposesOnlyCountsAndLabels`, `Overview_SendsOnlyCountedOrGroupedSql_AndNeverReadsEntriesOrPersonalColumns`); `AdminDashboardTests` (`Admin_ShowsAggregateKpiCards_AndNoIndividualEntries`, `Admin_ShowsRealData_NotTheOldSample_AndTheDeactivatedFigure`, `Admin_HasQuickLinksToTheUserListAndReports`, `Admin_NonAdministrator_IsSentToAccessDenied`, `Admin_Anonymous_RedirectsToLogin`); `DashboardCardsTests.NoSampleDataIsLeftInTheApp`.
- **Gherkin (BR-08):** "Given the system has 5 Clients and 2 Trainers, when the Administrator opens the dashboard, then the counts by role are shown and no individual workout or meal entries are displayed." -> `AdminDashboardTests.Admin_With5ClientsAnd2Trainers_ShowsRoleCounts_AndNoWorkoutOrMealText`.
- **Manual:** the look of the bar and ring charts.

### 1.2 User list: search, filter, pagination (REQ-FUNC-4.4; REQ-NF-PERF-1.2)

- **Files:** `Services/AdminUserService.cs` (`GetPageAsync`, `NormalizeFilters`, `GetListAsync`), `Controllers/AdminUsersController.cs` (`Index`), `ViewModels/AdminUserViewModels.cs`, `Views/AdminUsers/Index.cshtml`.
- **Tests:** `AdminUserListTests` (`Page1_HasTenRows_OrderedByFullName`, `SameName_IsOrderedByIdSoPagesNeverOverlap`, `Search_MatchesNameOrEmail_CaseInsensitive_AsContains`, `Search_TreatsPercentAndQuotesAsPlainText`, `StatusFilter_And_CombinedFilters`, `StatusFilter_StillAcceptsTheOldInactiveValue_AsDeactivated`, `PageBelowOne_IsClampedToOne`, `PageBeyondLast_IsClampedToLast`, `InvalidRoleOrStatus_IsIgnored_NoThrow`, `EmptyResult_HasOnePage_NoRows`, `Rows_CarryAccountDetails_...`, `GetPage_SendsOneCountAndOneOffsetFetchQuery_WithNoWideColumns`, `GetPage_NeverQueriesWorkoutMealOrMeasurementTables`, `AdminUserRow_ExposesAccountDetailsOnly`); `AdminUsersWebTests` (`List_ShowsAccountDetails_ButNeverWorkoutMealOrMeasurementData`, `List_InvalidQueryValues_DoNotThrow`, `List_NoMatch_ShowsAnEmptyStateMessage`, `List_PagerLinksKeepTheFilters`, `List_UsesTheWordDeactivated_NeverInactive`).
- **Gherkin:** "Given 25 users exist, when the Administrator opens page 2 filtered by role Client, then only Client rows of that page are shown." -> `AdminUserListTests.Page2_FilteredByClient_ShowsOnlyClientRowsOfThatPage`.

### 1.3 Deactivate, reactivate, assign, reassign, unassign (REQ-FUNC-4.3, 4.5; BR-09; REQ-NF-RELY-5.4, 5.5)

- **Files:** `Services/AdminUserService.cs` (`DeactivateAsync`, `ReactivateAsync`, `AssignAsync`, `UnassignAsync`, `CreateStaffAsync`), `Controllers/AdminUsersController.cs`, `Views/AdminUsers/Index.cshtml`, `Services/ActiveUserValidator.cs` (signs a deactivated user out on the next request).
- **Tests:** `AdminUserStatusTests` (flag flips and history is kept, repeat is a no-op, unknown id, self and last-Administrator guards, audit failure rolls back); `AdminUserAssignmentTests` (assign, reassign, unassign notify the right people and write one audit row; refused cases; `Notifications_ContainNoHealthData`; atomicity when a notification, the audit row or the save fails); `AdminUsersWebTests` (forms, 404, anti-forgery, role refusal); `ManageAndAdminUsersTests` (staff creation); `AuthorizationConventionTests.AdminUsersController_IsAdministratorOnly_AndEveryPostIsForgeryProtected`.
- **Gherkin:** "Given the Administrator deactivated Client A, when Client A submits valid credentials, then login is refused with the generic message." -> `AdminUsersWebTests.DeactivatedClient_LoginIsRefused_WithTheSameResponseAsAnUnknownEmail`; also `SignedInUser_DeactivatedByTheAdministrator_IsRejectedOnTheNextRequest` and `ReactivatedUser_CanLogInAgain`.
- **Manual:** the browser confirmation box (`window.confirm`) text on Deactivate, Reactivate and Unassign.

### 1.4 Activity log (REQ-FUNC-4.6)

- **Files:** `Services/AuditService.cs` (`GetLatestAsync`), `Services/IAuditService.cs` (`AuditEntryDto`), `ViewModels/AdminKpiViewModel.cs` (`ActivityLabels`), `Views/Dashboard/Admin.cshtml`.
- **Tests:** `AuditLatestTests` (`With60Rows_ReturnsExactly50_NewestFirst`, `EqualTimes_AreOrderedByIdDescending`, `RowWithoutAUser_HasNoActorAtAll`, `CountAbove100_IsCappedAt100`, `CountBelowOne_IsRejected`, `AuditEntryDto_CarriesNoDetailAndNoIds`, `GetLatest_AppliesOrderAndTakeInSql_WithANarrowProjection`); `AdminDashboardTests` (`Activity_ShowsAnonymousForUnknownAccounts_AndNeverTheTypedEmailOrDetail`, `Activity_HtmlInANameIsEncoded`, `Activity_UnknownActionFallsBackToTheRawName_AndEmptyStateIsShownWhenNone`); `SecuritySweepTests.AdminDashboard_NeverShowsAuditDetail_EvenIfItHoldsAMessageBody`; `DashboardCardsTests.ActivityLabels_MapKnownActions_AndFallBackToTheRawName`.
- **Gherkin:** "Given a user logs in, when the dashboard loads, then an AuditLogs row exists with user, action and timestamp and it appears in the latest list." -> `AdminDashboardTests.Login_WritesAnAuditRow_AndItAppearsInRecentActivity`.

## 2. Client

### 2.1 View model and controller action (REQ-FUNC-2.1; BR-02)

- **Files:** `ViewModels/ClientDashboardViewModel.cs`, `Services/DashboardService.cs` (`GetClientAsync`; the Client is `IAccessScopeService.UserId`, never a request value), `Controllers/DashboardController.cs` (`Client`), `Views/Dashboard/Client.cshtml`.
- **Tests:** `ClientDashboardServiceTests` (`GetClientAsync_IsNullForEveryoneButAClient`, `GetClientAsync_ForAClientWithNoRowsAtAll_Works`, `Dashboard_SumsInSql_TakesInSql_AndNeverReadsUnneededEncryptedColumns`); `ClientDashboardWebTests` (`Dashboard_RendersTiles_Chart_QuickLinks_AndNoSampleLeftovers`, `Dashboard_WithNothingYet_ShowsEveryEmptyState_AndNoZeroWeight`, `Dashboard_TrainerAndAdministrator_AreRefused`, `Dashboard_Anonymous_IsSentToLogin`); `DashboardCardsTests.Client_ShowsRequiredCards_AndAtMostFiveAppointments`.
- **Gherkin (BR-02):** "Given Client A has 2 approved future appointments and Client B has 3, when Client A opens the dashboard, then exactly 2 appointments are listed." -> `ClientDashboardServiceTests.Appointments_ListOnlyTheClientsOwn` and `ClientDashboardWebTests.Dashboard_ShowsOnlyTheSignedInClientsData`.

### 2.2 Summary tiles (REQ-FUNC-2.2, 2.3; Appendix C.2; BR-06)

- **Files:** `Services/ProgressService.cs` (`GetDashboardTilesAsync`).
- **Tests:** `ClientDashboardServiceTests` (`CaloriesBurned_WindowIsTodayAndThePrevious6Days`, `CaloriesToday_SumsTodaysMealsLinkedOrNot_IgnoringOtherDays`, `CalorieTarget_PrefersAnActivePlan_ThenTheOneThatStartedLast`, `NoDietPlan_MeansNoTarget_AndNoMeals`, `NoMeasurement_LeavesTheWeightAndBmiTilesEmpty`, `WeightChange_IsLastMinusFirstInThe30DayWindow_AndNullForASinglePoint`).
- **Gherkin:** "Given a Client logged 70 kg and 175 cm and burned 300 kcal yesterday, when the dashboard loads, then the tiles show BMI 22.9 Normal and 300 kcal burned in the last 7 days." -> `ClientDashboardServiceTests.Tiles_70kg175cm_And300kcalYesterday_ShowBmi22Point9Normal_And300Burned`.

### 2.3 Today's plan and upcoming appointments (REQ-FUNC-2.3, 2.4, 5.9; Appendix C.3)

- **Files:** `Services/PlanService.cs` (`GetTodaysPlanAsync`), `Services/AppointmentService.cs` (`GetNextAppointmentsAsync`), `Services/LogService.cs` (`PrefillWorkoutAsync`, `PrefillMealAsync`), `Controllers/WorkoutLogsController.cs` and `Controllers/MealLogsController.cs` (`Create`).
- **Tests:** `ClientDashboardServiceTests` (`TodaysWorkout_HasOnlyTodaysWeekday_OfActiveCoveringPlans_OfThisClient`, `Done_OnlyWhenALinkedLogDatedTodayExists`, `Meals_ListEveryItemOfTheActivePlan_WithTheLoggedFlagFromTodaysLinkedLog`, `RestDay_IsAPlanWithNoItemToday_AndNoPlanIsDifferent`, `Appointments_ShowTheNextFiveInTimeOrder`, `Appointments_ExcludeRejectedCancelledCompletedAndEnded`); `ClientDashboardWebTests` (`Dashboard_TodaysPlan_HasLogLinksWithItemIds_AndATickForDoneItems`, `Dashboard_WithSevenFutureAppointments_ListsOnlyTheNextFive`, `WorkoutCreate_WithAnOfferedItem_PrefillsAndPreselectsIt`, `WorkoutCreate_WithSomeoneElsesExpiredOrUnknownItem_GivesTheBlankForm_WithNoError`, `MealCreate_WithAnOfferedItem_PrefillsTypeDescriptionAndCalories`, `MealCreate_WithSomeoneElsesOrUnknownItem_GivesTheBlankForm`, `Create_WithAnItemId_StillRefusesNonClients`).
- **Gherkin (REQ-FUNC-2.4):** "Given a Client has 7 future appointments, when the dashboard loads, then only the next 5 are listed in time order." -> `ClientDashboardServiceTests.Appointments_ShowTheNextFiveInTimeOrder`.

### 2.4 Notifications and feedback (REQ-FUNC-2.5, 8.2; REQ-NF-SEC-3.3)

- **Files:** `Services/NotificationService.cs` (`GetRecentAsync`), `Services/FeedbackService.cs` (`GetLatestForClientAsync`).
- **Tests:** `ClientDashboardServiceTests` (`Notifications_UnreadCountIsExact_AndTheLatestThreeAreNewestFirst`, `Feedback_WithCorruptedCiphertext_IsNeutral_LogsAnError_AndLeaksNothing`); `ClientDashboardWebTests` (`Dashboard_Notifications_ShowTheUnreadCountAndTheLatestThree_Encoded_WithALink`, `Dashboard_Feedback_IsDecrypted_WithTheTrainersName_AndHtmlIsEncoded`, `Dashboard_CorruptedFeedback_StillRenders200_WithANeutralMessage_AndLogsAnError`).
- **Gherkin (REQ-FUNC-2.5):** "Given a Trainer sent feedback to a Client, when the Client opens the dashboard, then the most recent feedback message is shown." -> `ClientDashboardServiceTests.Feedback_IsTheNewestMessage_Decrypted_WithTheTrainersName` and the end-to-end `TrainerClientWebTests.Feedback_EndToEnd_StoresCiphertext_NotifiesTheClient_ShowsInHistoryAndOnTheClientDashboard`.

### 2.5 30-day weight chart (REQ-FUNC-2.6)

- **Files:** `wwwroot/js/client-dashboard.js` (Chart.js from `wwwroot/lib`, `textContent` only), `Views/Dashboard/Client.cshtml`, `Controllers/ProgressController.cs` (`WeightData`).
- **Tests:** `StaticAssetTests.ClientDashboardScript_Exists_AndIsReferencedByTheView_AndNeverUsesInnerHtml`; `SourceScanTests` (GET-only script allow-list); `ClientDashboardWebTests.Dashboard_RendersTiles_Chart_QuickLinks_AndNoSampleLeftovers`.
- **Gherkin (REQ-FUNC-2.6):** "Given a Client logged 3 weights in the last 30 days, the weight data returns 3 points in date order." -> `ClientDashboardWebTests.WeightData_With3WeightsInThe30Days_Returns3PointsInDateOrder`.
- **Manual:** the chart is really drawn, the empty-state message and the error message in a browser (the script is not run by any automated test).

## 3. Trainer

### 3.1 Assigned clients table with adherence (REQ-FUNC-3.1; Appendix C.3; BR-03, BR-09)

- **Files:** `Services/ProgressService.cs` (`GetAssignedClientSummariesAsync`, `GetAdherenceAsync`), `Services/DashboardService.cs` (`GetTrainerAsync`), `ViewModels/TrainerDashboardViewModel.cs` (`AdherenceLevels`: 80 and 50 thresholds, "Needs attention" below 60), `Views/Dashboard/Trainer.cshtml`.
- **Tests:** `TrainerDashboardServiceTests` (`Adherence_AnUnlinkedLog_DoesNotCount`, `Levels_UseTheThresholds_80_And_50`, `Levels_NoPlan_IsItsOwnNeutralLevel_NotAtRisk`, `NoPlan_IsShown_NotCountedAsAtRisk_AndLeftOutOfTheAverage`, `Average_IsNull_WhenNobodyHasAPlan`, `NeedsAttention_IsActiveClientsBelow60_LowestFirst`, `Table_HasOnlyThisTrainersClients_OrderedByName`, `Table_LatestWeightAndComputedBmi_ComeFromTheNewestMeasurement`, `Table_SameDayMeasurements_TheHigherIdWins`, `Table_LastActivity_...`, `Table_NoMeasurementAndNoLog_GivesNulls`, `Table_PlanTitle_IsTheNewestActivePlanCoveringToday`, `DeactivatedClient_StaysInTheTable_ButIsLeftOutOfEveryFigure`, `GetTrainerAsync_IsNullForEveryoneButATrainer`, `Summaries_ComeFromOneQuery_AndOnlyTheAdherenceCallsRunPerClient`); `TrainerDashboardWebTests` (`Dashboard_ListsOnlyAssignedClients_WithWeightBmiAndLastLog`, `Dashboard_WithNothing_ShowsEveryEmptyState`, `Dashboard_ClientWithNoMeasurementOrLog_ShowsDashesAndNoLogsYet`, `Dashboard_UserTextIsEncoded`, `Dashboard_DeactivatedClient_HasABadge_NoPlanShortcuts_AndStaysReachable`, `Dashboard_BothUrls_WorkForATrainer_AndRefuseOthers`); `DashboardCardsTests.Trainer_ShowsRequiredCards`; `AuditFixTests.TrainerDashboard_BothUrls_TrainerOk_AnonymousLogin_AdminDenied`.
- **Gherkin (Appendix C.3):** "Given a client had 4 planned items in 7 days and logged 3, the Trainer dashboard shows 75 percent." -> `TrainerDashboardServiceTests.Adherence_4PlannedItemsAnd3LinkedLogs_Is75Percent` and `TrainerDashboardWebTests.Dashboard_ShowsSeventyFivePercent_ForFourPlannedAndThreeLogged`.

### 3.2 Assigned-client-only access (REQ-FUNC-3.2; BR-03; REQ-NF-SEC-3.5)

- **Files:** `Controllers/TrainerController.cs`, `Services/TrainerClientService.cs` (ownership check first), `Services/AccessScopeService.cs` (`CanAccessClientAsync`), `Controllers/WorkoutPlansController.cs` and `Controllers/DietPlansController.cs` (`Create` GET checks `PlanService.CanPlanForAsync`).
- **Tests:** `TrainerDashboardWebTests` (`ClientPage_Assigned_Is200_AndShowsThatClientsData`, `ClientPage_AfterTheAdministratorReassignsTheClientAway_TheTrainerIsDeniedAtOnce`, `ClientPage_NonTrainers_AreRefused`, `ClientPage_Anonymous_IsSentToLogin`, `PlanCreate_ForAnAssignedActiveClient_IsOk_WithTheClientPreselected`, `PlanCreate_ForUnassignedInactiveOrUnknownClients_Is403`, `PlanCreate_WithoutAClientId_WorksAsBefore`); `TrainerClientWebTests` (`Unassigned_AndUnknownClients_GetTheSame403_OnEveryRoute_WithNoAuditRowAndNoFeedbackRow`, `ClientsAndAdministrators_GetA403_OnEveryNewRoute`, `Anonymous_IsSentToLogin_OnEveryNewRoute`); `SecuritySweepTests` (all); `AuthorizationSweepTests`; `AuthorizationConventionTests.TrainerClientControllers_AreTrainerOnly_AndEveryPostIsForgeryProtected`.
- **Gherkin (BR-03):** "Given Client C is not assigned to Trainer T, when T requests /Trainer/Client/C, then access is denied (403 Access Denied)." -> `TrainerDashboardWebTests.ClientPage_Unassigned_MissingOrNotAClient_AreAllTheSame403`.

### 3.3 Client detail page (REQ-FUNC-3.3; REQ-NF-SEC-3.10; BR-03, BR-09)

- **Files:** `Services/TrainerClientService.cs` (`GetDetailAsync`), `Controllers/TrainerController.cs` (`Client`, `WeightData`, `WeeklyCaloriesData`, `DailyCaloriesData`), `Views/Trainer/Client.cshtml`, `ViewModels/TrainerClientViewModels.cs`, `wwwroot/js/progress.js` (reused through the same element ids and `data-` URLs).
- **Tests:** `TrainerClientServiceTests` (`AssignedClient_WritesExactlyOneTrainerViewedClientRow_WithUserClientAndTime`, `EachPageLoad_IsOneRow_ButPagingWithinAVisitAddsNone`, `ADeepLinkToPageTwo_WithNoRecentVisit_IsStillAudited`, `AFreshVisitAfterTheVisitWindow_IsAuditedAgain`, `WhenTheAuditWriteFails_NoClientDataIsReturned`, `Logs_AreNewestFirst_TenPerPage_WithIndependentPages`, `NotesBloodPressureAndHeartRate_AreDecrypted_AndUnreadableValuesSayUnavailable`, `ADeactivatedAssignedClient_IsViewable_ButHasNoPlanShortcuts`, `Detail_PagesInSql_AndReadsNothingElse`); `TrainerClientWebTests` (`Page_ShowsTheClientsData_ReadOnly_WithTheFeedbackCard_AndOneAuditRowPerLoad`, `Paging_AndJsonFeeds_AddNoAuditRows`, `Page_EncodesUserText_AndShowsUnavailableForUnreadableNotes`, `Page_HasTheChartMarkup_AndTheLocalChartScripts_AndNoHtmlRaw`, `WeightData_AcceptsOnly30_90_365_AndReturnsOnlyThisClientsRows`, `WeeklyAndDailyFeeds_ValidateTheirRanges_AndReturnShapesTheScriptReads`, `TheComingSoonPlaceholder_IsGone_AndNothingReferencesIt`).
- **Manual:** charts are drawn, the 30/90/365 range buttons work, pager links keep the other lists' pages, the layout.

### 3.4 Feedback form and FeedbackController (REQ-FUNC-3.4, 8.2; REQ-NF-SEC-3.3; REQ-NF-RELY-5.4, 5.5)

- **Files:** `Controllers/FeedbackController.cs`, `Services/FeedbackService.cs` (`SendAsync`, `GetHistoryAsync`), `Services/EncryptionExtensions.cs` (`TryDecrypt`), `ViewModels/TrainerClientViewModels.cs` (`SendFeedbackViewModel`), `Views/Trainer/Client.cshtml` (`#feedback`).
- **Tests:** `FeedbackSendTests` (`Send_StoresCiphertext_NotifiesTheClient_AndWritesAnAuditRowWithoutTheMessage`, `Send_TrimsTheMessage`, `Send_ExactlyOneThousandCharacters_IsAccepted`, `Send_ToADeactivatedAssignedClient_IsAllowed_BecauseHistoryIsKept`, `Send_EmptyOrWhitespace_IsInvalid_...`, `Send_1001Characters_IsInvalid_...`, `Send_ToAnUnassignedOrUnknownClient_IsForbidden_...`, `Send_ByAnotherTrainer_OrByNonTrainers_IsForbidden`, `WhenTheNotificationFails_NoFeedbackRowRemains_...`, `WhenTheFeedbackInsertFails_NoNotificationRemains`, `WhenTheAuditRowFails_NeitherTheFeedbackNorTheNotificationRemains`); `TrainerClientWebTests` (`Feedback_EndToEnd_...`, `Feedback_EmptyOrWhitespace_RedirectsBackWithAnError_AndSavesNothing`, `Feedback_1001Characters_IsRejected_TheDraftIsKept_And1000IsAccepted`, `Feedback_1000CharactersPlusSurroundingSpaces_IsAccepted_ThroughTheRealPost`, `Feedback_WithoutAnAntiforgeryToken_IsRejected`, `Feedback_TheClientComesFromTheRoute_NotFromTheBody`, `SendFeedbackViewModel_HasNoLengthAttribute_BecauseTheServiceDecides`); `LayeringGuardTests.FeedbackController_TakesOnlyFeedbackService`.
- **Gherkin (REQ-FUNC-3.4):** "Given a Trainer submits feedback for an assigned Client, when saved, then the row is stored encrypted with a timestamp and the Client gets an alert." -> `FeedbackSendTests.Send_StoresCiphertext_NotifiesTheClient_AndWritesAnAuditRowWithoutTheMessage`.
- **Design note:** a rejected form redirects back to `#feedback` with the error and the entered text in TempData (Post-Redirect-Get). The POST never renders client data, so no second audited render is needed.

### 3.5 Pending requests panel and plan shortcuts (REQ-FUNC-3.5, 3.6)

- **Files:** `Services/AppointmentService.cs` (`GetPendingRequestsAsync`), `Views/Dashboard/Trainer.cshtml` (forms post to the existing `AppointmentsController.Approve` and `Reject`).
- **Tests:** `TrainerDashboardServiceTests` (`Pending_ExcludesEndedAndOtherProvidersAndOtherStatuses`, `Pending_TheCountCoversAll_WhileTheListShowsTheNextFiveSoonestFirst`, `Pending_ListsRequestsEvenFromAClientWhoIsNotAssigned`, `PendingQuery_UsesTopAndNeverReadsTheReason`); `TrainerDashboardWebTests` (`Dashboard_ListShowsFive_WhileTheCountCoversAll`, `Dashboard_DeactivatedClient_HasABadge_NoPlanShortcuts_AndStaysReachable` for the shortcut links).
- **Gherkin (REQ-FUNC-3.6):** "Given a Trainer has 2 Pending and 1 Approved appointment, when the dashboard loads, then the pending count shows 2." -> `TrainerDashboardServiceTests.Pending_2PendingAnd1Approved_CountsTwo` and `TrainerDashboardWebTests.Dashboard_2PendingAnd1Approved_ShowsCountTwo_WithApproveAndRejectForms`.
- **Not duplicated:** the conflict message after a conflicting approval is covered by the existing Appointment tests (`AppointmentActionTests`, `AppointmentConcurrencyTests`).
- **Manual:** clicking Approve and Reject lands on `/Appointments` with the result message; the Reject confirmation box.

## 4. Cross-cutting checks

| Check | Tests |
| ----- | ----- |
| BR-02, BR-03, BR-08 across every GET route, as every caller (sentinel text in every kind of private record) | `SecuritySweepTests.EveryRoute_ForEveryCaller_NeverShowsDataTheCallerMayNotSee`, `TheSweepCanSeeSentinels_ForTheirOwner` (positive control), `PersonalDataRoutes_AreRefusedWithTheUniform403_WhenTheCallerIsNotTheOwner` |
| Every POST needs authorization (only the sign-in flow is anonymous) and the anti-forgery filter | `SecuritySweepTests.EveryPostAction_RequiresAuthorization_ExceptTheSignInFlow`, `TheGlobalAntiforgeryFilter_CoversEveryUnsafeRequest`, `SourceScanTests` |
| Seed is idempotent and shows every dashboard state | `DbSeederTests` (`Seed_RunTwice_ChangesNothingAndDoesNotThrow`, `Seed_ADatabaseSeededByTheOldSeed_GetsTheDemoExtrasOnce`, `Seed_ClientsShowMixedAdherence_AHighOneAndALowOne`, `Seed_AppointmentsCoverEveryStatus_FollowBr04AndBr05_AndAreEncrypted`, `Seed_FeedbackFromTaraToChris_IsEncrypted_WithMatchingUnreadAlerts_AndAuditRows`, `Seed_EveryEncryptedColumn_IsCiphertextThatDecrypts`) |
| Performance at the SRS dataset | `PerformanceTests` (opt-in, see below) |

### Audit coverage

| Writes an audit row | Action names |
| ------------------- | ------------ |
| Sign-in flow | `Register`, `Login`, `LoginFailed`, `LoginLockedOut`, `Logout` |
| Profile | `ChangePassword`, `ChangePasswordFailed`, `ReminderSettingsChanged` |
| Administrator | `AdminCreateUser`, `AdminDeactivateUser`, `AdminReactivateUser`, `AdminAssignTrainer`, `AdminReassignTrainer`, `AdminUnassignTrainer` |
| Trainer | `TrainerViewedClient` (client detail page), `TrainerSentFeedback` |
| Plans | create, update and archive of workout and diet plans (`PlanService`) |
| Appointments | provider and Client status changes (`AppointmentService`, for example `AppointmentApproved`) |

Sensitive actions that write **no** audit row (reported, not changed): creating an appointment request; the Client's own log create, edit and delete; marking notifications read; the Trainer's chart JSON feeds; the Trainer dashboard's per-client summary and the Trainer reports (they show client weight, adherence and activity).

## 5. Performance (REQ-NF-PERF-1.1 to 1.3)

SRS limits: dashboards under 2 s with 1,000 users and 50,000 log records (1.1); list pages under 500 ms (1.2); chart data under 500 ms (1.3).

Measured with the opt-in harness `PerformanceTests` on SQL Server LocalDB, developer machine, warm-up request first, median of 7 requests, through the real HTTP pipeline (test host). Dataset: 1,009 users, 50,100 log records, about 100,000 audit rows, 2,000 appointments.

| Page | Median ms | SQL commands per request |
| ---- | --------- | ------------------------ |
| Administrator dashboard | 140 | 14 |
| Client dashboard (heavy Client, about 500 logs) | 16 | 19 |
| Trainer dashboard (about 19 clients) | 72 | 76 |
| Trainer dashboard (100 clients) | 406 | 408 |
| Trainer client detail (heavy Client) | 17 | 22 |
| Trainer client detail, page 2 of all lists | 23 | 22 |
| Administrator user list, page 2 | 25 | 10 |
| Client weight chart feed (30 and 365 days) | 5 to 9 | 6 |
| `GetLatestAsync(50)` alone with 100,000 audit rows | 83 | 1 |

Findings:

- Every page is far inside its limit.
- The Trainer dashboard scales **per active client**: `GetAdherenceAsync` runs 4 queries for each active Client (about 4 per client plus about 8 fixed, including the reminder generation on each page load). It is fine at the seeded size and at 100 clients (406 ms). At roughly 450 to 500 clients assigned to one Trainer it would approach the 2 s limit; the SRS dataset averages about 19 clients per Trainer. A batched adherence query would remove it if that ever matters.
- An index on `AuditLogs (CreatedAt, Id)` is **not warranted**: the latest-50 query takes 83 ms with 100,000 rows and the whole Administrator dashboard 140 ms. No migration was added. If audit volume grows far beyond that, add the index through a migration.

Run the harness yourself (it builds the dataset in a throwaway database, about a minute; it is skipped otherwise):

```bash
HEALTHTRACK_PERF=1 dotnet test --filter "FullyQualifiedName~PerformanceTests"
```

## 6. Manual browser checklist

Start the app (`dotnet run --project HealthTrack.csproj --launch-profile https`) and sign in with the seeded accounts from the README (use a private window per role, or sign out between roles). Dates in the demo data are relative to the day of the first run; reset the database to refresh them.

**Administrator** (`admin@healthtrack.local`)

1. `/Dashboard/Admin`: role counts, a "Deactivated" figure of 1, appointments by status, logs this week, "Clients without a trainer" lists Uma Unassigned, "Recent activity" shows readable labels with no ids. No table of individual entries anywhere.
2. Click "Assign" next to Uma: you land on `/Admin/Users#unassigned-heading`. Choose Sam Trainer and press Assign; a green message appears. Sign in as `uma.client@healthtrack.local` later to see the alert.
3. `/Admin/Users`: search "dana", filter Role = Client and Status = Deactivated (Gus Gone shows a Deactivated badge and a Reactivate button). Press Deactivate on a user: the confirm box names the user. Your own row has a disabled Deactivate button.
4. Expect: the filters stay in the pager links; no page ever shows workout, meal or measurement text.

**Trainer** (`trainer@healthtrack.local`, Tara)

1. `/Dashboard/Trainer`: KPI cards, a table with Chris, Dana, Eli and Gus (Gus has a Deactivated badge and no plan icons). Dana shows high adherence, Eli low and appears under "Needs attention". Pending requests lists Chris, Dana and Eli with Approve and Reject.
2. Press Approve on a request: you land on `/Appointments` with a message. Press Reject: a confirm box names the client first.
3. Click View on Chris: the detail page opens. Expect logs with notes, blood pressure and heart rate in clear text, three charts, "Feedback history" with three messages. Use the page links of one list and check the other lists keep their page.
4. Write a feedback message and press Send: you return to `#feedback` with "Feedback sent." and the message in the history. Try an empty message: the red error appears and your text is kept.
5. Edit the address to `/Trainer/Client/anything` (or the id of Nia, Sam's Client, read from the database): the Access Denied page appears, the same for a missing id and for an unassigned Client.

**Client** (`client@healthtrack.local`, Chris)

1. `/Dashboard/Client`: tiles with weight, BMI, calories burned and today, today's plan (two meals ticked, the rest with "Log" buttons that open the form pre-filled), next appointments, unread notifications (at least the two feedback alerts), the latest feedback and the 30-day weight chart.
2. Click a "Log" button: the form opens with the plan item selected. Save it and return: the item is ticked.
3. Open `/Notifications`: the feedback alert is there. After the Trainer sends new feedback it appears here and on the dashboard.
4. Expect: no other Client's name, weight or message anywhere.

**Other demo accounts:** `sam.trainer@healthtrack.local` sees only Nia on the dashboard; `gus.client@healthtrack.local` cannot sign in (generic "Invalid email or password.").

## 7. Known limits

- The Trainer chart JSON feeds (`WeightData`, `WeeklyCaloriesData`, `DailyCaloriesData`) are scope-guarded but not audited.
- A request for page 2 or later of a client detail list is audited only when no view by that Trainer for that Client exists in the previous 30 minutes; the page load itself is always audited. This was left as designed.
- The Trainer dashboard's per-client summary and the Trainer reports are not audited (see the audit coverage table).
- The feedback history on the client detail page shows the latest 20 messages.
- The meal log has no macro or notes columns in the schema (Appendix B), so the Trainer's meal table shows date, meal type, description and calories only.
- `LogService` and `PlanLinks` still use `DateTime.Today`; the dashboards use the injected `TimeProvider`. They agree in production; tests that touch the log forms seed relative to the real date.
- The Trainer dashboard runs 4 adherence queries per active Client (see Performance).
- The demo seed is created once, relative to the day of the first run, and is written in every environment (the application already migrates and seeds at every start, by design, for the Viva).
- Chart drawing, layout and the browser confirmation boxes were not checked by an automated test (marked **manual** above).
