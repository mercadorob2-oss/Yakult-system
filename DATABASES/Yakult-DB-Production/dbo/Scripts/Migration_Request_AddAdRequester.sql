-- ============================================================
-- Migration: dbo.Request - allow cartridge requests from AD users who
--            are not linked to an employee record
-- Purpose  : Request Forms (Systems Portal) cartridge form. A normal Active
--            Directory account only gives the portal a name, so the requester
--            picks their company, branch and department on the form. Such a
--            request has no EmpId and no portal user, so the name / AD account /
--            email are stored on the request and CreatedBy / ModifiedBy become
--            nullable (FKs kept: NULL is allowed, 0 is not). Mirrors
--            Migration_AssetRequest_AllowAdRequester.sql for dbo.AssetRequest.
--
-- Safe to run more than once. Run before network-account cartridge requests
-- are used in the Systems Portal. No constraint forces an AD identity on
-- existing rows: department-level requests (EmpId NULL, created by IT) keep
-- working unchanged.
-- ============================================================

SET NOCOUNT ON;

-- 1. New columns
IF COL_LENGTH('dbo.Request', 'RequesterName') IS NULL
    ALTER TABLE dbo.Request ADD RequesterName NVARCHAR(150) NULL;
GO
IF COL_LENGTH('dbo.Request', 'RequesterAdAccount') IS NULL
    ALTER TABLE dbo.Request ADD RequesterAdAccount NVARCHAR(256) NULL;
GO
IF COL_LENGTH('dbo.Request', 'RequesterEmail') IS NULL
    ALTER TABLE dbo.Request ADD RequesterEmail NVARCHAR(255) NULL;
GO

-- 2. CreatedBy / ModifiedBy become nullable so a network-account request with
--    no portal user can be stored. The FKs are kept unchanged (they accept NULL).
IF EXISTS (SELECT 1 FROM sys.columns
           WHERE object_id = OBJECT_ID('dbo.Request') AND name = 'CreatedBy' AND is_nullable = 0)
BEGIN
    ALTER TABLE dbo.Request ALTER COLUMN CreatedBy INT NULL;
    PRINT 'dbo.Request.CreatedBy is now nullable.';
END
ELSE
    PRINT 'dbo.Request.CreatedBy is already nullable - skipping.';
GO

IF EXISTS (SELECT 1 FROM sys.columns
           WHERE object_id = OBJECT_ID('dbo.Request') AND name = 'ModifiedBy' AND is_nullable = 0)
BEGIN
    ALTER TABLE dbo.Request ALTER COLUMN ModifiedBy INT NULL;
    PRINT 'dbo.Request.ModifiedBy is now nullable.';
END
ELSE
    PRINT 'dbo.Request.ModifiedBy is already nullable - skipping.';
GO

-- 3. "My requests" lookup for AD requesters
IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE object_id = OBJECT_ID('dbo.Request') AND name = 'IX_Request_RequesterAdAccount')
    CREATE NONCLUSTERED INDEX IX_Request_RequesterAdAccount
        ON dbo.Request (RequesterAdAccount)
        WHERE RequesterAdAccount IS NOT NULL;
GO
