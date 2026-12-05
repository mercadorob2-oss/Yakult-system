-- ============================================================
-- Migration: dbo.AssetRequest - allow requests from AD users who
--            are not linked to an employee record
-- Purpose  : Request Forms (Systems Portal). A normal Active Directory
--            account only gives the portal a name, so the employee picks
--            their company, department and branch on the form. Such a
--            request has no EmpId, so RequesterEmpId becomes nullable and
--            the name / AD account / email are stored on the request.
--
-- Safe to run more than once. Run AFTER Migration_AssetRequest_CreateTables.sql.
-- Restart the Request Portal and the Systems Portal after running it.
-- ============================================================

-- 1. New columns
IF COL_LENGTH('dbo.AssetRequest', 'RequesterName') IS NULL
    ALTER TABLE dbo.AssetRequest ADD RequesterName NVARCHAR(150) NULL;
GO
IF COL_LENGTH('dbo.AssetRequest', 'RequesterAdAccount') IS NULL
    ALTER TABLE dbo.AssetRequest ADD RequesterAdAccount NVARCHAR(256) NULL;
GO
IF COL_LENGTH('dbo.AssetRequest', 'RequesterEmail') IS NULL
    ALTER TABLE dbo.AssetRequest ADD RequesterEmail NVARCHAR(255) NULL;
GO

-- 2. RequesterEmpId becomes nullable. The index and foreign key that depend on the
--    column are dropped first and recreated unchanged.
IF EXISTS (SELECT 1 FROM sys.columns
           WHERE object_id = OBJECT_ID('dbo.AssetRequest') AND name = 'RequesterEmpId' AND is_nullable = 0)
BEGIN
    IF EXISTS (SELECT 1 FROM sys.indexes
               WHERE object_id = OBJECT_ID('dbo.AssetRequest') AND name = 'IX_AssetRequest_RequesterEmpId')
        DROP INDEX IX_AssetRequest_RequesterEmpId ON dbo.AssetRequest;

    IF EXISTS (SELECT 1 FROM sys.foreign_keys
               WHERE parent_object_id = OBJECT_ID('dbo.AssetRequest') AND name = 'FK_AssetRequest_Requester')
        ALTER TABLE dbo.AssetRequest DROP CONSTRAINT FK_AssetRequest_Requester;

    ALTER TABLE dbo.AssetRequest ALTER COLUMN RequesterEmpId INT NULL;

    ALTER TABLE dbo.AssetRequest
        ADD CONSTRAINT FK_AssetRequest_Requester FOREIGN KEY (RequesterEmpId) REFERENCES dbo.Employee(EmpId);

    CREATE NONCLUSTERED INDEX IX_AssetRequest_RequesterEmpId
        ON dbo.AssetRequest (RequesterEmpId)
        INCLUDE (Status, RequestType, CreatedDate);

    PRINT 'dbo.AssetRequest.RequesterEmpId is now nullable.';
END
ELSE
    PRINT 'dbo.AssetRequest.RequesterEmpId is already nullable - skipping.';
GO

-- 3. A request must still say who made it
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE parent_object_id = OBJECT_ID('dbo.AssetRequest') AND name = 'CK_AssetRequest_Requester')
    ALTER TABLE dbo.AssetRequest
        ADD CONSTRAINT CK_AssetRequest_Requester
        CHECK (RequesterEmpId IS NOT NULL OR (RequesterName IS NOT NULL AND LEN(LTRIM(RTRIM(RequesterName))) > 0));
GO

-- 4. "My requests" lookup for AD requesters
IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE object_id = OBJECT_ID('dbo.AssetRequest') AND name = 'IX_AssetRequest_RequesterAdAccount')
    CREATE NONCLUSTERED INDEX IX_AssetRequest_RequesterAdAccount
        ON dbo.AssetRequest (RequesterAdAccount)
        INCLUDE (Status, RequestType, CreatedDate)
        WHERE RequesterAdAccount IS NOT NULL;
GO
