/*
    Migration_AssetRequest_ManagerBeforeIT.sql

    Purpose
        Asset requests now follow this order:

            Requester -> department Supervisor -> Manager -> IT review -> Comptroller

        Requests that were already in flight under the old order (Supervisor -> IT -> Manager -> Comptroller)
        are moved to the new order:

        1. A request waiting at IT ('PendingIT') whose requester is not a Manager has not had the Manager's
           signature yet. Its status becomes 'PendingManager', so the Manager signs before IT.
           Requests from a Manager stay at 'PendingIT' (their Manager step is skipped).
        2. The Managers who can approve each moved request (department Managers and IT Managers) get the usual
           bell notification, so they know it is waiting. Set @NotifyManagers = 0 to skip this.
        3. The approval trail step numbers are swapped so the trail reads in the new order:
           IT 2 -> 3 and Manager 3 -> 2. The application finds trail rows by ApprovalRole, so this only
           changes the order they are displayed in.

        Requests already at 'PendingManager' whose IT review is signed stay where they are. The Manager signs
        and the request then goes to the Comptroller, because IT has already signed.

    Run it once, after the Request Portal and the Systems Portal with the new order are deployed.
    Until it runs, the Request Portal refuses an IT review of a request that has no Manager approval yet.
    Safe to run more than once: a second run changes nothing.
    @DryRun = 1 (the default) shows the counts and changes nothing.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

-- ==================== EDIT HERE ====================
DECLARE @DryRun BIT = 1;            -- 1 = preview only, 0 = apply
DECLARE @NotifyManagers BIT = 1;    -- 1 = bell notification to the Managers of each moved request, 0 = none
-- ================== END EDIT HERE ==================

IF OBJECT_ID('dbo.AssetRequest', 'U') IS NULL OR OBJECT_ID('dbo.AssetRequestApproval', 'U') IS NULL
BEGIN
    PRINT 'The asset request tables do not exist. Nothing to do.';
    RETURN;
END

IF OBJECT_ID('tempdb..#MovingToManager') IS NOT NULL DROP TABLE #MovingToManager;

-- Waiting at IT, requester is not a Manager, and no Manager signature yet.
-- The Manager test mirrors ManagerPositionPredicate in AssetRequestWebRepository.cs.
SELECT r.AssetRequestId
INTO #MovingToManager
FROM dbo.AssetRequest r
WHERE r.Status = 'PendingIT'
  AND NOT EXISTS (
        SELECT 1 FROM dbo.Employee e
        JOIN dbo.ApprovalRoleTitle art
          ON art.IsActive = 1 AND art.ApprovalRole = 'Manager'
         AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position)))
        WHERE e.EmpId = r.RequesterEmpId)
  AND NOT EXISTS (
        SELECT 1 FROM dbo.AssetRequestApproval a
        WHERE a.AssetRequestId = r.AssetRequestId
          AND a.ApprovalRole = 'Manager' AND a.Decision = 'Approved');

-- Preview: counts.
SELECT 'Requests to move from PendingIT to PendingManager' AS Item, COUNT(*) AS Rows FROM #MovingToManager
UNION ALL
SELECT 'IT trail rows to renumber (step 2 -> 3)', COUNT(*) FROM dbo.AssetRequestApproval WHERE ApprovalRole = 'IT' AND StepOrder = 2
UNION ALL
SELECT 'Manager trail rows to renumber (step 3 -> 2)', COUNT(*) FROM dbo.AssetRequestApproval WHERE ApprovalRole = 'Manager' AND StepOrder = 3;

IF @DryRun = 1
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @DryRun = 0 to apply.';
END
ELSE
BEGIN
    BEGIN TRAN;

    DECLARE @Moved INT, @ItRenumbered INT, @ManagerRenumbered INT, @Notified INT = 0;

    UPDATE r
    SET r.Status = 'PendingManager', r.ModifiedDate = SYSUTCDATETIME()
    FROM dbo.AssetRequest r
    JOIN #MovingToManager m ON m.AssetRequestId = r.AssetRequestId
    WHERE r.Status = 'PendingIT';
    SET @Moved = @@ROWCOUNT;
    PRINT 'Requests moved to PendingManager: ' + CAST(@Moved AS VARCHAR(10));

    -- Bell notification to the same people the application notifies at this step: Managers of the requester's
    -- company, branch and department, plus Managers of the IT department. The requester is never notified.
    IF @NotifyManagers = 1
    BEGIN
        INSERT INTO dbo.Notification (UserId, Title, Message, NotificationType, ReferenceId, PortalId)
        SELECT DISTINCT u.UserId,
               LEFT('Asset request ' + r.RequestNumber + ' needs your approval', 200),
               LEFT(COALESCE(req.Name, 'An employee') + ' requested: '
                    + COALESCE((SELECT TOP 1 i.RequestedDescription FROM dbo.AssetRequestItem i
                                WHERE i.AssetRequestId = r.AssetRequestId ORDER BY i.AssetRequestItemId), 'an asset')
                    + '. It is waiting for your approval.', 1000),
               'ASSET_PENDING_MANAGER', r.AssetRequestId,
               (SELECT PortalId FROM dbo.Portal WHERE PortalKey = 'RequesterPortal')
        FROM #MovingToManager m
        JOIN dbo.AssetRequest r ON r.AssetRequestId = m.AssetRequestId AND r.Status = 'PendingManager'
        LEFT JOIN dbo.Employee req ON req.EmpId = r.RequesterEmpId
        JOIN dbo.Employee e ON e.EmpId <> ISNULL(r.RequesterEmpId, 0)
        JOIN dbo.[User] u ON u.EmpId = e.EmpId
        LEFT JOIN dbo.Department d ON d.DeptId = e.DeptId
        WHERE ISNULL(u.IsActive, 1) = 1 AND ISNULL(e.Active, 1) = 1
          AND EXISTS (SELECT 1 FROM dbo.ApprovalRoleTitle art
                      WHERE art.IsActive = 1 AND art.ApprovalRole = 'Manager'
                        AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position))))
          AND ((e.ComId = r.ComId AND e.BranchId = r.BranchId AND e.DeptId = r.DepartmentId)
               OR d.Name LIKE '%Information Technology%' OR d.Name = 'IT' OR d.Name LIKE 'IT %')
          AND EXISTS (SELECT 1 FROM dbo.Portal WHERE PortalKey = 'RequesterPortal');
        SET @Notified = @@ROWCOUNT;
        PRINT 'Manager notifications created: ' + CAST(@Notified AS VARCHAR(10));
    END

    -- Step numbers are unique per request, so the IT rows go through a temporary number first.
    UPDATE dbo.AssetRequestApproval SET StepOrder = 99 WHERE ApprovalRole = 'IT' AND StepOrder = 2;
    SET @ItRenumbered = @@ROWCOUNT;
    UPDATE dbo.AssetRequestApproval SET StepOrder = 2  WHERE ApprovalRole = 'Manager' AND StepOrder = 3;
    SET @ManagerRenumbered = @@ROWCOUNT;
    UPDATE dbo.AssetRequestApproval SET StepOrder = 3  WHERE ApprovalRole = 'IT' AND StepOrder = 99;
    PRINT 'IT trail rows moved to step 3: ' + CAST(@ItRenumbered AS VARCHAR(10));
    PRINT 'Manager trail rows moved to step 2: ' + CAST(@ManagerRenumbered AS VARCHAR(10));

    -- Check: no IT row is left at the old step number.
    SELECT COUNT(*) AS ITRowsStillAtOldStep FROM dbo.AssetRequestApproval WHERE ApprovalRole = 'IT' AND StepOrder = 2;

    COMMIT TRAN;
END

DROP TABLE #MovingToManager;
