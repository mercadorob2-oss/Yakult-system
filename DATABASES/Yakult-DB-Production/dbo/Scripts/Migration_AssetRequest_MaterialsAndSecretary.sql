/*
    Migration_AssetRequest_MaterialsAndSecretary.sql

    Purpose
        The approval chain for asset requests is now:

            Requester -> department Supervisor -> Manager -> IT Secretary -> IT review -> IT Manager -> Comptroller -> Materials

        IT Secretary   decides the item (new status PendingITSecretary, approval role ITSecretary)
        Materials      enters ONE purchase request (PR) number for the whole request and signs (status PendingMaterials,
                       approval role Materials). The request is approved after this step.
        PendingAssessment stays allowed for older rows only. New replacements start the normal chain.

        Trail step numbers: 1 Supervisor, 2 Manager, 3 ITSecretary, 4 IT, 5 ITManager, 6 Comptroller, 7 Materials.
        Existing trail rows move up: Comptroller 5 -> 6, ITManager 4 -> 5, IT 3 -> 4 (in that order, so the unique
        (AssetRequestId, StepOrder) key never clashes).

    Run order on each database the portals use:
        1. Migration_AssetRequest_ManagerBeforeIT.sql     (only if older requests exist that predate it)
        2. Migration_AssetRequest_ITManagerStep.sql
        3. this script
    Run it before the new code is used. Safe to run more than once: each renumbering only matches the old step number
    and role, and the constraints are rebuilt to the same definition.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('dbo.AssetRequest', 'U') IS NULL OR OBJECT_ID('dbo.AssetRequestApproval', 'U') IS NULL
BEGIN
    PRINT 'The asset request tables do not exist. Nothing to do.';
    RETURN;
END

BEGIN TRAN;

-- 1. Purchase request columns (one PR per request) -----------------------------------------------
IF COL_LENGTH('dbo.AssetRequest', 'PurchaseRequestNo') IS NULL
BEGIN
    ALTER TABLE dbo.AssetRequest ADD PurchaseRequestNo NVARCHAR(50) NULL;
    PRINT 'Added dbo.AssetRequest.PurchaseRequestNo.';
END

IF COL_LENGTH('dbo.AssetRequest', 'PurchaseRequestAt') IS NULL
BEGIN
    ALTER TABLE dbo.AssetRequest ADD PurchaseRequestAt DATETIME2(2) NULL;
    PRINT 'Added dbo.AssetRequest.PurchaseRequestAt.';
END

IF COL_LENGTH('dbo.AssetRequest', 'PurchaseRequestByUserId') IS NULL
BEGIN
    ALTER TABLE dbo.AssetRequest ADD PurchaseRequestByUserId INT NULL;
    PRINT 'Added dbo.AssetRequest.PurchaseRequestByUserId.';
END

-- 2. Status: allow PendingITSecretary and PendingMaterials ----------------------------------------
IF EXISTS (SELECT 1 FROM sys.check_constraints
           WHERE parent_object_id = OBJECT_ID('dbo.AssetRequest')
             AND name = 'CK_AssetRequest_Status'
             AND (definition NOT LIKE '%PendingITSecretary%' OR definition NOT LIKE '%PendingMaterials%'))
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
            (Status IN ('PendingAssessment', 'PendingSupervisor', 'PendingIT', 'PendingManager', 'PendingITSecretary',
                        'PendingITManager', 'PendingComptroller', 'PendingMaterials', 'Approved', 'Rejected', 'Cancelled'));
    PRINT 'Added CK_AssetRequest_Status with PendingITSecretary and PendingMaterials.';
END

-- 3. Approval role: allow ITSecretary and Materials -----------------------------------------------
IF EXISTS (SELECT 1 FROM sys.check_constraints
           WHERE parent_object_id = OBJECT_ID('dbo.AssetRequestApproval')
             AND name = 'CK_AssetRequestApproval_Role'
             AND (definition NOT LIKE '%ITSecretary%' OR definition NOT LIKE '%Materials%'))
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
            (ApprovalRole IN ('Supervisor', 'IT', 'Manager', 'ITSecretary', 'ITManager', 'Comptroller', 'Materials'));
    PRINT 'Added CK_AssetRequestApproval_Role with ITSecretary and Materials.';
END

-- 4. Renumber existing trail rows. Comptroller rows move first, from step 4 (written before the IT Manager step) or
--    step 5 (written by Migration_AssetRequest_ITManagerStep.sql era) to step 6. Then the IT Manager moves 4 -> 5, and
--    IT moves 3 -> 4. This order keeps the unique (AssetRequestId, StepOrder) key from clashing.
DECLARE @Moved INT;

UPDATE dbo.AssetRequestApproval SET StepOrder = 6 WHERE ApprovalRole = 'Comptroller' AND StepOrder IN (4, 5);
SET @Moved = @@ROWCOUNT;
PRINT 'Comptroller trail rows moved to step 6: ' + CAST(@Moved AS VARCHAR(10));

UPDATE dbo.AssetRequestApproval SET StepOrder = 5 WHERE ApprovalRole = 'ITManager' AND StepOrder = 4;
SET @Moved = @@ROWCOUNT;
PRINT 'IT Manager trail rows moved to step 5: ' + CAST(@Moved AS VARCHAR(10));

UPDATE dbo.AssetRequestApproval SET StepOrder = 4 WHERE ApprovalRole = 'IT' AND StepOrder = 3;
SET @Moved = @@ROWCOUNT;
PRINT 'IT review trail rows moved to step 4: ' + CAST(@Moved AS VARCHAR(10));

COMMIT TRAN;

-- 5. Checks: every trail row now sits at its new step number for its role.
SELECT
    (SELECT COUNT(*) FROM dbo.AssetRequestApproval WHERE ApprovalRole = 'Comptroller' AND StepOrder <> 6) AS ComptrollerNotAtSix,
    (SELECT COUNT(*) FROM dbo.AssetRequestApproval WHERE ApprovalRole = 'ITManager' AND StepOrder <> 5) AS ITManagerNotAtFive,
    (SELECT COUNT(*) FROM dbo.AssetRequestApproval WHERE ApprovalRole = 'IT' AND StepOrder <> 4) AS ITNotAtFour;
GO
