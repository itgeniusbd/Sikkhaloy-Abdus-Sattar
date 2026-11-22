/*
  Migration: AAP_Reference_School.CommissionSettled

  bit NOT NULL DEFAULT 0.

  When 1, the link is settled: RecordCommissionAsync / ApplyMissingCommissionAsync
  and FIX-Reference-Commission-Backfill.sql skip it. Signup and expiry dates are
  left unchanged. New AssignSchool / signup inserts omit this column, so they
  default to 0 and still earn commission inside the date window.

  Safe to run more than once.
  FIX-Arifuzzaman-Zero.sql also adds this column if it is missing.
*/

SET NOCOUNT ON;

IF COL_LENGTH(N'dbo.AAP_Reference_School', N'CommissionSettled') IS NULL
BEGIN
    ALTER TABLE dbo.AAP_Reference_School
        ADD CommissionSettled BIT NOT NULL
            CONSTRAINT DF_AAP_Reference_School_CommissionSettled DEFAULT (0);

    SELECT N'Added dbo.AAP_Reference_School.CommissionSettled' AS Status;
END
ELSE
BEGIN
    SELECT N'dbo.AAP_Reference_School.CommissionSettled already exists' AS Status;
END
