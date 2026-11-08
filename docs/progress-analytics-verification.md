# Component 7: Progress tracking and analytics, verification

Traceability from the SRS (Section 3, REQ-FUNC-7.1 to 7.8) to code and tests. All test names exist in `HealthTrack.Tests`
(`Services/ProgressServiceQueryTests.cs`, `Services/ProgressServiceTests.cs`, `Services/ReportServiceQueryTests.cs`,
`Services/ReportServiceTests.cs`, `Services/ReportPeriodTests.cs`, `Web/ProgressPageTests.cs`, `Web/ReportsPageTests.cs`).

## Traceability

| Requirement | Implemented in | Tests | Status | Notes |
| --- | --- | --- | --- | --- |
| REQ-FUNC-7.1 weight trend, 30/90/365 days | `ProgressService.GetWeightTrendAsync`; `ProgressController.WeightData`; `Views/Progress/Index.cshtml`, `wwwroot/js/progress.js` | `GetWeightTrend_90Days_ReturnsOnlyLast90DaysInDateOrder`, `GetWeightTrend_DaysNot30_90Or365_Throws`, `GivenDataOver120Days_WhenWeightDataFor90Days_ThenOnlyLast90DaysOldestFirstWithCategories`, `GivenInvalidDays_WhenWeightData_ThenBadRequestWithError` | Done | Data, validation and page are tested; the chart drawing itself (Chart.js in a browser) has no automated test. |
| REQ-FUNC-7.2 BMI calculated, trend, category | `HealthMeasurement.CalculateBmi`; `ProgressService.GetBmiCategory`, `GetCurrentBmiAsync`; BMI card in `Views/Progress/Index.cshtml` | `CalculateBmi_70kgAt175cm_Is22Point9AndNormal`, `GetBmiCategory_Boundaries_ReturnExpectedCategory`, `MeasurementBmi_EqualsServiceCalculateBmi`, `GetCurrentBmi_NewestWinsEvenWhenOlderThan30Days`, `GivenMeasurement70kgAt175cm_WhenClientOpensProgress_ThenBmi22Point9AndNormalAreRendered`, `GivenOnlyA60DayOldMeasurement_WhenClientOpensProgress_ThenBmiIsStillShown` | Done | BMI is never typed or stored (BR-06). The trend is the BMI line of the weight chart. |
| REQ-FUNC-7.3 calories burned per week, consumed per day vs target | `ProgressService.GetWeeklyCaloriesAsync`, `GetDailyCalorieComparisonAsync`; `ProgressController.WeeklyCaloriesData`, `DailyCaloriesData` | `GetWeeklyCalories_TwoLogsInOneWeek_Sum500`, `GetWeeklyCalories_WindowSpanningNewYear_StaysChronological`, `GetDailyCalories_PlanCoversSomeDays_TargetOnlyThoseDays`, `GetDailyCalories_NoPlan_TargetIsNullNeverTwoThousand`, `GivenTwoLogsInOneWeek_WhenWeeklyCaloriesData_ThenThatWeekIs500`, `GivenPlanCoversSomeDays_WhenDailyCaloriesData_ThenTargetsAreNumbersOrNull` | Done | Chart drawing is not browser-tested. |
| REQ-FUNC-7.4 Trainer performance report | `ReportService.GetClientPerformanceAsync`; `ReportsController.Performance`; `Views/Reports/Performance.cshtml` | `GetClientPerformance_ListsOnlyTheTrainersAssignedClients_WithTheirFiguresForThePeriod`, `GetClientPerformance_WeightChange_IsLastMinusFirst_AndNullWithFewerThanTwoMeasurements`, `GetClientPerformance_Adherence_EqualsProgressServiceAndNoPlanIsNull`, `Performance_ListsOnlyTheSignedInTrainersClients` | Done | Adherence comes from `ProgressService.GetAdherenceAsync` (`GetAdherence_4Scheduled3Done_Is75Percent` and others). |
| REQ-FUNC-7.5 popular routines (exercises, plan types) | `ReportService.GetPopularRoutinesAsync`; `ReportsController.Routines`; `Views/Reports/Routines.cshtml`, `wwwroot/js/reports.js` | `GetPopularRoutines_RanksByCount_ThenByName_AndHonoursThePeriod`, `GetPopularRoutines_ReturnsAtMostTenExercises`, `GetPopularRoutines_TrainerCountsOnlyAssignedClients_AdministratorCountsAll_OthersGetNothing`, `GetPopularRoutines_PlanTypes_CountPlansOverlappingThePeriod_ScopedLikeTheExercises`, `AdministratorPages_WithActivity_ShowChartsAndNoEmptyMessage` | Done | |
| REQ-FUNC-7.6 engagement statistics | `ReportService.GetEngagementAsync`; `ReportsController.Engagement`; `Views/Reports/Engagement.cshtml` | `GetEngagement_ActiveUsers_CountDistinctLoginsPerMondayWeek`, `GetEngagement_AverageLogs_CountsOnlyActiveClientsOfThatWeek`, `GetEngagement_Trainers_ShowNamesIncludeZeroAndCountOnlyThePeriod`, `GetEngagement_OnlyAnAdministratorGetsData`, `AdministratorReports_ShowAggregatesOnly` | Done | |
| REQ-FUNC-7.7 filter by date range, CSV download | `ReportPeriod.Resolve`; `ReportsController` (`Performance`, `Routines`, `Engagement`, `ExportPerformanceCsv`, `ExportRoutinesCsv`, `ExportEngagementCsv`); `CsvWriter`; `ReportService.Generate*Csv` | `Resolve_NoDates_Is30DaysEndingToday`, `Resolve_367Days_IsAnError_And366DaysIsAccepted`, `EveryReportAction_ExceptIndex_AcceptsFromAndToAsNullableDates`, `ExportClientPerformanceCsv_ThreeRows_ReturnsHeaderAndThreeDataRecords`, `ExportClientPerformanceCsv_SpecialNames_RoundTripAndFormulaStartsAreGuarded`, `Csv_StartsWithUtf8BomAndUsesCrLf`, `Exports_ReturnCsvThatParsesToTheExpectedRecords`, `Exports_InvalidPeriods_Give400NotAnError`, `InvalidPeriod_Gives400WithAMessage_NotAnExceptionPage` | Done | Opening the files in Excel is a manual check. |
| REQ-FUNC-7.8 empty-state messages | `ProgressService` (empty lists), `progress.js`, report ViewModels `HasClients`/`HasActivity`/`HasData` and the three report views | `GetWeightTrend_NoRows_ReturnsEmptyList`, `GetWeeklyCalories_NoLogsInWindow_ReturnsEmptyList`, `GetDailyCalories_NoMealsInWindow_ReturnsEmptyListEvenWithAPlan`, `GivenNoMeasurements_WhenClientOpensProgress_ThenEmptyStateIsShown`, `Performance_TrainerWithoutClients_ShowsMessageAndNoExportLink`, `Performance_ClientWithoutActivity_ShowsMessageButKeepsTheTable`, `AdministratorPages_WithNoActivity_ShowMessagesNoChartAndNoExportLink` | Partial | Report pages are covered by the tests above. For /Progress the empty responses are tested, and `progress.js` was run once against hand-written stubs (Node, not a browser): with empty responses it showed the three empty messages, hid the chart boxes and created no chart. That run is not part of the test suite. Showing the messages in a real browser is still a manual check. |
| BR-03 Trainer sees only assigned Clients | `ReportService` (`IAccessScopeService.ScopeToCurrentUser`) | `GetClientPerformance_ListsOnlyTheTrainersAssignedClients_WithTheirFiguresForThePeriod`, `Performance_ListsOnlyTheSignedInTrainersClients` | Done | |
| BR-06 BMI computed, never typed | `HealthMeasurement.CalculateBmi` (single formula) | `CalculateBmi_MidpointRoundsAwayFromZero`, `MeasurementBmi_EqualsServiceCalculateBmi` | Done | The Progress page has no BMI input. |
| BR-08 Administrator sees aggregates only | `ReportService` role checks; `[Authorize(Roles = Trainer)]` on per-client actions | `GetClientPerformance_AdministratorClientAndAnonymous_GetNothing`, `AggregateReportDtos_ExposeNoIndividualOrEncryptedProperty`, `AdministratorReports_ShowAggregatesOnly`, `RoleMatrix_EveryReportUrl` | Done | |
| BR-09 deactivated users stay in history | `ReportService.GetClientPerformanceAsync` keeps deactivated assigned Clients | `GetClientPerformance_DeactivatedAssignedClient_IsStillListed` | Done | |
| REQ-NF-PERF-1.3 aggregate in the database | grouped queries in `ProgressService` and `ReportService` | `GetWeeklyCalories_SumsInSql_AndNeverSelectsNotes`, `GetDailyCalorieComparison_SumsMealsInSql`, `GetWeightTrend_FiltersOnClientWithAParameter_AndSkipsBloodPressureAndHeartRate`, `GetPopularRoutines_GroupsCountsAndLimitsRowsInSql`, `GetClientPerformance_AggregatesWorkoutsInSql`, `GetEngagement_AggregatesTheLogTablesInSql` (all in `QueryShapeTests`) | Done | The tests capture the SQL EF sends. Engagement reads logins with `SELECT DISTINCT` (one row per user and day) and the log tables with `GROUP BY`. There is still no timing test. |
| REQ-NF-SEC-3.5 server-side authorization | `[Authorize(Roles = ...)]` on `ProgressController` and `ReportsController`; ownership from the principal | `OnlyClientsCanUseProgress`, `RoleMatrix_EveryReportUrl`, `Exports_InvalidPeriods_Give400NotAnError` | Done | |
| REQ-NF-SEC-3.3 encrypted fields never read by Component 7 | all queries project plain columns only | `AllComponent7Methods_TogetherNeverTouchAnEncryptedColumn` (`QueryShapeTests`), `ReportPages_NeverSendSqlThatMentionsAnEncryptedColumn` | Done | No Component 7 command text mentions `NotesEnc`, `ReasonEnc`, `BloodPressureEnc`, `HeartRateEnc` or `MessageEnc`. |

## Interpretations and limits

- Adherence counts one occurrence per plan item and date (workout items on their weekday, diet items every day); archived plans count; future dates do not.
- Weeks start on Monday. Login times are UTC, so a login late on Sunday evening local time may fall in the next UTC week.
- Plan types are Workout and Diet plans whose dates overlap the report period.
- Appointments per trainer count all statuses whose start is inside the period.
- The engagement average uses the logs (workouts, meals, measurements) of Clients who logged in during that same week.
- Report pages and exports use the local date for the default 30-day period; the longest accepted period is 366 days.
- The Client dashboard is live and reuses `ProgressService` for its tiles and weight chart feed (see [dashboards-verification.md](dashboards-verification.md)).
- CSV files start with a UTF-8 byte order mark. Text cells that start with `=`, `+`, `-` or `@` get a leading single quote.
- Engagement counts logins from `AuditLog` rows with Action "Login", not from `ApplicationUser.LastLoginAt`: that column holds only the latest login, so it cannot give weekly counts.
- The Client charts use fixed windows: calories burned = the last 8 weeks, calories consumed = the last 14 days. Only the weight chart has a range selector (30, 90, 365 days), as REQ-FUNC-7.1 requires.
- The popular routines report shows at most 10 exercises. A report period is at most 366 days.
- The first and last engagement weeks can be partial, because events outside the chosen dates are ignored.
- Deactivated Clients stay in the Trainer performance report (BR-09) and are marked "Deactivated".
- Chart drawing and page appearance were not checked in a real browser. `progress.js` and `reports.js` were each run once against hand-written stubs in Node (a fake DOM, fake Chart and fake fetch); that run is not a browser test and is not part of the suite.

## Live data sources of the dashboards (Components 2 to 4)

The Client, Trainer and Administrator dashboards read live data; there is no sample file any more. Every `ProgressService` method takes the Client id and filters by it in SQL; the caller decides which ids are allowed (the signed-in Client, or the Trainer's assigned Clients).

| Method | Returns | Used by |
| --- | --- | --- |
| `ProgressService.GetCurrentBmiAsync(clientId)` | `CurrentBmiDto?` (MeasuredOn, WeightKg, HeightCm, Bmi, Category), null without measurements | Client tiles, Trainer client detail header |
| `ProgressService.GetWeightTrendAsync(clientId, 30)` | `List<WeightTrendDto>` (Date, Weight, Bmi, Category); the days must be 30, 90 or 365 | `/Progress/WeightData` (Client chart), `/Trainer/Client/{id}/WeightData`, the 30-day change tile |
| `ProgressService.GetWeeklyCaloriesAsync(clientId, weeks)` | `List<WeeklyCaloriesDto>` (WeekStart, WeekLabel, TotalCaloriesBurned), empty when there are no logs | Progress page, Trainer client detail chart |
| `ProgressService.GetDailyCalorieComparisonAsync(clientId, days)` | consumed calories per day against the diet target | Progress page, Trainer client detail chart |
| `ProgressService.GetAdherenceAsync(clientId, from, to)` | `AdherenceResult` (Scheduled, Done, Percentage?, Display) | Trainer dashboard (7 days, once per active Client), Trainer client detail header, Reports |
| `ProgressService.GetDashboardTilesAsync(clientId)` | `ClientTilesDto`: latest reading, 30-day change, calories burned over 7 days and today, calorie target | Client dashboard |
| `ProgressService.GetAssignedClientSummariesAsync(trainerId, today)` | one row per assigned Client (latest weight and computed BMI, last activity, active plan title, adherence) | Trainer dashboard |

BMI must always come from `HealthMeasurement.CalculateBmi` or `ProgressService` (BR-06); never store or type it.

## Manual verification log

None of these checks has been run by a person yet.

| Check | Who | Date | Result |
| --- | --- | --- | --- |
| Trainer Reports: filter dates, Performance and Routines CSV opened in Excel (names, signs, no formula prompt) | | | not yet run |
| Administrator: Routines and Engagement charts and CSV | | | not yet run |
| Administrator denied on /Reports/Performance | | | not yet run |
| Empty period shows the empty message on each report | | | not yet run |
| Client /Progress: charts, range buttons and empty messages | | | not yet run |
| App works with the network disabled | | | not yet run |
| Browser console free of errors on /Progress and /Reports pages | | | not yet run |

## Out of scope: pre-existing failing tests

These three fail on the branch before Component 7 work and belong to other components:

- `NoController_TakesIEncryptionService` (Appointments, Measurements and WorkoutLogs controllers use `IEncryptionService`).
- `PostViewModels_ExposeNoPrivilegedProperty` (`Id`/`ClientId` on plan and log ViewModels).
- `GivenOwnerTrainer_WhenTheyArchiveAPlan_ThenItIsInactiveButKept` (relative URI error in the plan archive test).
