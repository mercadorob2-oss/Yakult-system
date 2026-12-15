-- Migration_Capture_YIMSPROD_UnscriptedObjects.sql
-- Objects that exist on YIMS_PROD but had no migration script in the repo.
-- Captured from YIMS_PROD metadata so the repo can rebuild that database.
--
-- Every step is guarded. On YIMS_PROD it changes nothing, because everything here already exists.
-- Run on DEV only if DEV should get these objects. That is a separate decision.
-- Run with: sqlcmd -I -b (QUOTED_IDENTIFIER must be ON for the filtered index).
--
-- Not captured: dbo.sp_RepairPortal_SetAttachmentThumbnail. It is WITH ENCRYPTION on YIMS_PROD,
-- so its body cannot be read from the database. Its source has to be recovered separately.
-- Not captured: dbo.Set.CurrentEmployeeId and FK_Set_CurrentEmployee. Migration_Set_AddCurrentEmployeeId.sql covers them.

-- 1. dbo.ParentTag
IF OBJECT_ID('dbo.ParentTag', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ParentTag (
        ParentTagId INT            IDENTITY (1, 1) NOT NULL,
        Name        NVARCHAR (100) NOT NULL,
        Description NVARCHAR (400) NULL,
        Active      BIT            NOT NULL CONSTRAINT DF_ParentTag_Active DEFAULT (1),
        DateCreated DATETIME       NOT NULL CONSTRAINT DF_ParentTag_DateCreated DEFAULT (GETDATE()),
        CreatedBy   INT            NOT NULL,
        CONSTRAINT PK_ParentTag PRIMARY KEY CLUSTERED (ParentTagId),
        CONSTRAINT UQ_ParentTag_Name UNIQUE (Name)
    );
END
GO

-- 2. dbo.ItemCategory.ParentTagId and its foreign key
IF COL_LENGTH('dbo.ItemCategory', 'ParentTagId') IS NULL
    ALTER TABLE dbo.ItemCategory ADD ParentTagId INT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_ItemCategory_ParentTag')
    ALTER TABLE dbo.ItemCategory ADD CONSTRAINT FK_ItemCategory_ParentTag
        FOREIGN KEY (ParentTagId) REFERENCES dbo.ParentTag (ParentTagId);
GO

-- 3. dbo.Distributor: company link and independence flag
IF COL_LENGTH('dbo.Distributor', 'ComId') IS NULL
    ALTER TABLE dbo.Distributor ADD ComId INT NULL;
GO
IF COL_LENGTH('dbo.Distributor', 'IsIndependent') IS NULL
    ALTER TABLE dbo.Distributor ADD IsIndependent BIT NOT NULL CONSTRAINT DF_Distributor_IsIndependent DEFAULT (1);
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_Distributor_Company')
    ALTER TABLE dbo.Distributor ADD CONSTRAINT FK_Distributor_Company
        FOREIGN KEY (ComId) REFERENCES dbo.Company (ComId);
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_Distributor_IsIndependent_ComId')
    ALTER TABLE dbo.Distributor ADD CONSTRAINT CK_Distributor_IsIndependent_ComId
        CHECK (IsIndependent = 0 OR ComId IS NULL);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_Distributor_ComId' AND object_id = OBJECT_ID('dbo.Distributor'))
    CREATE UNIQUE NONCLUSTERED INDEX UX_Distributor_ComId ON dbo.Distributor (ComId) WHERE ComId IS NOT NULL;
GO

-- 4. RowGuid on three attachment tables.
-- Added as nullable first and filled, so existing rows get distinct GUIDs.
-- (ADD ... DEFAULT (NEWID()) would give every existing row the same value.)
IF COL_LENGTH('dbo.ReceiptSetDocumentImage', 'RowGuid') IS NULL
    ALTER TABLE dbo.ReceiptSetDocumentImage ADD RowGuid UNIQUEIDENTIFIER NULL;
GO
IF EXISTS (SELECT 1 FROM dbo.ReceiptSetDocumentImage WHERE RowGuid IS NULL)
    UPDATE dbo.ReceiptSetDocumentImage SET RowGuid = NEWID() WHERE RowGuid IS NULL;
GO
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.ReceiptSetDocumentImage') AND name = 'RowGuid' AND is_nullable = 1)
    ALTER TABLE dbo.ReceiptSetDocumentImage ALTER COLUMN RowGuid UNIQUEIDENTIFIER NOT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE parent_object_id = OBJECT_ID('dbo.ReceiptSetDocumentImage') AND COL_NAME(parent_object_id, parent_column_id) = 'RowGuid')
    ALTER TABLE dbo.ReceiptSetDocumentImage ADD CONSTRAINT DF_ReceiptSetDocumentImage_RowGuid DEFAULT (NEWID()) FOR RowGuid;
GO
IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = 'UQ_ReceiptSetDocumentImage_RowGuid')
    ALTER TABLE dbo.ReceiptSetDocumentImage ADD CONSTRAINT UQ_ReceiptSetDocumentImage_RowGuid UNIQUE (RowGuid);
GO

IF COL_LENGTH('dbo.RepairPartAttachment', 'RowGuid') IS NULL
    ALTER TABLE dbo.RepairPartAttachment ADD RowGuid UNIQUEIDENTIFIER NULL;
GO
IF EXISTS (SELECT 1 FROM dbo.RepairPartAttachment WHERE RowGuid IS NULL)
    UPDATE dbo.RepairPartAttachment SET RowGuid = NEWID() WHERE RowGuid IS NULL;
GO
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.RepairPartAttachment') AND name = 'RowGuid' AND is_nullable = 1)
    ALTER TABLE dbo.RepairPartAttachment ALTER COLUMN RowGuid UNIQUEIDENTIFIER NOT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE parent_object_id = OBJECT_ID('dbo.RepairPartAttachment') AND COL_NAME(parent_object_id, parent_column_id) = 'RowGuid')
    ALTER TABLE dbo.RepairPartAttachment ADD CONSTRAINT DF_RepairPartAttachment_RowGuid DEFAULT (NEWID()) FOR RowGuid;
GO
IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = 'UQ_RepairPartAttachment_RowGuid')
    ALTER TABLE dbo.RepairPartAttachment ADD CONSTRAINT UQ_RepairPartAttachment_RowGuid UNIQUE (RowGuid);
GO

IF COL_LENGTH('dbo.RepairTicketAttachment', 'RowGuid') IS NULL
    ALTER TABLE dbo.RepairTicketAttachment ADD RowGuid UNIQUEIDENTIFIER NULL;
GO
IF EXISTS (SELECT 1 FROM dbo.RepairTicketAttachment WHERE RowGuid IS NULL)
    UPDATE dbo.RepairTicketAttachment SET RowGuid = NEWID() WHERE RowGuid IS NULL;
GO
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.RepairTicketAttachment') AND name = 'RowGuid' AND is_nullable = 1)
    ALTER TABLE dbo.RepairTicketAttachment ALTER COLUMN RowGuid UNIQUEIDENTIFIER NOT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE parent_object_id = OBJECT_ID('dbo.RepairTicketAttachment') AND COL_NAME(parent_object_id, parent_column_id) = 'RowGuid')
    ALTER TABLE dbo.RepairTicketAttachment ADD CONSTRAINT DF_RepairTicketAttachment_RowGuid DEFAULT (NEWID()) FOR RowGuid;
GO
IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = 'UQ_RepairTicketAttachment_RowGuid')
    ALTER TABLE dbo.RepairTicketAttachment ADD CONSTRAINT UQ_RepairTicketAttachment_RowGuid UNIQUE (RowGuid);
GO

PRINT 'Capture of unscripted YIMS_PROD objects complete.';
GO
