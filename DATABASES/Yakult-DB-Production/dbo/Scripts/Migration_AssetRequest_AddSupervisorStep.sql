/*
    Migration_AssetRequest_AddSupervisorStep.sql

    Purpose
        Asset requests now follow the cartridge-style chain with e-signatures at every step:

            Requester -> department Supervisor -> IT (Supervisor) review -> Manager -> Comptroller

        1. dbo.AssetRequest.Status gets one more value: 'PendingSupervisor' (waiting for the requester's
           department Supervisor). A request skips it and starts at 'PendingIT' when the requester holds an
           approver title or the department has nobody who can approve.
        2. dbo.AssetRequestApproval.ApprovalRole gets 'Supervisor' and 'IT', so those signatures are stored in
           the same trail as the Manager and Comptroller signatures. StepOrder: 1 Supervisor, 2 IT, 3 Manager,
           4 Comptroller. A skipped step simply has no row.

        This script also covers the earlier Migration_AssetRequestApproval_AllowItStep.sql (the 'IT' role), so
        run only this one.

    Safe to run more than once. It changes two check constraints and touches no data.
*/
SET NOCOUNT ON;

IF OBJECT_ID('dbo.AssetRequest', 'U') IS NULL OR OBJECT_ID('dbo.AssetRequestApproval', 'U') IS NULL
BEGIN
    PRINT 'The asset request tables do not exist. Run Migration_AssetRequest_CreateTables.sql first.';
    RETURN;
END

-- 1. Status: allow PendingSupervisor ------------------------------------------------------------
IF EXISTS (SELECT 1 FROM sys.check_constraints
           WHERE parent_object_id = OBJECT_ID('dbo.AssetRequest')
             AND name = 'CK_AssetRequest_Status'
             AND definition NOT LIKE '%PendingSupervisor%')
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
            (Status IN ('PendingSupervisor', 'PendingIT', 'PendingManager', 'PendingComptroller',
                        'Approved', 'Rejected', 'Cancelled'));
    PRINT 'Added CK_AssetRequest_Status with PendingSupervisor.';
END
ELSE
    PRINT 'CK_AssetRequest_Status already allows PendingSupervisor.';

-- 2. Approval role: allow Supervisor and IT -----------------------------------------------------
IF EXISTS (SELECT 1 FROM sys.check_constraints
           WHERE parent_object_id = OBJECT_ID('dbo.AssetRequestApproval')
             AND name = 'CK_AssetRequestApproval_Role'
             AND (definition NOT LIKE '%''Supervisor''%' OR definition NOT LIKE '%''IT''%'))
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
            (ApprovalRole IN ('Supervisor', 'IT', 'Manager', 'Comptroller'));
    PRINT 'Added CK_AssetRequestApproval_Role allowing Supervisor, IT, Manager and Comptroller.';
END
ELSE
    PRINT 'CK_AssetRequestApproval_Role already allows Supervisor and IT.';
