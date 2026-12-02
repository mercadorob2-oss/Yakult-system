-- AD account link storage.
--
-- Background: dbo.[User] carries an encrypted INSTEAD OF UPDATE trigger
-- (trg_User_PrivilegeFlagsGuard). It re-issues every update with an explicit
-- column list that predates the AdAccountName/AdAccountSid columns added by
-- Migration_User_AddAdAccountLink.sql, so those two columns were silently
-- discarded on every save (no error, row count still 1).
--
-- The guard trigger is a deliberate privilege-flag control and cannot be read or
-- safely rewritten, so the AD link is stored in its own table instead. This keeps
-- the guard untouched and makes the link writable again.
IF OBJECT_ID('dbo.UserAdAccountLink', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.UserAdAccountLink
    (
        UserId        INT           NOT NULL,
        AdAccountName NVARCHAR(256) NULL,
        AdAccountSid  NVARCHAR(184) NOT NULL,
        CreatedDate   DATETIME2(0)  NOT NULL CONSTRAINT DF_UserAdAccountLink_CreatedDate DEFAULT (GETDATE()),
        ModifiedDate  DATETIME2(0)  NULL,
        CONSTRAINT PK_UserAdAccountLink PRIMARY KEY CLUSTERED (UserId),
        CONSTRAINT FK_UserAdAccountLink_User FOREIGN KEY (UserId) REFERENCES dbo.[User](UserId) ON DELETE CASCADE
    );
END;

GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID('dbo.UserAdAccountLink') AND name = 'UX_UserAdAccountLink_AdAccountSid'
)
BEGIN
    CREATE UNIQUE NONCLUSTERED INDEX UX_UserAdAccountLink_AdAccountSid
        ON dbo.UserAdAccountLink(AdAccountSid);
END;

GO

-- Carry over any link that did reach the legacy columns before the guard
-- trigger started dropping them. The legacy filtered unique index already
-- guarantees no duplicate SIDs, so this cannot violate the new unique index.
INSERT INTO dbo.UserAdAccountLink (UserId, AdAccountName, AdAccountSid)
SELECT u.UserId, u.AdAccountName, u.AdAccountSid
FROM dbo.[User] u
WHERE u.AdAccountSid IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM dbo.UserAdAccountLink l WHERE l.UserId = u.UserId);
