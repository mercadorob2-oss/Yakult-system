/*
    Migration_MailSendingPause_CreateTable.sql

    Purpose
        A single on/off switch for ALL outgoing mail from the Request Portal: asset request emails
        and cartridge request notifications (Send Notifications page). Turned on or off from the
        SMTP server page (developer accounts only).

        dbo.MailSendingPause   one row (PauseId = 1). IsPaused = 1 means no mail is sent.
                               When there is no row, mail is sent as before.

    Safe to run more than once. Creates one table and changes no existing data.
*/
SET NOCOUNT ON;

IF OBJECT_ID('dbo.MailSendingPause', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.MailSendingPause
    (
        PauseId         TINYINT      NOT NULL,
        IsPaused        BIT          NOT NULL CONSTRAINT DF_MailSendingPause_IsPaused DEFAULT (0),
        UpdatedAt       DATETIME2(2) NOT NULL CONSTRAINT DF_MailSendingPause_UpdatedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedByUserId INT          NULL,
        CONSTRAINT PK_MailSendingPause PRIMARY KEY CLUSTERED (PauseId),
        CONSTRAINT CK_MailSendingPause_SingleRow CHECK (PauseId = 1),
        CONSTRAINT FK_MailSendingPause_User FOREIGN KEY (UpdatedByUserId) REFERENCES dbo.[User](UserId)
    );
    PRINT 'Created dbo.MailSendingPause.';
END
ELSE PRINT 'dbo.MailSendingPause already exists.';
GO
