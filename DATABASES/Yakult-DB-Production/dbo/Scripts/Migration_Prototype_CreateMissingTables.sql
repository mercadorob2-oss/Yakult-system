-- ============================================================
-- Prototype sync: create the tables that exist in the actual production database
-- (Yakult_Inventory_System_DEV) but are missing in the prototype (YIMS_PROD).
-- Generated from the production catalog on 2026-12-04 16:22.
-- Idempotent. Run it against YIMS_PROD ONLY. It never touches production.
-- ============================================================

IF OBJECT_ID(N'dbo.AdminAlertBroadcast', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[AdminAlertBroadcast]
    (
    [BroadcastId] int IDENTITY(1,1) NOT NULL,
    [Title] nvarchar(100) NOT NULL CONSTRAINT [DF__AdminAler__Title__6C5905DD] DEFAULT ('STOP'),
    [Message] nvarchar(500) NULL,
    [TargetMachine] nvarchar(64) NULL,
    [TargetUser] nvarchar(128) NULL,
    [CreatedBy] int NOT NULL,
    [CreatedByName] nvarchar(128) NOT NULL CONSTRAINT [DF__AdminAler__Creat__6D4D2A16] DEFAULT (''),
    [CreatedAt] datetime2(7) NOT NULL CONSTRAINT [DF__AdminAler__Creat__6E414E4F] DEFAULT (sysutcdatetime()),
    [ExpiresAt] datetime2(7) NOT NULL,
    [AlertKind] nvarchar(30) NOT NULL CONSTRAINT [DF__AdminAler__Alert__7306036C] DEFAULT ('StopSound'),
    [ImageData] varbinary(max) NULL,
    CONSTRAINT [PK_AdminAlertBroadcast] PRIMARY KEY CLUSTERED ([BroadcastId] ASC)
    );
    PRINT 'Created dbo.AdminAlertBroadcast';
END
ELSE PRINT 'dbo.AdminAlertBroadcast already exists - skipping.';
GO

IF OBJECT_ID(N'dbo.AdminAlertAck', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[AdminAlertAck]
    (
    [BroadcastId] int NOT NULL,
    [MachineName] nvarchar(64) NOT NULL,
    [UserName] nvarchar(128) NOT NULL,
    [AckAt] datetime2(7) NOT NULL CONSTRAINT [DF__AdminAler__AckAt__711DBAFA] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_AdminAlertAck] PRIMARY KEY CLUSTERED ([BroadcastId] ASC, [MachineName] ASC, [UserName] ASC)
    );
    PRINT 'Created dbo.AdminAlertAck';
END
ELSE PRINT 'dbo.AdminAlertAck already exists - skipping.';
GO

IF OBJECT_ID(N'dbo.AssetRequest', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[AssetRequest]
    (
    [AssetRequestId] int IDENTITY(1,1) NOT NULL,
    [RequestNumber] AS (concat('AR-',right('00000'+CONVERT([varchar](10),[AssetRequestId]),(5)))) PERSISTED NOT NULL,
    [RequestType] varchar(12) NOT NULL,
    [RequesterEmpId] int NOT NULL,
    [ComId] int NOT NULL,
    [BranchId] int NOT NULL,
    [DepartmentId] int NOT NULL,
    [Status] varchar(20) NOT NULL CONSTRAINT [DF_AssetRequest_Status] DEFAULT ('PendingIT'),
    [Justification] nvarchar(1000) NOT NULL,
    [RejectionReason] nvarchar(500) NULL,
    [SubmittedByUserId] int NULL,
    [CreatedDate] datetime2(2) NOT NULL CONSTRAINT [DF_AssetRequest_CreatedDate] DEFAULT (sysutcdatetime()),
    [ModifiedDate] datetime2(2) NULL,
    [CompletedDate] datetime2(2) NULL,
    CONSTRAINT [PK_AssetRequest] PRIMARY KEY CLUSTERED ([AssetRequestId] ASC),
    CONSTRAINT [CK_AssetRequest_Status] CHECK ([Status]='Cancelled' OR [Status]='Rejected' OR [Status]='Approved' OR [Status]='PendingComptroller' OR [Status]='PendingManager' OR [Status]='PendingIT'),
    CONSTRAINT [CK_AssetRequest_Type] CHECK ([RequestType]='Replacement' OR [RequestType]='New')
    );
    PRINT 'Created dbo.AssetRequest';
END
ELSE PRINT 'dbo.AssetRequest already exists - skipping.';
GO

IF OBJECT_ID(N'dbo.AssetRequestItem', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[AssetRequestItem]
    (
    [AssetRequestItemId] int IDENTITY(1,1) NOT NULL,
    [AssetRequestId] int NOT NULL,
    [ReplacesItemId] int NULL,
    [RequestedCategoryId] int NULL,
    [RequestedDescription] nvarchar(400) NOT NULL,
    [RequestedModel] nvarchar(500) NULL,
    [RequestedQuantity] int NOT NULL CONSTRAINT [DF_AssetRequestItem_ReqQty] DEFAULT ((1)),
    [DecidedItemId] int NULL,
    [DecidedDescription] nvarchar(400) NULL,
    [DecidedModel] nvarchar(500) NULL,
    [DecidedQuantity] int NULL,
    [DecidedAmount] decimal(18,2) NULL,
    [DecidedByUserId] int NULL,
    [DecidedAt] datetime2(2) NULL,
    CONSTRAINT [PK_AssetRequestItem] PRIMARY KEY CLUSTERED ([AssetRequestItemId] ASC),
    CONSTRAINT [CK_AssetRequestItem_DecidedQty] CHECK ([DecidedQuantity] IS NULL OR [DecidedQuantity]>(0)),
    CONSTRAINT [CK_AssetRequestItem_ReqQty] CHECK ([RequestedQuantity]>(0))
    );
    PRINT 'Created dbo.AssetRequestItem';
END
ELSE PRINT 'dbo.AssetRequestItem already exists - skipping.';
GO

IF OBJECT_ID(N'dbo.AssetRequestAssessment', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[AssetRequestAssessment]
    (
    [AssessmentId] int IDENTITY(1,1) NOT NULL,
    [AssetRequestId] int NOT NULL,
    [AssetRequestItemId] int NULL,
    [ConditionId] int NULL,
    [Findings] nvarchar(1000) NULL,
    [Recommendation] varchar(10) NOT NULL,
    [AssessedByUserId] int NOT NULL,
    [AssessedAt] datetime2(2) NOT NULL CONSTRAINT [DF_AssetRequestAssessment_AssessedAt] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_AssetRequestAssessment] PRIMARY KEY CLUSTERED ([AssessmentId] ASC),
    CONSTRAINT [CK_AssetRequestAssessment_Recommendation] CHECK ([Recommendation]='RETAIN' OR [Recommendation]='REPAIR' OR [Recommendation]='REPLACE')
    );
    PRINT 'Created dbo.AssetRequestAssessment';
END
ELSE PRINT 'dbo.AssetRequestAssessment already exists - skipping.';
GO

IF OBJECT_ID(N'dbo.AssetRequestApproval', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[AssetRequestApproval]
    (
    [ApprovalId] int IDENTITY(1,1) NOT NULL,
    [AssetRequestId] int NOT NULL,
    [StepOrder] tinyint NOT NULL,
    [ApprovalRole] varchar(20) NOT NULL,
    [Decision] varchar(10) NOT NULL CONSTRAINT [DF_AssetRequestApproval_Decision] DEFAULT ('Pending'),
    [ApproverUserId] int NULL,
    [ApproverEmpId] int NULL,
    [ActedForEmpId] int NULL,
    [Remarks] nvarchar(500) NULL,
    [DecidedAt] datetime2(2) NULL,
    [IpAddress] nvarchar(45) NULL,
    [CreatedDate] datetime2(2) NOT NULL CONSTRAINT [DF_AssetRequestApproval_CreatedDate] DEFAULT (sysutcdatetime()),
    [SignatureData] nvarchar(max) NULL,
    [SignatureSource] varchar(10) NULL,
    [SignatureFileName] nvarchar(255) NULL,
    [SignerPosition] nvarchar(100) NULL,
    [SignerCompany] nvarchar(100) NULL,
    [SignerBranch] nvarchar(100) NULL,
    CONSTRAINT [PK_AssetRequestApproval] PRIMARY KEY CLUSTERED ([ApprovalId] ASC),
    CONSTRAINT [UQ_AssetRequestApproval_Step] UNIQUE NONCLUSTERED ([AssetRequestId] ASC, [StepOrder] ASC),
    CONSTRAINT [CK_AssetRequestApproval_Decision] CHECK ([Decision]='Rejected' OR [Decision]='Approved' OR [Decision]='Pending'),
    CONSTRAINT [CK_AssetRequestApproval_Role] CHECK ([ApprovalRole]='Comptroller' OR [ApprovalRole]='Manager'),
    CONSTRAINT [CK_AssetRequestApproval_SigRequired] CHECK ([Decision]<>'Approved' OR [SignatureData] IS NOT NULL AND [SignatureSource] IS NOT NULL)
    );
    PRINT 'Created dbo.AssetRequestApproval';
END
ELSE PRINT 'dbo.AssetRequestApproval already exists - skipping.';
GO

IF OBJECT_ID(N'dbo.AssetApprover', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[AssetApprover]
    (
    [AssetApproverId] int IDENTITY(1,1) NOT NULL,
    [ApprovalRole] varchar(20) NOT NULL,
    [EmpId] int NOT NULL,
    [IsDelegate] bit NOT NULL CONSTRAINT [DF_AssetApprover_IsDelegate] DEFAULT ((0)),
    [IsActive] bit NOT NULL CONSTRAINT [DF_AssetApprover_IsActive] DEFAULT ((1)),
    [ValidFrom] date NULL,
    [ValidTo] date NULL,
    [CreatedDate] datetime2(2) NOT NULL CONSTRAINT [DF_AssetApprover_CreatedDate] DEFAULT (sysutcdatetime()),
    [CreatedByUserId] int NULL,
    CONSTRAINT [PK_AssetApprover] PRIMARY KEY CLUSTERED ([AssetApproverId] ASC),
    CONSTRAINT [UQ_AssetApprover_RoleEmp] UNIQUE NONCLUSTERED ([ApprovalRole] ASC, [EmpId] ASC),
    CONSTRAINT [CK_AssetApprover_Role] CHECK ([ApprovalRole]='Comptroller'),
    CONSTRAINT [CK_AssetApprover_Window] CHECK ([ValidTo] IS NULL OR [ValidFrom] IS NULL OR [ValidTo]>=[ValidFrom])
    );
    PRINT 'Created dbo.AssetApprover';
END
ELSE PRINT 'dbo.AssetApprover already exists - skipping.';
GO

IF OBJECT_ID(N'dbo.CompanyFaq', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[CompanyFaq]
    (
    [FaqId] int IDENTITY(1,1) NOT NULL,
    [Question] nvarchar(300) NOT NULL,
    [Answer] nvarchar(max) NOT NULL,
    [Category] nvarchar(100) NOT NULL CONSTRAINT [DF__CompanyFa__Categ__4BEC364B] DEFAULT ('General'),
    [SortOrder] int NOT NULL CONSTRAINT [DF__CompanyFa__SortO__4CE05A84] DEFAULT ((0)),
    [IsPublished] bit NOT NULL CONSTRAINT [DF__CompanyFa__IsPub__4DD47EBD] DEFAULT ((0)),
    [CreatedBy] int NULL,
    [CreatedAt] datetime2(7) NOT NULL CONSTRAINT [DF__CompanyFa__Creat__4EC8A2F6] DEFAULT (sysutcdatetime()),
    [UpdatedBy] int NULL,
    [UpdatedAt] datetime2(7) NOT NULL CONSTRAINT [DF__CompanyFa__Updat__4FBCC72F] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_CompanyFaq] PRIMARY KEY CLUSTERED ([FaqId] ASC)
    );
    PRINT 'Created dbo.CompanyFaq';
END
ELSE PRINT 'dbo.CompanyFaq already exists - skipping.';
GO

IF OBJECT_ID(N'dbo.CompanyPolicy', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[CompanyPolicy]
    (
    [PolicyId] int IDENTITY(1,1) NOT NULL,
    [Title] nvarchar(180) NOT NULL,
    [Slug] nvarchar(200) NOT NULL,
    [Summary] nvarchar(500) NOT NULL CONSTRAINT [DF__CompanyPo__Summa__538D5813] DEFAULT (''),
    [Body] nvarchar(max) NOT NULL CONSTRAINT [DF__CompanyPol__Body__54817C4C] DEFAULT (''),
    [Category] nvarchar(100) NOT NULL CONSTRAINT [DF__CompanyPo__Categ__5575A085] DEFAULT ('General'),
    [EffectiveDate] date NULL,
    [SortOrder] int NOT NULL CONSTRAINT [DF__CompanyPo__SortO__5669C4BE] DEFAULT ((0)),
    [IsPublished] bit NOT NULL CONSTRAINT [DF__CompanyPo__IsPub__575DE8F7] DEFAULT ((0)),
    [CreatedBy] int NULL,
    [CreatedAt] datetime2(7) NOT NULL CONSTRAINT [DF__CompanyPo__Creat__58520D30] DEFAULT (sysutcdatetime()),
    [UpdatedBy] int NULL,
    [UpdatedAt] datetime2(7) NOT NULL CONSTRAINT [DF__CompanyPo__Updat__59463169] DEFAULT (sysutcdatetime()),
    CONSTRAINT [PK_CompanyPolicy] PRIMARY KEY CLUSTERED ([PolicyId] ASC),
    CONSTRAINT [UQ_CompanyPolicy_Slug] UNIQUE NONCLUSTERED ([Slug] ASC)
    );
    PRINT 'Created dbo.CompanyPolicy';
END
ELSE PRINT 'dbo.CompanyPolicy already exists - skipping.';
GO

IF OBJECT_ID(N'dbo.UserAdAccountLink', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.[UserAdAccountLink]
    (
    [UserId] int NOT NULL,
    [AdAccountName] nvarchar(256) NULL,
    [AdAccountSid] nvarchar(184) NOT NULL,
    [CreatedDate] datetime2(0) NOT NULL CONSTRAINT [DF_UserAdAccountLink_CreatedDate] DEFAULT (getdate()),
    [ModifiedDate] datetime2(0) NULL,
    CONSTRAINT [PK_UserAdAccountLink] PRIMARY KEY CLUSTERED ([UserId] ASC)
    );
    PRINT 'Created dbo.UserAdAccountLink';
END
ELSE PRINT 'dbo.UserAdAccountLink already exists - skipping.';
GO

-- Indexes
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.AdminAlertBroadcast') AND name=N'IX_AdminAlertBroadcast_ExpiresAt')
    CREATE NONCLUSTERED INDEX [IX_AdminAlertBroadcast_ExpiresAt] ON dbo.[AdminAlertBroadcast] ([ExpiresAt] DESC);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.AssetRequest') AND name=N'IX_AssetRequest_Status_Department')
    CREATE NONCLUSTERED INDEX [IX_AssetRequest_Status_Department] ON dbo.[AssetRequest] ([Status] ASC, [DepartmentId] ASC) INCLUDE ([RequesterEmpId], [RequestType], [CreatedDate]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.AssetRequest') AND name=N'IX_AssetRequest_RequesterEmpId')
    CREATE NONCLUSTERED INDEX [IX_AssetRequest_RequesterEmpId] ON dbo.[AssetRequest] ([RequesterEmpId] ASC) INCLUDE ([Status], [RequestType], [CreatedDate]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.AssetRequestItem') AND name=N'IX_AssetRequestItem_AssetRequestId')
    CREATE NONCLUSTERED INDEX [IX_AssetRequestItem_AssetRequestId] ON dbo.[AssetRequestItem] ([AssetRequestId] ASC);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.AssetRequestItem') AND name=N'IX_AssetRequestItem_ReplacesItemId')
    CREATE NONCLUSTERED INDEX [IX_AssetRequestItem_ReplacesItemId] ON dbo.[AssetRequestItem] ([ReplacesItemId] ASC) WHERE ([ReplacesItemId] IS NOT NULL);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.AssetRequestAssessment') AND name=N'IX_AssetRequestAssessment_AssetRequestId')
    CREATE NONCLUSTERED INDEX [IX_AssetRequestAssessment_AssetRequestId] ON dbo.[AssetRequestAssessment] ([AssetRequestId] ASC);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.UserAdAccountLink') AND name=N'UX_UserAdAccountLink_AdAccountSid')
    CREATE UNIQUE NONCLUSTERED INDEX [UX_UserAdAccountLink_AdAccountSid] ON dbo.[UserAdAccountLink] ([AdAccountSid] ASC);
GO

-- Foreign keys
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AdminAlertAck_Broadcast' AND parent_object_id=OBJECT_ID(N'dbo.AdminAlertAck'))
    ALTER TABLE dbo.[AdminAlertAck] ADD CONSTRAINT [FK_AdminAlertAck_Broadcast] FOREIGN KEY ([BroadcastId]) REFERENCES dbo.[AdminAlertBroadcast] ([BroadcastId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequest_Requester' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequest'))
    ALTER TABLE dbo.[AssetRequest] ADD CONSTRAINT [FK_AssetRequest_Requester] FOREIGN KEY ([RequesterEmpId]) REFERENCES dbo.[Employee] ([EmpId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequest_Company' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequest'))
    ALTER TABLE dbo.[AssetRequest] ADD CONSTRAINT [FK_AssetRequest_Company] FOREIGN KEY ([ComId]) REFERENCES dbo.[Company] ([ComId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequest_Branch' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequest'))
    ALTER TABLE dbo.[AssetRequest] ADD CONSTRAINT [FK_AssetRequest_Branch] FOREIGN KEY ([BranchId]) REFERENCES dbo.[Branch] ([BranchId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequest_Department' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequest'))
    ALTER TABLE dbo.[AssetRequest] ADD CONSTRAINT [FK_AssetRequest_Department] FOREIGN KEY ([DepartmentId]) REFERENCES dbo.[Department] ([DeptId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequest_SubmittedBy' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequest'))
    ALTER TABLE dbo.[AssetRequest] ADD CONSTRAINT [FK_AssetRequest_SubmittedBy] FOREIGN KEY ([SubmittedByUserId]) REFERENCES dbo.[User] ([UserId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequestItem_Request' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequestItem'))
    ALTER TABLE dbo.[AssetRequestItem] ADD CONSTRAINT [FK_AssetRequestItem_Request] FOREIGN KEY ([AssetRequestId]) REFERENCES dbo.[AssetRequest] ([AssetRequestId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequestItem_Replaces' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequestItem'))
    ALTER TABLE dbo.[AssetRequestItem] ADD CONSTRAINT [FK_AssetRequestItem_Replaces] FOREIGN KEY ([ReplacesItemId]) REFERENCES dbo.[Item] ([ItemId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequestItem_Category' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequestItem'))
    ALTER TABLE dbo.[AssetRequestItem] ADD CONSTRAINT [FK_AssetRequestItem_Category] FOREIGN KEY ([RequestedCategoryId]) REFERENCES dbo.[ItemCategory] ([CategoryId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequestItem_Decided' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequestItem'))
    ALTER TABLE dbo.[AssetRequestItem] ADD CONSTRAINT [FK_AssetRequestItem_Decided] FOREIGN KEY ([DecidedItemId]) REFERENCES dbo.[Item] ([ItemId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequestItem_DecidedBy' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequestItem'))
    ALTER TABLE dbo.[AssetRequestItem] ADD CONSTRAINT [FK_AssetRequestItem_DecidedBy] FOREIGN KEY ([DecidedByUserId]) REFERENCES dbo.[User] ([UserId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequestAssessment_Request' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequestAssessment'))
    ALTER TABLE dbo.[AssetRequestAssessment] ADD CONSTRAINT [FK_AssetRequestAssessment_Request] FOREIGN KEY ([AssetRequestId]) REFERENCES dbo.[AssetRequest] ([AssetRequestId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequestAssessment_Item' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequestAssessment'))
    ALTER TABLE dbo.[AssetRequestAssessment] ADD CONSTRAINT [FK_AssetRequestAssessment_Item] FOREIGN KEY ([AssetRequestItemId]) REFERENCES dbo.[AssetRequestItem] ([AssetRequestItemId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequestAssessment_Condition' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequestAssessment'))
    ALTER TABLE dbo.[AssetRequestAssessment] ADD CONSTRAINT [FK_AssetRequestAssessment_Condition] FOREIGN KEY ([ConditionId]) REFERENCES dbo.[Condition] ([ConditionID]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequestAssessment_User' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequestAssessment'))
    ALTER TABLE dbo.[AssetRequestAssessment] ADD CONSTRAINT [FK_AssetRequestAssessment_User] FOREIGN KEY ([AssessedByUserId]) REFERENCES dbo.[User] ([UserId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequestApproval_Request' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequestApproval'))
    ALTER TABLE dbo.[AssetRequestApproval] ADD CONSTRAINT [FK_AssetRequestApproval_Request] FOREIGN KEY ([AssetRequestId]) REFERENCES dbo.[AssetRequest] ([AssetRequestId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequestApproval_User' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequestApproval'))
    ALTER TABLE dbo.[AssetRequestApproval] ADD CONSTRAINT [FK_AssetRequestApproval_User] FOREIGN KEY ([ApproverUserId]) REFERENCES dbo.[User] ([UserId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequestApproval_Emp' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequestApproval'))
    ALTER TABLE dbo.[AssetRequestApproval] ADD CONSTRAINT [FK_AssetRequestApproval_Emp] FOREIGN KEY ([ApproverEmpId]) REFERENCES dbo.[Employee] ([EmpId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetRequestApproval_ActedFor' AND parent_object_id=OBJECT_ID(N'dbo.AssetRequestApproval'))
    ALTER TABLE dbo.[AssetRequestApproval] ADD CONSTRAINT [FK_AssetRequestApproval_ActedFor] FOREIGN KEY ([ActedForEmpId]) REFERENCES dbo.[Employee] ([EmpId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetApprover_Employee' AND parent_object_id=OBJECT_ID(N'dbo.AssetApprover'))
    ALTER TABLE dbo.[AssetApprover] ADD CONSTRAINT [FK_AssetApprover_Employee] FOREIGN KEY ([EmpId]) REFERENCES dbo.[Employee] ([EmpId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_AssetApprover_User' AND parent_object_id=OBJECT_ID(N'dbo.AssetApprover'))
    ALTER TABLE dbo.[AssetApprover] ADD CONSTRAINT [FK_AssetApprover_User] FOREIGN KEY ([CreatedByUserId]) REFERENCES dbo.[User] ([UserId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name=N'FK_UserAdAccountLink_User' AND parent_object_id=OBJECT_ID(N'dbo.UserAdAccountLink'))
    ALTER TABLE dbo.[UserAdAccountLink] ADD CONSTRAINT [FK_UserAdAccountLink_User] FOREIGN KEY ([UserId]) REFERENCES dbo.[User] ([UserId]) ON DELETE CASCADE;
GO
