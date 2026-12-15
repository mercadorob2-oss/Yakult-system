/*
    Migration_AssetRequest_ITManagerStep.sql

    Purpose
        Adds the IT Manager sign-off between the IT review and the Comptroller. The asset request chain is now:

            Requester -> department Supervisor -> Manager -> IT review -> IT Manager -> Comptroller

        New status       'PendingITManager'  (CK_AssetRequest_Status)
        New approval     'ITManager'         (CK_AssetRequestApproval_Role)
        Trail numbers    1 Supervisor, 2 Manager, 3 IT review, 4 IT Manager, 5 Comptroller

        Existing Comptroller trail rows move from step 4 to step 5 so the trail reads in the new order.
        Requests that are already waiting at the Comptroller keep their status and signatures.
        Requests still waiting for IT review take the new step when IT signs.

    Run it on every database the Request Portal and the Systems Portal use, before the new code is deployed.
    Safe to run more than once: a second run changes nothing.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('dbo.AssetRequest', 'U') IS NULL OR OBJECT_ID('dbo.AssetRequestApproval', 'U') IS NULL
BEGIN
    PRINT 'The asset request tables do not exist. Nothing to do.';
    RETURN;
END

BEGIN TRAN;

-- 1. Status: allow PendingITManager -----------------------------------------------------------
IF EXISTS (SELECT 1 FROM sys.check_constraints
           WHERE parent_object_id = OBJECT_ID('dbo.AssetRequest')
             AND name = 'CK_AssetRequest_Status'
             AND definition NOT LIKE '%PendingITManager%')
BEGIN
    ALTER TABLE dbo.AssetRequest DROP CONSTRAINT CK_AssetRequest_Status;
    PRINT 'Dropped the old CK_AssetRequest_Status.';
END

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE parent_object_id = OBJECT_ID('dbo.AssetRequest')
                 AND name = 'CK_AssetRequest_Status')
BEGIN
    ALTER TABLE dbo.AssetRequest WITH CHECK
        ADD CONSTRAINT CK_AssetRequest_Status CHECK
            (Status IN ('PendingAssessment', 'PendingSupervisor', 'PendingIT', 'PendingManager', 'PendingITManager',
                        'PendingComptroller', 'Approved', 'Rejected', 'Cancelled'));
    PRINT 'Added CK_AssetRequest_Status with PendingITManager.';
END
ELSE
    PRINT 'CK_AssetRequest_Status already allows PendingITManager.';

-- 2. Approval role: allow ITManager ------------------------------------------------------------
IF EXISTS (SELECT 1 FROM sys.check_constraints
           WHERE parent_object_id = OBJECT_ID('dbo.AssetRequestApproval')
             AND name = 'CK_AssetRequestApproval_Role'
             AND definition NOT LIKE '%ITManager%')
BEGIN
    ALTER TABLE dbo.AssetRequestApproval DROP CONSTRAINT CK_AssetRequestApproval_Role;
    PRINT 'Dropped the old CK_AssetRequestApproval_Role.';
END

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE parent_object_id = OBJECT_ID('dbo.AssetRequestApproval')
                 AND name = 'CK_AssetRequestApproval_Role')
BEGIN
    ALTER TABLE dbo.AssetRequestApproval WITH CHECK
        ADD CONSTRAINT CK_AssetRequestApproval_Role CHECK
            (ApprovalRole IN ('Supervisor', 'IT', 'Manager', 'ITManager', 'Comptroller'));
    PRINT 'Added CK_AssetRequestApproval_Role allowing ITManager.';
END
ELSE
    PRINT 'CK_AssetRequestApproval_Role already allows ITManager.';

-- 3. Comptroller trail rows move from step 4 to step 5 (step 4 is now the IT Manager) -------------
DECLARE @Moved INT;
UPDATE dbo.AssetRequestApproval
SET StepOrder = 5
WHERE ApprovalRole = 'Comptroller' AND StepOrder = 4;
SET @Moved = @@ROWCOUNT;
PRINT 'Comptroller trail rows moved to step 5: ' + CAST(@Moved AS VARCHAR(10));

COMMIT TRAN;

-- 4. Check: no Comptroller row is left at step 4.
SELECT COUNT(*) AS ComptrollerRowsAtOldStep
FROM dbo.AssetRequestApproval
WHERE ApprovalRole = 'Comptroller' AND StepOrder = 4;
GO
