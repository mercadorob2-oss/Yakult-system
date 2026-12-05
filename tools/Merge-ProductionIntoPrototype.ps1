<#
.SYNOPSIS
    Adds the rows that exist in the actual production database but are missing in the prototype database.

.DESCRIPTION
    Direction: production (Yakult_Inventory_System_DEV, read only) -> prototype (YIMS_PROD, written).
    This is a "B" merge: rows already in the prototype are never changed or deleted. A production row is
    inserted only when
      * no prototype row has the same primary key,
      * it does not collide with a unique index in the prototype, and
      * every foreign key it carries points to a row that exists in the prototype.
    Tables are processed parents first, inside ONE transaction, with a savepoint per table so one failing
    table does not stop the others.

    By default this is a DRY RUN: everything is done and then rolled back, and the report shows what would
    be inserted. Pass -Commit to keep the changes.

.EXAMPLE
    .\Merge-ProductionIntoPrototype.ps1            # dry run
    .\Merge-ProductionIntoPrototype.ps1 -Commit    # really insert
#>
param(
    [switch]$Commit,
    [string]$Server = '192.168.100.186,50301',
    [string]$User = 'remote_user',
    [Parameter(Mandatory = $true)][string]$Password,
    [string]$SourceDb = 'Yakult_Inventory_System_DEV',
    [string]$TargetDb = 'YIMS_PROD'
)

$ErrorActionPreference = 'Stop'
if ($SourceDb -eq $TargetDb) { throw 'Source and target must be different databases.' }

$cs = "Server=$Server;Database=$TargetDb;User ID=$User;Password=$Password;TrustServerCertificate=True;Encrypt=False;Connect Timeout=30"
$con = New-Object System.Data.SqlClient.SqlConnection $cs
$con.Open()
if ($con.Database -ne $TargetDb) { throw "Connected to $($con.Database), expected $TargetDb." }
$tx = $con.BeginTransaction()

# Returns the result as plain hashtables (one per row) so the rest of the script can index by column name.
function Rows([string]$sql) {
    $c = $con.CreateCommand(); $c.Transaction = $tx; $c.CommandText = $sql; $c.CommandTimeout = 300
    $dt = New-Object System.Data.DataTable
    $rd = $c.ExecuteReader(); $dt.Load($rd); $rd.Close()
    $list = New-Object System.Collections.ArrayList
    foreach ($r in $dt.Rows) {
        $h = @{}
        foreach ($col in $dt.Columns) { $h[$col.ColumnName] = $r[$col.ColumnName] }
        [void]$list.Add($h)
    }
    return $list.ToArray()
}
function Run([string]$sql) {
    $c = $con.CreateCommand(); $c.Transaction = $tx; $c.CommandText = $sql; $c.CommandTimeout = 600
    return $c.ExecuteScalar()
}
$q = { param($n) '[' + ($n -replace '\]', ']]') + ']' }

try {
    # ── Which tables exist on both sides ────────────────────────────────────
    $srcTables = @{}; foreach ($r in (Rows "SELECT name FROM [$SourceDb].sys.tables WHERE schema_id = SCHEMA_ID('dbo')")) { $srcTables[$r['name']] = 1 }
    $dstTables = @(); foreach ($r in (Rows "SELECT name FROM sys.tables WHERE schema_id = SCHEMA_ID('dbo')")) { $dstTables += $r['name'] }
    $common = @($dstTables | Where-Object { $srcTables.ContainsKey($_) })

    $meta = @{}
    foreach ($t in $common) {
        $srcCols = @{}; foreach ($r in (Rows "SELECT name FROM [$SourceDb].sys.columns WHERE object_id = OBJECT_ID('[$SourceDb].dbo.[$t]')")) { $srcCols[$r['name']] = 1 }
        $cols = Rows @"
SELECT c.name, c.is_identity, c.is_computed, c.is_nullable, ty.name AS tn,
       CASE WHEN c.default_object_id <> 0 THEN 1 ELSE 0 END AS has_default
FROM sys.columns c JOIN sys.types ty ON ty.user_type_id = c.user_type_id
WHERE c.object_id = OBJECT_ID('dbo.[$t]') ORDER BY c.column_id
"@
        $insertCols = @(); $blocked = @(); $identity = $null
        foreach ($c in $cols) {
            if ($c['is_computed'] -eq $true -or $c['tn'] -in @('timestamp', 'rowversion')) { continue }
            if ($srcCols.ContainsKey($c['name'])) {
                $insertCols += $c['name']
                if ($c['is_identity'] -eq $true) { $identity = $c['name'] }
            }
            elseif ($c['is_nullable'] -eq $false -and $c['has_default'] -eq 0 -and $c['is_identity'] -ne $true) { $blocked += $c['name'] }
        }
        $pk = @(Rows "SELECT c.name FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE i.object_id=OBJECT_ID('dbo.[$t]') AND i.is_primary_key=1 ORDER BY ic.key_ordinal" | ForEach-Object { $_['name'] })
        $uniq = @()
        foreach ($i in (Rows "SELECT i.index_id FROM sys.indexes i WHERE i.object_id=OBJECT_ID('dbo.[$t]') AND i.is_unique=1 AND i.is_primary_key=0 AND i.type>0")) {
            $k = @(Rows "SELECT c.name FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=OBJECT_ID('dbo.[$t]') AND ic.index_id=$($i['index_id']) AND ic.is_included_column=0 ORDER BY ic.key_ordinal" | ForEach-Object { $_['name'] })
            if ($k.Count -gt 0 -and -not ($k | Where-Object { $insertCols -notcontains $_ })) { $uniq += , $k }
        }
        $fks = @()
        foreach ($f in (Rows "SELECT fk.object_id AS id, OBJECT_NAME(fk.referenced_object_id) AS rt FROM sys.foreign_keys fk WHERE fk.parent_object_id=OBJECT_ID('dbo.[$t]')")) {
            $pairs = Rows "SELECT pc.name AS pcn, rc.name AS rcn FROM sys.foreign_key_columns k JOIN sys.columns pc ON pc.object_id=k.parent_object_id AND pc.column_id=k.parent_column_id JOIN sys.columns rc ON rc.object_id=k.referenced_object_id AND rc.column_id=k.referenced_column_id WHERE k.constraint_object_id=$($f['id']) ORDER BY k.constraint_column_id"
            $fks += [pscustomobject]@{ Parent = $f['rt']; Pairs = @($pairs | ForEach-Object { [pscustomobject]@{ Child = $_['pcn']; Ref = $_['rcn'] } }) }
        }
        $meta[$t] = [pscustomobject]@{ Name = $t; Cols = $insertCols; Blocked = $blocked; Identity = $identity; Pk = $pk; Uniq = $uniq; Fks = $fks }
    }

    # ── Parents first ───────────────────────────────────────────────────────
    $order = New-Object System.Collections.ArrayList; $done = @{}
    $remaining = New-Object System.Collections.ArrayList; [void]$remaining.AddRange($common)
    while ($remaining.Count -gt 0) {
        $progress = $false
        foreach ($t in @($remaining)) {
            $deps = @($meta[$t].Fks | Where-Object { $_.Parent -ne $t -and $meta.ContainsKey($_.Parent) -and -not $done.ContainsKey($_.Parent) })
            if ($deps.Count -eq 0) { [void]$order.Add($t); $done[$t] = 1; [void]$remaining.Remove($t); $progress = $true }
        }
        if (-not $progress) { foreach ($t in @($remaining)) { [void]$order.Add($t); $done[$t] = 1 }; $remaining.Clear() }
    }

    # ── Insert ──────────────────────────────────────────────────────────────
    $report = @(); $n = 0
    foreach ($t in $order) {
        $m = $meta[$t]; $n++
        if ($m.Pk.Count -eq 0) { $report += [pscustomobject]@{ Table = $t; Inserted = 0; Note = 'skipped: no primary key' }; continue }
        if ($m.Blocked.Count -gt 0) { $report += [pscustomobject]@{ Table = $t; Inserted = 0; Note = 'skipped: prototype-only required column(s) ' + ($m.Blocked -join ',') }; continue }

        $colList = ($m.Cols | ForEach-Object { & $q $_ }) -join ', '
        $selList = ($m.Cols | ForEach-Object { 's.' + (& $q $_) }) -join ', '
        $where = New-Object System.Collections.ArrayList
        [void]$where.Add("NOT EXISTS (SELECT 1 FROM dbo.$(& $q $t) x WHERE " + (($m.Pk | ForEach-Object { 'x.' + (& $q $_) + ' = s.' + (& $q $_) }) -join ' AND ') + ')')
        foreach ($u in $m.Uniq) {
            $nullGuard = ($u | ForEach-Object { 's.' + (& $q $_) + ' IS NULL' }) -join ' OR '
            [void]$where.Add("($nullGuard OR NOT EXISTS (SELECT 1 FROM dbo.$(& $q $t) u WHERE " + (($u | ForEach-Object { 'u.' + (& $q $_) + ' = s.' + (& $q $_) }) -join ' AND ') + '))')
        }
        foreach ($f in $m.Fks) {
            if (($f.Pairs | Where-Object { $m.Cols -notcontains $_.Child })) { continue }
            $allNull = ($f.Pairs | ForEach-Object { 's.' + (& $q $_.Child) + ' IS NULL' }) -join ' OR '
            [void]$where.Add("($allNull OR EXISTS (SELECT 1 FROM dbo.$(& $q $f.Parent) p WHERE " + (($f.Pairs | ForEach-Object { 'p.' + (& $q $_.Ref) + ' = s.' + (& $q $_.Child) }) -join ' AND ') + '))')
        }
        $selfRef = [bool]($m.Fks | Where-Object { $_.Parent -eq $t })
        $idOn = ''; $idOff = ''
        if ($m.Identity) { $idOn = "SET IDENTITY_INSERT dbo.$(& $q $t) ON;"; $idOff = "SET IDENTITY_INSERT dbo.$(& $q $t) OFF;" }
        $sql = "DECLARE @n INT; $idOn INSERT INTO dbo.$(& $q $t) ($colList) SELECT $selList FROM [$SourceDb].dbo.$(& $q $t) s WHERE " + ($where -join ' AND ') + "; SET @n = @@ROWCOUNT; $idOff SELECT @n;"

        $sp = "sp_$n"; $total = 0; $note = ''
        Run "SAVE TRANSACTION $sp" | Out-Null
        try {
            $rounds = if ($selfRef) { 8 } else { 1 }
            for ($i = 0; $i -lt $rounds; $i++) { $inserted = [int](Run $sql); $total += $inserted; if ($inserted -eq 0) { break } }
        }
        catch {
            $note = 'FAILED, rolled back: ' + ($_.Exception.Message -replace '\s+', ' ')
            if ($env:MERGE_DEBUG) { $note += ' || SQL: ' + $sql }
            try { Run "ROLLBACK TRANSACTION $sp" | Out-Null } catch { }
            if ($m.Identity) { try { Run $idOff.Replace('SELECT @n;', '') | Out-Null } catch { } }
            $total = 0
        }
        $report += [pscustomobject]@{ Table = $t; Inserted = $total; Note = $note }
    }

    # ── Report ──────────────────────────────────────────────────────────────
    $touched = @($report | Where-Object { $_.Inserted -gt 0 })
    $problems = @($report | Where-Object { $_.Note })
    Write-Host ''
    Write-Host ("Tables compared: {0} | with new rows: {1} | rows added: {2} | skipped or failed: {3}" -f $report.Count, $touched.Count, ($touched | Measure-Object Inserted -Sum).Sum, $problems.Count)
    Write-Host '--- rows added per table'
    $touched | Sort-Object Inserted -Descending | ForEach-Object { Write-Host ("  {0,-34} +{1}" -f $_.Table, $_.Inserted) }
    if ($problems.Count) { Write-Host '--- skipped / failed'; $problems | ForEach-Object { Write-Host ("  {0,-34} {1}" -f $_.Table, $_.Note) } }

    if ($Commit) { $tx.Commit(); Write-Host "`nCOMMITTED to $TargetDb." }
    else { $tx.Rollback(); Write-Host "`nDRY RUN: rolled back. Run again with -Commit to keep these changes." }
}
catch {
    try { $tx.Rollback() } catch { }
    Write-Host "STOPPED and rolled back: $($_.Exception.Message)"
    throw
}
finally { $con.Close() }
