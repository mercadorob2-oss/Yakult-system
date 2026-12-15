/*
    Migration_AssetRequest_ReplacementAssessment.sql

    Purpose
        A replacement now starts with an IT assessment, before the requester completes the form:

            1. The requester sends an assessment request for the asset or assets. Status 'PendingAssessment'.
               An email goes to every IT Supervisor and to the IT support mailbox, with a link to the request.
            2. IT assesses the asset and gives the requester a verbal recommendation.
            3. The requester completes the request with the reason and the IT recommendation. The request then
               goes to the normal chain: Supervisor -> Manager -> IT review -> Comptroller.

        This script:
          - allows the status 'PendingAssessment' (CK_AssetRequest_Status)
          - adds AssessmentNote: the requester's short problem description, sent with the assessment email
          - adds ITRecommendation: the IT recommendation the requester types when completing the request

    Run it before the Systems Portal and the Request Portal that use these columns are deployed.
    Safe to run more than once: each step checks first.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('dbo.AssetRequest', 'U') IS NULL
BEGIN
    PRINT 'The asset request tables do not exist. Run Migration_AssetRequest_CreateTables.sql first.';
    RETURN;
END

IF COL_LENGTH('dbo.AssetRequest', 'AssessmentNote') IS NULL
BEGIN
    ALTER TABLE dbo.AssetRequest ADD AssessmentNote NVARCHAR(1000) NULL;
    PRINT 'Added AssetRequest.AssessmentNote.';
END

IF COL_LENGTH('dbo.AssetRequest', 'ITRecommendation') IS NULL
BEGIN
    ALTER TABLE dbo.AssetRequest ADD ITRecommendation NVARCHAR(1000) NULL;
    PRINT 'Added AssetRequest.ITRecommendation.';
END

IF EXISTS (SELECT 1 FROM sys.check_constraints
           WHERE parent_object_id = OBJECT_ID('dbo.AssetRequest')
             AND name = 'CK_AssetRequest_Status'
             AND definition NOT LIKE '%PendingAssessment%')
BEGIN
    ALTER TABLE dbo.AssetRequest DROP CONSTRAINT CK_AssetRequest_Status;
    PRINT 'Dropped the old CK_AssetRequest_Status.';
END

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE parent_object_id = OBJECT_ID('dbo.AssetRequest')
                 AND name = 'CK_AssetRequest_Status')
BEGIN
    ALTER TABLE dbo.AssetRequest WITH CHECK
        ADD CONSTRAINT CK_AssetRequest_Status CHECK
            (Status IN ('PendingAssessment', 'PendingSupervisor', 'PendingIT', 'PendingManager', 'PendingComptroller',
                        'Approved', 'Rejected', 'Cancelled'));
    PRINT 'Added CK_AssetRequest_Status with PendingAssessment.';
END
