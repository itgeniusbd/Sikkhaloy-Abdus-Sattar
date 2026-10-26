/* =====================================================================================================================
   Face attendance: per-school switch for the server-side auto-absent job (FaceAutoAbsentWorker in SyncApi).
   PREVIEW ONLY by default: @Apply = 0 prints what it would do, nothing changes. Set @Apply = 1 to run it.
   Optional: without this column the job treats every school with face attendance as ON.
   Turn one school off:  UPDATE dbo.Hybrid_Face_Setting SET AutoAbsent = 0 WHERE SchoolID = <id>;
   ===================================================================================================================== */
SET NOCOUNT ON;
DECLARE @Apply bit = 0;   -- 0 = preview, 1 = apply

IF OBJECT_ID(N'dbo.Hybrid_Face_Setting', N'U') IS NULL
BEGIN
    PRINT N'dbo.Hybrid_Face_Setting is missing: run Face_Attendance_Migration.sql first.';
END
ELSE IF COL_LENGTH(N'dbo.Hybrid_Face_Setting', N'AutoAbsent') IS NOT NULL
BEGIN
    PRINT N'Column dbo.Hybrid_Face_Setting.AutoAbsent already exists: nothing to do.';
END
ELSE IF @Apply = 0
BEGIN
    PRINT N'PREVIEW: would add dbo.Hybrid_Face_Setting.AutoAbsent bit NOT NULL DEFAULT (1). Set @Apply = 1 to run.';
END
ELSE
BEGIN
    EXEC (N'ALTER TABLE dbo.Hybrid_Face_Setting ADD AutoAbsent bit NOT NULL CONSTRAINT DF_Hybrid_Face_Setting_AutoAbsent DEFAULT (1)');
    PRINT N'Added dbo.Hybrid_Face_Setting.AutoAbsent (default 1 = auto-absent on).';
END
