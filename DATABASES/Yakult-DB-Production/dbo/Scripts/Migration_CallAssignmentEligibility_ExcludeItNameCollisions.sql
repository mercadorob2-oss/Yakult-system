/*
    Migration_CallAssignmentEligibility_ExcludeItNameCollisions.sql

    Purpose
    -------
    Stopgap for desktop clients still running the old Call Monitoring build.
    The old build picks the IT department by taking the alphabetically first
    active department whose name contains the letters "IT". That resolves to
    "Audit Department" before "Information Technology".

    Once those collision departments have active user accounts, the old
    client's candidate query returns their staff and never reaches its
    Information Technology fallback. This script marks the staff of every
    non-IT department whose name contains "IT" as not assignable, so the old
    client's query returns zero rows and falls back to its correct IT query.

    Durable fix
    -----------
    Update the desktop app. The fixed build resolves "Information Technology"
    with token-based scoring and treats IT department membership as the
    assignment baseline. This script is only a bridge for un-updated clients.

    Idempotence
    -----------
    Missing rows are inserted with IsAssignmentEligible = 0 and
    IsEscalationEligible = 0. Existing rows for these employees are forced to
    0. Safe to re-run; re-run it after adding employees to any of these
    departments until every client is updated.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('dbo.CallAssignmentEligibility', 'U') IS NULL
BEGIN
    PRINT 'dbo.CallAssignmentEligibility is not installed. Nothing to do.';
    RETURN;
END;

IF OBJECT_ID('dbo.Employee', 'U') IS NULL OR OBJECT_ID('dbo.Department', 'U') IS NULL
BEGIN
    PRINT 'dbo.Employee or dbo.Department is missing. Nothing to do.';
    RETURN;
END;

IF NOT EXISTS (
    SELECT 1
    FROM dbo.Department
    WHERE LTRIM(RTRIM(Name)) = 'Information Technology'
)
BEGIN
    PRINT 'Information Technology department was not found. Script aborted.';
    RETURN;
END;

BEGIN TRANSACTION;

DECLARE @Inserted INT = 0;
DECLARE @Updated INT = 0;

/* Force any pre-existing setting for a collision-department employee to 0. */
UPDATE ae
SET IsAssignmentEligible = 0,
    IsEscalationEligible = 0,
    UpdatedAt = SYSUTCDATETIME()
FROM dbo.CallAssignmentEligibility ae
INNER JOIN dbo.Employee e ON e.EmpId = ae.EmpId
INNER JOIN dbo.Department d ON d.DeptId = e.DeptId
WHERE e.Active = 1
  AND UPPER(LTRIM(RTRIM(d.Name))) LIKE '%IT%'
  AND LTRIM(RTRIM(d.Name)) <> 'Information Technology'
  AND (ae.IsAssignmentEligible = 1 OR ae.IsEscalationEligible = 1);

SET @Updated = @@ROWCOUNT;

/* Add the opt-out for collision-department employees that have no row yet. */
INSERT INTO dbo.CallAssignmentEligibility (EmpId, IsAssignmentEligible, IsEscalationEligible)
SELECT e.EmpId, 0, 0
FROM dbo.Employee e
INNER JOIN dbo.Department d ON d.DeptId = e.DeptId
WHERE e.Active = 1
  AND UPPER(LTRIM(RTRIM(d.Name))) LIKE '%IT%'
  AND LTRIM(RTRIM(d.Name)) <> 'Information Technology'
  AND NOT EXISTS (
      SELECT 1
      FROM dbo.CallAssignmentEligibility ae
      WHERE ae.EmpId = e.EmpId
  );

SET @Inserted = @@ROWCOUNT;

COMMIT TRANSACTION;

PRINT 'Updated existing non-IT opt-out rows: ' + CAST(@Updated AS VARCHAR(10));
PRINT 'Inserted new non-IT opt-out rows: ' + CAST(@Inserted AS VARCHAR(10));

/*
    Verification: the eligible IT employees the old client now falls back to.
    The old client still applies its role/position filter on top of this list,
    so its dropdown can be a subset.
*/
SELECT
    e.EmpId,
    e.Name,
    e.Position,
    u.Name AS UserName
FROM dbo.Employee e
INNER JOIN dbo.Department d ON d.DeptId = e.DeptId
INNER JOIN dbo.[User] u ON u.EmpId = e.EmpId AND ISNULL(u.IsActive, 1) = 1
LEFT JOIN dbo.CallAssignmentEligibility ae ON ae.EmpId = e.EmpId
WHERE e.Active = 1
  AND LTRIM(RTRIM(d.Name)) = 'Information Technology'
  AND ISNULL(ae.IsAssignmentEligible, 1) = 1
ORDER BY e.Name;
