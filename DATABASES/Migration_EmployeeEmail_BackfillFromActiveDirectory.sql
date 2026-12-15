-- Give people their own email address in the portal, taken from Active Directory.
--
-- Why: the Asset Email page ("Email goes to") and the asset emails look for a person's address in
-- dbo.EmployeeEmail + dbo.EmailAddress, then fall back to the branch mailbox. dbo.[User].EmailAddress is
-- not read there. Many supervisors, managers and IT staff have a mailbox in Active Directory but nothing
-- in those two tables, so they show "no address on file" (or get the shared branch mailbox instead).
--
-- What it does, for each person in the list below (52 people, read from AD on DEV):
--   1. finds the employee by EmployeeNumber (not EmpId, so it does not depend on the database)
--   2. adds the address to dbo.EmailAddress if it is not there yet
--   3. links it in dbo.EmployeeEmail as Work, primary, active
--
-- Safe to re-run:
--   * a person who already has an active own address is skipped, so nothing is overwritten or duplicated
--   * an employee number that is missing or not unique, or an inactive employee, is skipped
--   * an address that exists but is inactive is skipped, not reactivated
--   * an address already linked to a different employee is skipped, except for the "Corroborated" rows below
--   * all changes run in one transaction
--   * @DryRun = 1 (the default) lists what would happen and changes nothing
--
-- Basis of each row:
--   Logon        (48)  the person's linked Windows logon was found in AD and its mail attribute read
--   Corroborated (2)   matched by exact name, and this address is already in dbo.EmailAddress
--                             attached to a different employee (see "Known wrong links" below)
--   NameMatched  (2)   matched by exact name only, no linked logon. Skipped unless
--                             @IncludeNameMatched = 1. Check these with the person first.
--
-- Not included on purpose:
--   * Shawn Quin A. Bagnol (employee 9324): the AD account is disabled
--   * people with no mail value in AD, or not found in AD
--
-- Known wrong links (left alone, fix separately): in DEV, rojan.jimenez@yakult.ph is also linked to
-- EmpId 1113 (Ronaldo F. Yalong) and Elen.Miranda@YAKULT.ph to EmpId 35 ("Ellen"). They are not the people
-- who own those mailboxes.
--
-- Effect to expect: people who currently fall back to a branch mailbox (for example Calamba Plant managers)
-- will have asset emails sent to their own address instead.
--
-- dbo.[User] is not touched, so the encrypted trg_User_PrivilegeFlagsGuard trigger does not apply.

SET NOCOUNT ON;
SET XACT_ABORT ON;

-- ==================== EDIT HERE ====================
DECLARE @DryRun             BIT = 1;   -- 1 = preview only, 0 = apply
DECLARE @IncludeNameMatched BIT = 0;   -- 1 = also apply the "NameMatched" rows
-- ================== END EDIT HERE ==================

IF OBJECT_ID('tempdb..#Plan') IS NOT NULL DROP TABLE #Plan;
IF OBJECT_ID('tempdb..#Resolved') IS NOT NULL DROP TABLE #Resolved;

CREATE TABLE #Plan (
    EmpNo VARCHAR(50)   NOT NULL,
    Email NVARCHAR(255) NOT NULL,
    Basis VARCHAR(20)   NOT NULL,
    Label NVARCHAR(150) NOT NULL   -- name as read from the portal, for reading this script only
);

INSERT INTO #Plan (EmpNo, Email, Basis, Label) VALUES
    ('1303', 'adolf.algosar@yakult.ph', 'Logon', 'ADOLFO C. ALGOSAR'),
    ('1187', 'allan.fababair@yakult.ph', 'Logon', 'ALLAN F. FABABAIR'),
    ('318X', 'alma.bacsafra@yakult.ph', 'Logon', 'ALMA A. BACSAFRA'),
    ('2604', 'angelito.alcantara@yakult.ph', 'Logon', 'Angelito M. Alcantara'),
    ('325X', 'annielyn.valencia@yakult.ph', 'Logon', 'Annielyn G. Valencia'),
    ('2593', 'anthony.padilla@yakult.ph', 'Logon', 'ANTHONY S. PADILLA'),
    ('1549', 'arnel.payas@yakult.ph', 'Logon', 'Arnel P. Payas'),
    ('3137', 'benjamin.borja@yakult.ph', 'Logon', 'Benjamin R. Borja'),
    ('3377', 'bonavarro@yakult.ph', 'Logon', 'BERDINE O. NAVARRO'),
    ('1861', 'carol.banzon@yakult.ph', 'Logon', 'CAROLYN A. BANZON'),
    ('2166', 'cecilia.casala@yakult.ph', 'Logon', 'CECILIA C. CASALA'),
    ('2153', 'cherry.recio@yakult.ph', 'Logon', 'CHERRY ANN B. RECIO'),
    ('2297', 'dominador.cudiamat@yakult.ph', 'Logon', 'DOMINADOR C. CUDIAMAT JR.'),
    ('326X', 'dominic.aquino@yakult.ph', 'Logon', 'Dominic M. Aquino'),
    ('314X', 'drexel.orellana@yakult.ph', 'Logon', 'DREXEL R. ORELLANA'),
    ('324X', 'edqueja@yakult.ph', 'Logon', 'EDGAR D. QUEJA'),
    ('1949', 'emelinda.bermejo@yakult.ph', 'Logon', 'EMELINDA H. BERMEJO'),
    ('1796', 'froilan.artates@yakult.ph', 'Logon', 'FROILAN A. ARTATES'),
    ('1311', 'hrenriquez@yakult.ph', 'Logon', 'HAZEL R. ENRIQUEZ'),
    ('1313', 'hyziel.cudiamat@yakult.ph', 'Logon', 'Hyziel G. Cudiamat'),
    ('1729', 'jeisiel.cabullo@yakult.ph', 'Logon', 'Jeisiel C. Cabullo'),
    ('1265', 'jmbarba@yakult.ph', 'Logon', 'JENIAH M. BARBA'),
    ('321X', 'jocelyn.manipon@yakult.ph', 'Logon', 'JOCELYN P. MANIPON'),
    ('322X', 'joey.mendoza@yakult.ph', 'Logon', 'Joey C. Mendoza'),
    ('9149', 'john.javar@yakult.ph', 'Logon', 'JOHN MICHAEL C. JAVAR'),
    ('312X', 'jose.pangilinan@yakult.ph', 'Logon', 'JOSE D. PANGILINAN'),
    ('1820', 'joseph.jasmin@yakult.ph', 'Logon', 'JOSEPH M. JASMIN'),
    ('2237', 'jovencio.pedroche@yakult.ph', 'Logon', 'JOVENCIO R. PEDROCHE JR.'),
    ('1271', 'judilain.agustin@yakult.ph', 'Logon', 'Judilain D. Agustin'),
    ('1929', 'katherine.mercado@yakult.ph', 'Logon', 'KATHERINE D. MERCADO'),
    ('1681', 'lea.sulit@yakult.ph', 'Logon', 'LEA H. SULIT'),
    ('1251', 'liza.butawan@yakult.ph', 'Logon', 'LIZA H. BUTAWAN'),
    ('323X', 'mldon@yakult.ph', 'Logon', 'MARISOL L. DON'),
    ('2160', 'michael.lerpido@yakult.ph', 'Logon', 'MICHAEL D. LERPIDO'),
    ('2055', 'michael.delacruz@yakult.ph', 'Logon', 'Michael P. Dela Cruz'),
    ('2478', 'michael.collarga@yakult.ph', 'Logon', 'MICHAEL PATRICK O. COLLARGA'),
    ('2049', 'noel.igar@yakult.ph', 'Logon', 'NOEL J. IGAR'),
    ('311X', 'noel.abat@yakult.ph', 'Logon', 'NOEL P. ABAT'),
    ('2378', 'noel.moreno@yakult.ph', 'Logon', 'NOEL T. MORENO'),
    ('1909', 'ricky.tajos@yakult.ph', 'Logon', 'Ricky A. Tajos'),
    ('5919', 'rizalito.yao@yakult.ph', 'Logon', 'RIZALITO D. YAO'),
    ('141X', 'rod.ang@yakult.ph', 'Logon', 'RODOLFO L. ANG JR.'),
    ('320X', 'rolando.pena@yakult.ph', 'Logon', 'ROLANDO B. PENA'),
    ('9316', 'roy.daria@yakult.ph', 'Logon', 'Roy Paulo T. Daria'),
    ('9332', 'russel.mercado@yakult.ph', 'Logon', 'Russel Rob C. Mercado'),
    ('1132', 'ryan.salamat@yakult.ph', 'Logon', 'Ryan M. Salamat'),
    ('220X', 'susan.mangubat@yakult.ph', 'Logon', 'SUSANA R. MANGUBAT'),
    ('317X', 'vinner.bagasbas@yakult.ph', 'Logon', 'VINNER B. BAGASBAS'),
    ('5800', 'elen.miranda@yakult.ph', 'Corroborated', 'MA. ELENA P. MIRANDA'),
    ('5252', 'rojan.jimenez@yakult.ph', 'Corroborated', 'ROJAN E. JIMENEZ'),
    ('9142', 'christian.santos@yakult.ph', 'NameMatched', 'Christian George Santos'),
    ('1873', 'rachel.potot@yakult.ph', 'NameMatched', 'RACHEL O. POTOT');

SELECT p.EmpNo, p.Email, p.Basis, p.Label,
       e.EmpId, e.Name AS EmployeeName,
       ea.EmailId AS ExistingEmailId,
       CASE
           WHEN m.Matches = 0 THEN 'Skip: no employee with this number'
           WHEN m.Matches > 1 THEN 'Skip: employee number is not unique'
           WHEN ISNULL(e.Active, 1) = 0 THEN 'Skip: employee is inactive'
           WHEN p.Basis = 'NameMatched' AND @IncludeNameMatched = 0 THEN 'Skip: name-matched only (check, then set @IncludeNameMatched = 1)'
           WHEN EXISTS (SELECT 1 FROM dbo.EmployeeEmail ee
                        JOIN dbo.EmailAddress a ON a.EmailId = ee.EmailId
                        WHERE ee.EmpId = e.EmpId AND ee.IsActive = 1 AND a.IsActive = 1)
                THEN 'Skip: already has an address of their own'
           WHEN ea.EmailId IS NOT NULL AND ea.IsActive = 0 THEN 'Skip: address exists but is inactive'
           WHEN ea.EmailId IS NOT NULL AND p.Basis <> 'Corroborated'
                AND EXISTS (SELECT 1 FROM dbo.EmployeeEmail l WHERE l.EmailId = ea.EmailId AND l.EmpId <> e.EmpId)
                THEN 'Skip: address is already linked to another employee'
           WHEN ea.EmailId IS NULL THEN 'Add address and link'
           ELSE 'Link existing address'
       END AS Action
INTO #Resolved
FROM #Plan p
OUTER APPLY (SELECT COUNT(*) AS Matches, MIN(x.EmpId) AS EmpId
             FROM dbo.Employee x WHERE x.EmployeeNumber = p.EmpNo) m
LEFT JOIN dbo.Employee e ON e.EmpId = m.EmpId AND m.Matches = 1
LEFT JOIN dbo.EmailAddress ea ON LOWER(ea.EmailAddress) = LOWER(p.Email);

-- Preview: one row per person.
SELECT r.Action, r.EmpNo, r.EmployeeName, r.Email, r.Basis
FROM #Resolved r
ORDER BY r.Action, r.EmployeeName, r.Label;

-- Preview: totals.
SELECT r.Action, COUNT(*) AS People
FROM #Resolved r
GROUP BY r.Action
ORDER BY r.Action;

IF @DryRun = 1
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @DryRun = 0 to apply.';
END
ELSE
BEGIN
    DECLARE @AddedAddresses INT = 0, @AddedLinks INT = 0;

    BEGIN TRAN;

    INSERT INTO dbo.EmailAddress (EmailAddress, DisplayName, IsActive, CreatedByUserId)
    SELECT r.Email, r.Email, 1, NULL
    FROM #Resolved r
    WHERE r.Action = 'Add address and link';
    SET @AddedAddresses = @@ROWCOUNT;

    INSERT INTO dbo.EmployeeEmail (EmpId, EmailId, EmailRole, IsPrimary, IsActive, CreatedByUserId)
    SELECT r.EmpId, ea.EmailId, 'Work',
           CASE WHEN EXISTS (SELECT 1 FROM dbo.EmployeeEmail pr
                             WHERE pr.EmpId = r.EmpId AND pr.IsPrimary = 1 AND pr.IsActive = 1)
                THEN 0 ELSE 1 END,
           1, NULL
    FROM #Resolved r
    JOIN dbo.EmailAddress ea ON LOWER(ea.EmailAddress) = LOWER(r.Email)
    WHERE r.Action IN ('Add address and link', 'Link existing address')
      AND NOT EXISTS (SELECT 1 FROM dbo.EmployeeEmail x WHERE x.EmpId = r.EmpId AND x.EmailId = ea.EmailId);
    SET @AddedLinks = @@ROWCOUNT;

    PRINT 'Addresses added: ' + CAST(@AddedAddresses AS VARCHAR(10));
    PRINT 'Employee links added: ' + CAST(@AddedLinks AS VARCHAR(10));

    -- Check: every person marked for change now has an active own address.
    SELECT COUNT(*) AS StillMissingAfterApply
    FROM #Resolved r
    WHERE r.Action IN ('Add address and link', 'Link existing address')
      AND NOT EXISTS (SELECT 1 FROM dbo.EmployeeEmail ee
                      JOIN dbo.EmailAddress a ON a.EmailId = ee.EmailId
                      WHERE ee.EmpId = r.EmpId AND ee.IsActive = 1 AND a.IsActive = 1);

    COMMIT TRAN;
END

DROP TABLE #Resolved;
DROP TABLE #Plan;
