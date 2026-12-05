-- ============================================================
-- Migration: Asset Request tables (Request Portal "Asset Requests")
-- Purpose  : Storage for New Item and Replacement asset requests with an
--            IT assessment / item decision step followed by Manager and
--            Comptroller approval.
--
-- Flow     : PendingIT -> PendingManager -> PendingComptroller -> Approved
--            Rejected or Cancelled can end the request at any pending step.
--
-- Notes    : * Entirely new tables. No existing table (including the
--              cartridge tables) is altered.
--            * Requester input and the final decision are stored in separate
--              columns on AssetRequestItem (Requested* vs Decided*).
--            * Idempotent: safe to run more than once.
--            * Run order: this script first, then
--              Migration_AssetApprover_CreateTable.sql
-- ============================================================

-- ------------------------------------------------------------
-- 1. dbo.AssetRequest
-- ------------------------------------------------------------
IF OBJECT_ID('dbo.AssetRequest', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AssetRequest
    (
        AssetRequestId    INT            IDENTITY(1,1) NOT NULL,
        RequestNumber     AS (CONCAT('AR-', RIGHT('00000' + CONVERT(VARCHAR(10), AssetRequestId), 5))) PERSISTED NOT NULL,
        RequestType       VARCHAR(12)    NOT NULL,
        RequesterEmpId    INT            NOT NULL,
        ComId             INT            NOT NULL,
        BranchId          INT            NOT NULL,
        DepartmentId      INT            NOT NULL,
        Status            VARCHAR(20)    NOT NULL
            CONSTRAINT DF_AssetRequest_Status DEFAULT ('PendingIT'),
        Justification     NVARCHAR(1000) NOT NULL,
        RejectionReason   NVARCHAR(500)  NULL,
        SubmittedByUserId INT            NULL,   -- set when IT submits on behalf of the requester
        CreatedDate       DATETIME2(2)   NOT NULL
            CONSTRAINT DF_AssetRequest_CreatedDate DEFAULT (SYSUTCDATETIME()),
        ModifiedDate      DATETIME2(2)   NULL,
        CompletedDate     DATETIME2(2)   NULL,
        CONSTRAINT PK_AssetRequest PRIMARY KEY CLUSTERED (AssetRequestId),
        CONSTRAINT CK_AssetRequest_Type
            CHECK (RequestType IN ('New', 'Replacement')),
        CONSTRAINT CK_AssetRequest_Status
            CHECK (Status IN ('PendingIT', 'PendingManager', 'PendingComptroller',
                              'Approved', 'Rejected', 'Cancelled')),
        CONSTRAINT FK_AssetRequest_Requester   FOREIGN KEY (RequesterEmpId)    REFERENCES dbo.Employee(EmpId),
        CONSTRAINT FK_AssetRequest_Company     FOREIGN KEY (ComId)             REFERENCES dbo.Company(ComId),
        CONSTRAINT FK_AssetRequest_Branch      FOREIGN KEY (BranchId)          REFERENCES dbo.Branch(BranchId),
        CONSTRAINT FK_AssetRequest_Department  FOREIGN KEY (DepartmentId)      REFERENCES dbo.Department(DeptId),
        CONSTRAINT FK_AssetRequest_SubmittedBy FOREIGN KEY (SubmittedByUserId) REFERENCES dbo.[User](UserId)
    );

    PRINT 'Created table dbo.AssetRequest';
END
ELSE
    PRINT 'Table dbo.AssetRequest already exists - skipping CREATE.';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE object_id = OBJECT_ID('dbo.AssetRequest') AND name = 'IX_AssetRequest_Status_Department')
    CREATE NONCLUSTERED INDEX IX_AssetRequest_Status_Department
        ON dbo.AssetRequest (Status, DepartmentId)
        INCLUDE (RequesterEmpId, RequestType, CreatedDate);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE object_id = OBJECT_ID('dbo.AssetRequest') AND name = 'IX_AssetRequest_RequesterEmpId')
    CREATE NONCLUSTERED INDEX IX_AssetRequest_RequesterEmpId
        ON dbo.AssetRequest (RequesterEmpId)
        INCLUDE (Status, RequestType, CreatedDate);
GO

-- ------------------------------------------------------------
-- 2. dbo.AssetRequestItem
--    Requested* = what the requester typed (suggestion, not binding)
--    Decided*   = what IT decided (final item), filled during PendingIT
-- ------------------------------------------------------------
IF OBJECT_ID('dbo.AssetRequestItem', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AssetRequestItem
    (
        AssetRequestItemId   INT            IDENTITY(1,1) NOT NULL,
        AssetRequestId       INT            NOT NULL,

        -- Replacement only: the existing asset being replaced.
        ReplacesItemId       INT            NULL,

        -- What the requester asked for.
        RequestedCategoryId  INT            NULL,
        RequestedDescription NVARCHAR(400)  NOT NULL,
        RequestedModel       NVARCHAR(500)  NULL,
        RequestedQuantity    INT            NOT NULL
            CONSTRAINT DF_AssetRequestItem_ReqQty DEFAULT (1),

        -- What IT decided.
        DecidedItemId        INT            NULL,
        DecidedDescription   NVARCHAR(400)  NULL,
        DecidedModel         NVARCHAR(500)  NULL,
        DecidedQuantity      INT            NULL,
        DecidedAmount        DECIMAL(18,2)  NULL,
        DecidedByUserId      INT            NULL,
        DecidedAt            DATETIME2(2)   NULL,

        CONSTRAINT PK_AssetRequestItem PRIMARY KEY CLUSTERED (AssetRequestItemId),
        CONSTRAINT CK_AssetRequestItem_ReqQty     CHECK (RequestedQuantity > 0),
        CONSTRAINT CK_AssetRequestItem_DecidedQty CHECK (DecidedQuantity IS NULL OR DecidedQuantity > 0),
        CONSTRAINT FK_AssetRequestItem_Request    FOREIGN KEY (AssetRequestId)      REFERENCES dbo.AssetRequest(AssetRequestId),
        CONSTRAINT FK_AssetRequestItem_Replaces   FOREIGN KEY (ReplacesItemId)      REFERENCES dbo.Item(ItemId),
        CONSTRAINT FK_AssetRequestItem_Category   FOREIGN KEY (RequestedCategoryId) REFERENCES dbo.ItemCategory(CategoryId),
        CONSTRAINT FK_AssetRequestItem_Decided    FOREIGN KEY (DecidedItemId)       REFERENCES dbo.Item(ItemId),
        CONSTRAINT FK_AssetRequestItem_DecidedBy  FOREIGN KEY (DecidedByUserId)     REFERENCES dbo.[User](UserId)
    );

    PRINT 'Created table dbo.AssetRequestItem';
END
ELSE
    PRINT 'Table dbo.AssetRequestItem already exists - skipping CREATE.';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE object_id = OBJECT_ID('dbo.AssetRequestItem') AND name = 'IX_AssetRequestItem_AssetRequestId')
    CREATE NONCLUSTERED INDEX IX_AssetRequestItem_AssetRequestId
        ON dbo.AssetRequestItem (AssetRequestId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE object_id = OBJECT_ID('dbo.AssetRequestItem') AND name = 'IX_AssetRequestItem_ReplacesItemId')
    CREATE NONCLUSTERED INDEX IX_AssetRequestItem_ReplacesItemId
        ON dbo.AssetRequestItem (ReplacesItemId)
        WHERE ReplacesItemId IS NOT NULL;
GO

-- ------------------------------------------------------------
-- 3. dbo.AssetRequestAssessment  (IT assessment)
--    Required for Replacement. Optional for New.
-- ------------------------------------------------------------
IF OBJECT_ID('dbo.AssetRequestAssessment', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AssetRequestAssessment
    (
        AssessmentId       INT            IDENTITY(1,1) NOT NULL,
        AssetRequestId     INT            NOT NULL,
        AssetRequestItemId INT            NULL,
        ConditionId        INT            NULL,
        Findings           NVARCHAR(1000) NULL,
        Recommendation     VARCHAR(10)    NOT NULL,
        AssessedByUserId   INT            NOT NULL,
        AssessedAt         DATETIME2(2)   NOT NULL
            CONSTRAINT DF_AssetRequestAssessment_AssessedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_AssetRequestAssessment PRIMARY KEY CLUSTERED (AssessmentId),
        CONSTRAINT CK_AssetRequestAssessment_Recommendation
            CHECK (Recommendation IN ('REPLACE', 'REPAIR', 'RETAIN')),
        CONSTRAINT FK_AssetRequestAssessment_Request   FOREIGN KEY (AssetRequestId)     REFERENCES dbo.AssetRequest(AssetRequestId),
        CONSTRAINT FK_AssetRequestAssessment_Item      FOREIGN KEY (AssetRequestItemId) REFERENCES dbo.AssetRequestItem(AssetRequestItemId),
        CONSTRAINT FK_AssetRequestAssessment_Condition FOREIGN KEY (ConditionId)        REFERENCES dbo.Condition(ConditionID),
        CONSTRAINT FK_AssetRequestAssessment_User      FOREIGN KEY (AssessedByUserId)   REFERENCES dbo.[User](UserId)
    );

    PRINT 'Created table dbo.AssetRequestAssessment';
END
ELSE
    PRINT 'Table dbo.AssetRequestAssessment already exists - skipping CREATE.';
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes
               WHERE object_id = OBJECT_ID('dbo.AssetRequestAssessment') AND name = 'IX_AssetRequestAssessment_AssetRequestId')
    CREATE NONCLUSTERED INDEX IX_AssetRequestAssessment_AssetRequestId
        ON dbo.AssetRequestAssessment (AssetRequestId);
GO

-- ------------------------------------------------------------
-- 4. dbo.AssetRequestApproval  (one row per approval step)
--    StepOrder 1 = Supervisor, 2 = IT, 3 = Manager, 4 = Comptroller (see Migration_AssetRequest_AddSupervisorStep.sql)
-- ------------------------------------------------------------
IF OBJECT_ID('dbo.AssetRequestApproval', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AssetRequestApproval
    (
        ApprovalId               INT           IDENTITY(1,1) NOT NULL,
        AssetRequestId           INT           NOT NULL,
        StepOrder                TINYINT       NOT NULL,
        ApprovalRole             VARCHAR(20)   NOT NULL,
        Decision                 VARCHAR(10)   NOT NULL
            CONSTRAINT DF_AssetRequestApproval_Decision DEFAULT ('Pending'),
        ApproverUserId           INT           NULL,   -- user who acted
        ApproverEmpId            INT           NULL,   -- employee who acted
        ActedForEmpId            INT           NULL,   -- set when a delegate acted for the approver
        Remarks                  NVARCHAR(500) NULL,
        DecidedAt                DATETIME2(2)  NULL,
        IpAddress                NVARCHAR(45)  NULL,
        -- Signature, same layout as dbo.CartridgeAuthorization so the same
        -- signature pad (draw or upload) can be reused. Required on Approved.
        SignatureData            NVARCHAR(MAX) NULL,
        SignatureSource          VARCHAR(10)   NULL,
        SignatureFileName        NVARCHAR(255) NULL,
        -- Signer context captured from the session at signing time.
        SignerPosition           NVARCHAR(100) NULL,
        SignerCompany            NVARCHAR(100) NULL,
        SignerBranch             NVARCHAR(100) NULL,
        CreatedDate              DATETIME2(2)  NOT NULL
            CONSTRAINT DF_AssetRequestApproval_CreatedDate DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_AssetRequestApproval PRIMARY KEY CLUSTERED (ApprovalId),
        CONSTRAINT UQ_AssetRequestApproval_Step UNIQUE (AssetRequestId, StepOrder),
        CONSTRAINT CK_AssetRequestApproval_Role     CHECK (ApprovalRole IN ('Manager', 'Comptroller')),
        CONSTRAINT CK_AssetRequestApproval_Decision CHECK (Decision IN ('Pending', 'Approved', 'Rejected')),
        CONSTRAINT CK_AssetRequestApproval_SigRequired
            CHECK (Decision <> 'Approved' OR (SignatureData IS NOT NULL AND SignatureSource IS NOT NULL)),
        CONSTRAINT FK_AssetRequestApproval_Request  FOREIGN KEY (AssetRequestId) REFERENCES dbo.AssetRequest(AssetRequestId),
        CONSTRAINT FK_AssetRequestApproval_User     FOREIGN KEY (ApproverUserId) REFERENCES dbo.[User](UserId),
        CONSTRAINT FK_AssetRequestApproval_Emp      FOREIGN KEY (ApproverEmpId)  REFERENCES dbo.Employee(EmpId),
        CONSTRAINT FK_AssetRequestApproval_ActedFor FOREIGN KEY (ActedForEmpId)  REFERENCES dbo.Employee(EmpId)
    );

    PRINT 'Created table dbo.AssetRequestApproval';
END
ELSE
    PRINT 'Table dbo.AssetRequestApproval already exists - skipping CREATE.';
GO


-- ------------------------------------------------------------
-- 5. Upgrade path: add the signature columns if dbo.AssetRequestApproval
--    was created by an earlier version of this script without them.
--    No-op on a fresh install.
-- ------------------------------------------------------------
IF COL_LENGTH('dbo.AssetRequestApproval', 'SignatureData') IS NULL
    ALTER TABLE dbo.AssetRequestApproval ADD SignatureData NVARCHAR(MAX) NULL;
GO
IF COL_LENGTH('dbo.AssetRequestApproval', 'SignatureSource') IS NULL
    ALTER TABLE dbo.AssetRequestApproval ADD SignatureSource VARCHAR(10) NULL;
GO
IF COL_LENGTH('dbo.AssetRequestApproval', 'SignatureFileName') IS NULL
    ALTER TABLE dbo.AssetRequestApproval ADD SignatureFileName NVARCHAR(255) NULL;
GO
IF COL_LENGTH('dbo.AssetRequestApproval', 'SignerPosition') IS NULL
    ALTER TABLE dbo.AssetRequestApproval ADD SignerPosition NVARCHAR(100) NULL;
GO
IF COL_LENGTH('dbo.AssetRequestApproval', 'SignerCompany') IS NULL
    ALTER TABLE dbo.AssetRequestApproval ADD SignerCompany NVARCHAR(100) NULL;
GO
IF COL_LENGTH('dbo.AssetRequestApproval', 'SignerBranch') IS NULL
    ALTER TABLE dbo.AssetRequestApproval ADD SignerBranch NVARCHAR(100) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = 'CK_AssetRequestApproval_SigRequired'
                 AND parent_object_id = OBJECT_ID('dbo.AssetRequestApproval'))
    ALTER TABLE dbo.AssetRequestApproval WITH NOCHECK
        ADD CONSTRAINT CK_AssetRequestApproval_SigRequired
        CHECK (Decision <> 'Approved' OR (SignatureData IS NOT NULL AND SignatureSource IS NOT NULL));
GO
