-- REQ-NF-SEC-3.3 manual check: run in SSMS against (localdb)\MSSQLLocalDB, database HealthTrack. Read-only.
-- Every non-NULL value below should look like Base64 gibberish (starts with random characters, no readable text).
-- Seeded rows (demo Client) already hold ciphertext in WorkoutLogs.NotesEnc, HealthMeasurements.BloodPressureEnc and
-- HeartRateEnc. Appointments.ReasonEnc and Feedback.MessageEnc have no seed rows and no UI/service yet, so create
-- an appointment (as Client) and a trainer feedback message in the UI once those screens exist, then re-run.
-- Weight and height are intentionally readable.

USE HealthTrack;

SELECT TOP (20) Id, ExerciseName, NotesEnc, LEN(NotesEnc) AS CipherLength FROM dbo.WorkoutLogs ORDER BY Id DESC;

SELECT TOP (20) Id, MeasuredOn, WeightKg, HeightCm, BloodPressureEnc, HeartRateEnc FROM dbo.HealthMeasurements ORDER BY Id DESC;

SELECT TOP (20) Id, StartUtc, Status, ReasonEnc FROM dbo.Appointments ORDER BY Id DESC;

SELECT TOP (20) Id, CreatedAt, MessageEnc FROM dbo.Feedback ORDER BY Id DESC;

-- Plaintext leak check: should return 0 rows (a stored value shorter than 40 chars cannot be nonce+tag+data Base64).
SELECT 'WorkoutLogs.NotesEnc' AS Col, Id FROM dbo.WorkoutLogs WHERE NotesEnc IS NOT NULL AND NotesEnc <> '' AND LEN(NotesEnc) < 40
UNION ALL SELECT 'HealthMeasurements.BloodPressureEnc', Id FROM dbo.HealthMeasurements WHERE BloodPressureEnc IS NOT NULL AND BloodPressureEnc <> '' AND LEN(BloodPressureEnc) < 40
UNION ALL SELECT 'HealthMeasurements.HeartRateEnc', Id FROM dbo.HealthMeasurements WHERE HeartRateEnc IS NOT NULL AND HeartRateEnc <> '' AND LEN(HeartRateEnc) < 40
UNION ALL SELECT 'Appointments.ReasonEnc', Id FROM dbo.Appointments WHERE ReasonEnc <> '' AND LEN(ReasonEnc) < 40
UNION ALL SELECT 'Feedback.MessageEnc', Id FROM dbo.Feedback WHERE MessageEnc <> '' AND LEN(MessageEnc) < 40;
