/*
    Migration_AssetFulfillment_CreateTables.sql

    Purpose
        Asset Management: what happens after an asset request is Approved. IT receives the units (IN),
        issues them to the requester or the department (OUT), and for a replacement takes the old asset back.

        The real inventory rows (dbo.Item, dbo.Inventory, dbo.[Set], dbo.SetItem, dbo.Request,
        dbo.ItemAuditTrail) are written the same way the desktop's Bulk Deploy writes them. These tables only
        record WHICH request each unit belongs to, who received and signed for it, and the old asset's return.

        dbo.AssetFulfillmentUnit    one row per physical unit received for a request line
        dbo.AssetFulfillmentReturn  one row per replaced asset taken back
        dbo.vw_AssetFulfillment     where each approved request stands (ToReceive, PartiallyReceived, ToIssue,
                                    ToRetrieve, Completed). Both portals read it.

    Safe to run more than once. Creates tables and a view, changes no existing data.
*/
SET NOCOUNT ON;

IF OBJECT_ID('dbo.AssetRequest', 'U') IS NULL OR OBJECT_ID('dbo.AssetRequestItem', 'U') IS NULL
BEGIN
    PRINT 'The asset request tables do not exist. Run Migration_AssetRequest_CreateTables.sql first.';
    RETURN;
END

-- 1. One row per unit received ------------------------------------------------------------------
IF OBJECT_ID('dbo.AssetFulfillmentUnit', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AssetFulfillmentUnit
    (
        UnitId             INT           IDENTITY(1,1) NOT NULL,
        AssetRequestId     INT           NOT NULL,
        AssetRequestItemId INT           NOT NULL,
        ItemId             INT           NOT NULL,          -- the registered unit (dbo.Item)
        SerialNumber       NVARCHAR(100) NULL,
        Status             VARCHAR(10)   NOT NULL CONSTRAINT DF_AssetFulfillmentUnit_Status DEFAULT ('InStock'),
        CreatedItem        BIT           NOT NULL CONSTRAINT DF_AssetFulfillmentUnit_CreatedItem DEFAULT (1),
        Remarks            NVARCHAR(500) NULL,

        ReceivedAt         DATETIME2(2)  NOT NULL CONSTRAINT DF_AssetFulfillmentUnit_ReceivedAt DEFAULT (SYSUTCDATETIME()),
        ReceivedByUserId   INT           NOT NULL,

        -- Issue (OUT)
        IssuedAt           DATETIME2(2)  NULL,
        IssuedByUserId     INT           NULL,
        IssuedToEmpId      INT           NULL,              -- NULL when issued to a department
        IssuedToComId      INT           NULL,
        IssuedToBranchId   INT           NULL,
        IssuedToDeptId     INT           NULL,
        SetId              INT           NULL,
        ReqId              INT           NULL,

        -- The receiver's e-signature (same layout as the approval signatures)
        ReceiverName       NVARCHAR(150) NULL,
        SignatureData      NVARCHAR(MAX) NULL,
        SignatureSource    VARCHAR(10)   NULL,
        SignatureFileName  NVARCHAR(255) NULL,

        CONSTRAINT PK_AssetFulfillmentUnit PRIMARY KEY CLUSTERED (UnitId),
        CONSTRAINT UQ_AssetFulfillmentUnit_Item UNIQUE (ItemId),
        CONSTRAINT CK_AssetFulfillmentUnit_Status CHECK (Status IN ('InStock', 'Issued')),
        CONSTRAINT CK_AssetFulfillmentUnit_Issued CHECK
            (   (Status = 'InStock' AND IssuedAt IS NULL)
             OR (Status = 'Issued' AND IssuedAt IS NOT NULL AND SetId IS NOT NULL AND ReqId IS NOT NULL
                 AND SignatureData IS NOT NULL AND SignatureSource IS NOT NULL)),
        CONSTRAINT FK_AssetFulfillmentUnit_Request FOREIGN KEY (AssetRequestId)     REFERENCES dbo.AssetRequest(AssetRequestId),
        CONSTRAINT FK_AssetFulfillmentUnit_Line    FOREIGN KEY (AssetRequestItemId) REFERENCES dbo.AssetRequestItem(AssetRequestItemId),
        CONSTRAINT FK_AssetFulfillmentUnit_Item    FOREIGN KEY (ItemId)             REFERENCES dbo.Item(ItemId),
        CONSTRAINT FK_AssetFulfillmentUnit_Receiver FOREIGN KEY (ReceivedByUserId)  REFERENCES dbo.[User](UserId),
        CONSTRAINT FK_AssetFulfillmentUnit_Issuer  FOREIGN KEY (IssuedByUserId)     REFERENCES dbo.[User](UserId),
        CONSTRAINT FK_AssetFulfillmentUnit_Emp     FOREIGN KEY (IssuedToEmpId)      REFERENCES dbo.Employee(EmpId),
        CONSTRAINT FK_AssetFulfillmentUnit_Set     FOREIGN KEY (SetId)              REFERENCES dbo.[Set](SetId),
        CONSTRAINT FK_AssetFulfillmentUnit_Req     FOREIGN KEY (ReqId)              REFERENCES dbo.Request(ReqId)
    );
    CREATE INDEX IX_AssetFulfillmentUnit_Request ON dbo.AssetFulfillmentUnit (AssetRequestId, AssetRequestItemId);
    PRINT 'Created dbo.AssetFulfillmentUnit.';
END
ELSE PRINT 'dbo.AssetFulfillmentUnit already exists.';

-- 2. One row per replaced asset taken back -------------------------------------------------------
IF OBJECT_ID('dbo.AssetFulfillmentReturn', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AssetFulfillmentReturn
    (
        ReturnId           INT           IDENTITY(1,1) NOT NULL,
        AssetRequestId     INT           NOT NULL,
        AssetRequestItemId INT           NOT NULL,          -- the replacement line
        ItemId             INT           NOT NULL,          -- the old asset that came back
        ReturnedAt         DATETIME2(2)  NOT NULL CONSTRAINT DF_AssetFulfillmentReturn_ReturnedAt DEFAULT (SYSUTCDATETIME()),
        ReceivedByUserId   INT           NOT NULL,
        ReturnedByName     NVARCHAR(150) NULL,
        Decision           VARCHAR(10)   NOT NULL,          -- Keep | Dispose | Sell
        DecisionId         INT           NULL,              -- dbo.ItemLifecycleDecision, for Dispose and Sell
        RecipientName      NVARCHAR(150) NULL,
        SaleAmount         DECIMAL(18,2) NULL,
        Remarks            NVARCHAR(500) NULL,

        CONSTRAINT PK_AssetFulfillmentReturn PRIMARY KEY CLUSTERED (ReturnId),
        CONSTRAINT UQ_AssetFulfillmentReturn_Line UNIQUE (AssetRequestItemId),
        CONSTRAINT CK_AssetFulfillmentReturn_Decision CHECK (Decision IN ('Keep', 'Dispose', 'Sell')),
        CONSTRAINT FK_AssetFulfillmentReturn_Request FOREIGN KEY (AssetRequestId)     REFERENCES dbo.AssetRequest(AssetRequestId),
        CONSTRAINT FK_AssetFulfillmentReturn_Line    FOREIGN KEY (AssetRequestItemId) REFERENCES dbo.AssetRequestItem(AssetRequestItemId),
        CONSTRAINT FK_AssetFulfillmentReturn_Item    FOREIGN KEY (ItemId)             REFERENCES dbo.Item(ItemId),
        CONSTRAINT FK_AssetFulfillmentReturn_User    FOREIGN KEY (ReceivedByUserId)   REFERENCES dbo.[User](UserId)
    );
    CREATE INDEX IX_AssetFulfillmentReturn_Request ON dbo.AssetFulfillmentReturn (AssetRequestId);
    PRINT 'Created dbo.AssetFulfillmentReturn.';
END
ELSE PRINT 'dbo.AssetFulfillmentReturn already exists.';
GO

-- 3. Where each approved request stands ----------------------------------------------------------
CREATE OR ALTER VIEW dbo.vw_AssetFulfillment
AS
SELECT  r.AssetRequestId,
        r.RequestNumber,
        x.RequiredUnits,
        ISNULL(u.ReceivedUnits, 0) AS ReceivedUnits,
        ISNULL(u.IssuedUnits, 0)   AS IssuedUnits,
        x.ReplaceLines,
        ISNULL(t.ReturnedLines, 0) AS ReturnedLines,
        CASE
            WHEN ISNULL(u.ReceivedUnits, 0) = 0                                  THEN 'ToReceive'
            WHEN ISNULL(u.ReceivedUnits, 0) < x.RequiredUnits                    THEN 'PartiallyReceived'
            WHEN ISNULL(u.IssuedUnits, 0)   < x.RequiredUnits                    THEN 'ToIssue'
            WHEN ISNULL(t.ReturnedLines, 0) < x.ReplaceLines                     THEN 'ToRetrieve'
            ELSE 'Completed'
        END AS Stage
FROM dbo.AssetRequest r
CROSS APPLY (SELECT SUM(COALESCE(i.DecidedQuantity, i.RequestedQuantity)) AS RequiredUnits,
                    SUM(CASE WHEN i.ReplacesItemId IS NOT NULL THEN 1 ELSE 0 END) AS ReplaceLines
             FROM dbo.AssetRequestItem i
             WHERE i.AssetRequestId = r.AssetRequestId) x
OUTER APPLY (SELECT COUNT(*) AS ReceivedUnits,
                    SUM(CASE WHEN fu.Status = 'Issued' THEN 1 ELSE 0 END) AS IssuedUnits
             FROM dbo.AssetFulfillmentUnit fu
             WHERE fu.AssetRequestId = r.AssetRequestId) u
OUTER APPLY (SELECT COUNT(*) AS ReturnedLines
             FROM dbo.AssetFulfillmentReturn fr
             WHERE fr.AssetRequestId = r.AssetRequestId) t
WHERE r.Status = 'Approved';
GO
PRINT 'dbo.vw_AssetFulfillment is up to date.';
