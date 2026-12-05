-- ============================================================
-- Migration: dbo.AssetApprover
-- Purpose  : Names the Comptroller (and an optional delegate) for the
--            Asset Request approval chain.
--
-- Why a separate table:
--   * dbo.ApprovalRoleTitle is read by the cartridge flow, and
--     dbo.CartridgeApproval has a CHECK that only allows Manager,
--     Supervisor and Coordinator. The cartridge process must not change,
--     so the Comptroller is stored here instead.
--   * The Comptroller (Sir Kawasaki) is a special case. This table names
--     the person, not a position title.
--
-- Managers are NOT stored here. The Request Portal reads them (read-only)
-- from dbo.ApprovalRoleTitle with ApprovalRole = 'Manager'.
--
-- Idempotent: safe to run more than once.
-- Run after: Migration_AssetRequest_CreateTables.sql
-- ============================================================

IF OBJECT_ID('dbo.AssetApprover', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AssetApprover
    (
        AssetApproverId INT          IDENTITY(1,1) NOT NULL,
        ApprovalRole    VARCHAR(20)  NOT NULL,
        EmpId           INT          NOT NULL,
        IsDelegate      BIT          NOT NULL
            CONSTRAINT DF_AssetApprover_IsDelegate DEFAULT (0),
        IsActive        BIT          NOT NULL
            CONSTRAINT DF_AssetApprover_IsActive DEFAULT (1),
        ValidFrom       DATE         NULL,   -- optional window, mainly for delegates
        ValidTo         DATE         NULL,
        CreatedDate     DATETIME2(2) NOT NULL
            CONSTRAINT DF_AssetApprover_CreatedDate DEFAULT (SYSUTCDATETIME()),
        CreatedByUserId INT          NULL,
        CONSTRAINT PK_AssetApprover PRIMARY KEY CLUSTERED (AssetApproverId),
        CONSTRAINT UQ_AssetApprover_RoleEmp UNIQUE (ApprovalRole, EmpId),
        CONSTRAINT CK_AssetApprover_Role CHECK (ApprovalRole = 'Comptroller'),
        CONSTRAINT CK_AssetApprover_Window CHECK (ValidTo IS NULL OR ValidFrom IS NULL OR ValidTo >= ValidFrom),
        CONSTRAINT FK_AssetApprover_Employee FOREIGN KEY (EmpId)           REFERENCES dbo.Employee(EmpId),
        CONSTRAINT FK_AssetApprover_User     FOREIGN KEY (CreatedByUserId) REFERENCES dbo.[User](UserId)
    );

    PRINT 'Created table dbo.AssetApprover';
END
ELSE
    PRINT 'Table dbo.AssetApprover already exists - skipping CREATE.';
GO

-- ------------------------------------------------------------
-- Seed: Sir Kawasaki as Comptroller.
-- Only inserts when exactly ONE active employee matches the name, so a
-- wrong or ambiguous match is never seeded silently. Check the PRINT
-- output after running; add the row manually from Account Management
-- if nothing was inserted.
-- ------------------------------------------------------------
DECLARE @matches INT =
    (SELECT COUNT(*) FROM dbo.Employee WHERE Active = 1 AND Name LIKE '%Kawasaki%');

IF @matches = 1
BEGIN
    INSERT INTO dbo.AssetApprover (ApprovalRole, EmpId, IsDelegate)
    SELECT 'Comptroller', e.EmpId, 0
    FROM dbo.Employee e
    WHERE e.Active = 1
      AND e.Name LIKE '%Kawasaki%'
      AND NOT EXISTS (SELECT 1 FROM dbo.AssetApprover a
                      WHERE a.ApprovalRole = 'Comptroller' AND a.EmpId = e.EmpId);

    PRINT 'Seeded Comptroller (rows inserted: ' + CAST(@@ROWCOUNT AS VARCHAR(10)) + ').';
END
ELSE
    PRINT 'Seed skipped: found ' + CAST(@matches AS VARCHAR(10))
        + ' active employees matching ''%Kawasaki%'' (expected 1). Add the Comptroller manually.';
GO
