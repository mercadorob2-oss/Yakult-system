/*
    Migration_AssetEmail_CreateTables.sql

    Purpose
        Emails to the people an asset request is waiting on (Supervisor, IT, Manager, Comptroller, and IT when a request
        is approved). Both portals use these two tables:

        dbo.AssetEmailSetting   the on/off switch an administrator sets on the Email Notifications page
                                (key 'Enabled', value 'true' or 'false'). When there is no row, the portals use the
                                AssetEmail:Enabled setting in their configuration.
        dbo.AssetEmailLog       one row per email: sent, failed (with the reason) or skipped (for example, the person
                                has no email address on file). Shown on the Email Notifications page.

    Safe to run more than once. Creates tables only, changes no existing data. No foreign key points at
    dbo.AssetRequest, so the log survives if a request is ever removed.
*/
SET NOCOUNT ON;

IF OBJECT_ID('dbo.AssetEmailSetting', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AssetEmailSetting
    (
        SettingKey      NVARCHAR(50)  NOT NULL,
        SettingValue    NVARCHAR(200) NOT NULL,
        UpdatedAt       DATETIME2(2)  NOT NULL CONSTRAINT DF_AssetEmailSetting_UpdatedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedByUserId INT           NULL,
        CONSTRAINT PK_AssetEmailSetting PRIMARY KEY CLUSTERED (SettingKey),
        CONSTRAINT FK_AssetEmailSetting_User FOREIGN KEY (UpdatedByUserId) REFERENCES dbo.[User](UserId)
    );
    PRINT 'Created dbo.AssetEmailSetting.';
END
ELSE PRINT 'dbo.AssetEmailSetting already exists.';

IF OBJECT_ID('dbo.AssetEmailLog', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AssetEmailLog
    (
        LogId            INT           IDENTITY(1,1) NOT NULL,
        CreatedAt        DATETIME2(2)  NOT NULL CONSTRAINT DF_AssetEmailLog_CreatedAt DEFAULT (SYSUTCDATETIME()),
        Portal           VARCHAR(20)   NOT NULL CONSTRAINT DF_AssetEmailLog_Portal DEFAULT ('RequestPortal'),
        AssetRequestId   INT           NULL,
        RequestNumber    NVARCHAR(30)  NULL,
        EmailKind        NVARCHAR(30)  NOT NULL,       -- ASSET_PENDING_SUPERVISOR, ASSET_PENDING_IT, ASSET_PENDING_MANAGER, ASSET_PENDING_COMPTROLLER, ASSET_FULFILL_READY, ASSET_REJECTED, TEST
        RecipientUserId  INT           NULL,
        RecipientName    NVARCHAR(150) NULL,
        RecipientAddress NVARCHAR(255) NULL,
        Subject          NVARCHAR(300) NOT NULL,
        Status           VARCHAR(10)   NOT NULL,       -- Sent | Failed | Skipped
        Detail           NVARCHAR(500) NULL,           -- the error, or why it was skipped
        CONSTRAINT PK_AssetEmailLog PRIMARY KEY CLUSTERED (LogId),
        CONSTRAINT CK_AssetEmailLog_Status CHECK (Status IN ('Sent', 'Failed', 'Skipped'))
    );
    CREATE INDEX IX_AssetEmailLog_CreatedAt ON dbo.AssetEmailLog (CreatedAt DESC);
    CREATE INDEX IX_AssetEmailLog_Request ON dbo.AssetEmailLog (AssetRequestId);
    PRINT 'Created dbo.AssetEmailLog.';
END
ELSE PRINT 'dbo.AssetEmailLog already exists.';
GO
