/*
    Migration_AssetFulfillment_SharedSignature.sql

    Purpose
        Asset Management stored the receiver's e-signature on every issued unit, so issuing 20 units in one
        handover saved the same image 20 times. This stores the signature once per handover (per Set) in
        dbo.AssetFulfillmentSignature, and each unit points to it with SignatureId.

    Run after
        Migration_AssetFulfillment_CreateTables.sql

    What it does
        1. Creates dbo.AssetFulfillmentSignature.
        2. Adds dbo.AssetFulfillmentUnit.SignatureId (FK to it).
        3. Moves the signatures already saved on issued units into the new table, one row per Set, and points
           those units at it. The old per-unit copies are then cleared to free the space.
        4. Replaces CK_AssetFulfillmentUnit_Issued so an issued unit needs a SignatureId. Old rows that still
           carry SignatureData directly are also accepted, so the constraint never rejects existing data.

    Safe to run more than once. Existing data is kept: every signature is copied before the old copy is cleared.
    Run it inside a transaction in SSMS first if you want a dry run (add BEGIN TRAN at the top, ROLLBACK at the end).
*/
SET NOCOUNT ON;

IF OBJECT_ID('dbo.AssetFulfillmentUnit', 'U') IS NULL
BEGIN
    PRINT 'dbo.AssetFulfillmentUnit does not exist. Run Migration_AssetFulfillment_CreateTables.sql first.';
    RETURN;
END

-- 1. One row per handover signature -------------------------------------------------------------
IF OBJECT_ID('dbo.AssetFulfillmentSignature', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AssetFulfillmentSignature
    (
        SignatureId       INT           IDENTITY(1,1) NOT NULL,
        SetId             INT           NULL,               -- the dispatched Set this handover created
        ReceiverName      NVARCHAR(150) NULL,
        SignatureData     NVARCHAR(MAX) NOT NULL,
        SignatureSource   VARCHAR(10)   NOT NULL,
        SignatureFileName NVARCHAR(255) NULL,
        CreatedAt         DATETIME2(2)  NOT NULL CONSTRAINT DF_AssetFulfillmentSignature_CreatedAt DEFAULT (SYSUTCDATETIME()),

        CONSTRAINT PK_AssetFulfillmentSignature PRIMARY KEY CLUSTERED (SignatureId),
        CONSTRAINT FK_AssetFulfillmentSignature_Set FOREIGN KEY (SetId) REFERENCES dbo.[Set](SetId)
    );
    CREATE INDEX IX_AssetFulfillmentSignature_Set ON dbo.AssetFulfillmentSignature (SetId);
    PRINT 'Created dbo.AssetFulfillmentSignature.';
END
ELSE PRINT 'dbo.AssetFulfillmentSignature already exists.';

-- 2. Each unit points to its handover's signature ----------------------------------------------
IF COL_LENGTH('dbo.AssetFulfillmentUnit', 'SignatureId') IS NULL
BEGIN
    ALTER TABLE dbo.AssetFulfillmentUnit ADD SignatureId INT NULL;
    PRINT 'Added dbo.AssetFulfillmentUnit.SignatureId.';
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_AssetFulfillmentUnit_Signature')
    ALTER TABLE dbo.AssetFulfillmentUnit
        ADD CONSTRAINT FK_AssetFulfillmentUnit_Signature
        FOREIGN KEY (SignatureId) REFERENCES dbo.AssetFulfillmentSignature(SignatureId);
GO

-- 3. Move the signatures already saved on units ------------------------------------------------
-- One new row per Set, taken from the first unit of that Set (every unit of a Set carries the same signature).
IF EXISTS (SELECT 1 FROM dbo.AssetFulfillmentUnit WHERE SignatureData IS NOT NULL AND SignatureId IS NULL)
BEGIN
    BEGIN TRY
        BEGIN TRAN;

        INSERT INTO dbo.AssetFulfillmentSignature (SetId, ReceiverName, SignatureData, SignatureSource, SignatureFileName)
        SELECT u.SetId, u.ReceiverName, u.SignatureData, u.SignatureSource, u.SignatureFileName
        FROM dbo.AssetFulfillmentUnit u
        WHERE u.SignatureData IS NOT NULL
          AND u.SignatureId IS NULL
          AND u.UnitId = (SELECT MIN(f.UnitId) FROM dbo.AssetFulfillmentUnit f
                          WHERE f.SetId = u.SetId AND f.SignatureData IS NOT NULL AND f.SignatureId IS NULL);

        UPDATE u
        SET u.SignatureId = s.SignatureId
        FROM dbo.AssetFulfillmentUnit u
        JOIN dbo.AssetFulfillmentSignature s ON s.SetId = u.SetId
        WHERE u.SignatureData IS NOT NULL AND u.SignatureId IS NULL;

        -- Clear the old per-unit copies only for rows that now have a SignatureId.
        UPDATE dbo.AssetFulfillmentUnit
        SET SignatureData = NULL, SignatureSource = NULL, SignatureFileName = NULL
        WHERE SignatureId IS NOT NULL AND SignatureData IS NOT NULL;

        COMMIT TRAN;
        PRINT 'Existing signatures moved to dbo.AssetFulfillmentSignature.';
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK TRAN;
        THROW;
    END CATCH
END
ELSE PRINT 'No unit signatures to move.';
GO

-- 4. An issued unit needs a signature, either shared (SignatureId) or an old per-unit copy -----------
-- The old per-unit columns (SignatureData / SignatureSource / SignatureFileName) are kept so nothing is dropped.
IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_AssetFulfillmentUnit_Issued' AND parent_object_id = OBJECT_ID('dbo.AssetFulfillmentUnit'))
    ALTER TABLE dbo.AssetFulfillmentUnit DROP CONSTRAINT CK_AssetFulfillmentUnit_Issued;
GO

ALTER TABLE dbo.AssetFulfillmentUnit WITH CHECK
    ADD CONSTRAINT CK_AssetFulfillmentUnit_Issued CHECK
        (   (Status = 'InStock' AND IssuedAt IS NULL)
         OR (Status = 'Issued' AND IssuedAt IS NOT NULL AND SetId IS NOT NULL AND ReqId IS NOT NULL
             AND (SignatureId IS NOT NULL OR (SignatureData IS NOT NULL AND SignatureSource IS NOT NULL))));
GO
PRINT 'dbo.AssetFulfillmentUnit now shares one signature per handover.';
