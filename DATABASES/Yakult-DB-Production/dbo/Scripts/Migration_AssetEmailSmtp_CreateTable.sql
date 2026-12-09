/*
    Migration_AssetEmailSmtp_CreateTable.sql

    Purpose
        The mail server settings for the Request Portal's asset request emails, edited on the portal's
        Email Notifications page (SMTP server tab, developer accounts only).

        dbo.AssetEmailSmtp   one row (SmtpId = 1): server, port, SSL, sender address and name, and the
                             time the portal waits for the server. When there is no row, the portal uses the
                             Smtp section of its configuration (appsettings.Local.json).

        A login (user name and password) is never stored here. If a mail server needs one, it stays in
        the portal's configuration file.

    Safe to run more than once. Creates one table and changes no existing data.
*/
SET NOCOUNT ON;

IF OBJECT_ID('dbo.AssetEmailSmtp', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AssetEmailSmtp
    (
        SmtpId          TINYINT       NOT NULL,
        Host            NVARCHAR(255) NOT NULL,
        Port            INT           NOT NULL,
        EnableSsl       BIT           NOT NULL CONSTRAINT DF_AssetEmailSmtp_EnableSsl DEFAULT (0),
        FromAddress     NVARCHAR(255) NOT NULL,
        FromName        NVARCHAR(100) NULL,
        TimeoutSeconds  INT           NOT NULL CONSTRAINT DF_AssetEmailSmtp_Timeout DEFAULT (30),
        UpdatedAt       DATETIME2(2)  NOT NULL CONSTRAINT DF_AssetEmailSmtp_UpdatedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedByUserId INT           NULL,
        CONSTRAINT PK_AssetEmailSmtp PRIMARY KEY CLUSTERED (SmtpId),
        CONSTRAINT CK_AssetEmailSmtp_SingleRow CHECK (SmtpId = 1),
        CONSTRAINT CK_AssetEmailSmtp_Port CHECK (Port BETWEEN 1 AND 65535),
        CONSTRAINT CK_AssetEmailSmtp_Timeout CHECK (TimeoutSeconds BETWEEN 5 AND 120),
        CONSTRAINT FK_AssetEmailSmtp_User FOREIGN KEY (UpdatedByUserId) REFERENCES dbo.[User](UserId)
    );
    PRINT 'Created dbo.AssetEmailSmtp.';
END
ELSE PRINT 'dbo.AssetEmailSmtp already exists.';
GO
