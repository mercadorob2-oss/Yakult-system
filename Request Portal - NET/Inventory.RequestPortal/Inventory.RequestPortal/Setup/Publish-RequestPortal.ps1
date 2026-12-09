<#
.SYNOPSIS
    One-click publish and deploy for the Yakult Request Portal (Inventory.RequestPortal).

.DESCRIPTION
    1. Builds the portal (dotnet publish, Release) into a folder outside the project.
    2. Backs up the live site folder on the server.
    3. Puts app_offline.htm in the live folder so IIS releases the files.
    4. Copies the new files. Nothing is ever deleted from the server, and the server's own
       appsettings.Local.json is never copied or overwritten.
    5. Removes app_offline.htm and checks that the site answers.
    6. If the copy or the check fails, it restores the previous version from the backup.

    The server keeps its own appsettings.Local.json (mail relay, sign-in mode, Asset Management).
    If the server has none, one is created with the mail relay settings and Asset Management off.

.PARAMETER Server
    IP or name of the IIS server. Default: 192.168.100.186

.PARAMETER SitePath
    Physical path of the site on the server. Default: C:\inetpub\wwwroot\Inventory.RequestPortal

.PARAMETER TargetPath
    Full path to deploy to, instead of \\<Server>\<SitePath>. Used for testing against a copy.

.PARAMETER SiteUrl
    URL checked after deploy. Default: http://<Server>:8080

.PARAMETER PublishDir
    Where the build goes. Must be outside the project folder. Default: C:\Publish\RequestPortal

.PARAMETER BackupRoot
    Where the server backup is stored. Default: C:\Backups

.PARAMETER DryRun
    Build and list what would change. Nothing on the server is changed.

.PARAMETER SkipBuild
    Use the existing PublishDir instead of building.

.PARAMETER SkipHealthCheck
    Do not request the site after deploy (testing only).

.PARAMETER NoAutoRollback
    Do not restore the backup when the site fails to answer.

.PARAMETER EnableAssetManagement
    Only used when the server has no appsettings.Local.json and one has to be created.

.PARAMETER NoPause
    Do not wait for a key at the end.

.EXAMPLE
    .\Publish-RequestPortal.ps1 -DryRun
    Build and show what would be copied.

.EXAMPLE
    .\Publish-RequestPortal.ps1
    Build, back up, deploy, check, and roll back if the site does not answer.
#>

[CmdletBinding()]
param(
    [string] $Server = "192.168.100.186",
    [string] $SitePath = "C:\inetpub\wwwroot\Inventory.RequestPortal",
    [string] $TargetPath,
    [string] $SiteUrl,
    [string] $PublishDir = "C:\Publish\RequestPortal",
    [string] $BackupRoot = "C:\Backups",
    [switch] $DryRun,
    [switch] $SkipBuild,
    [switch] $SkipHealthCheck,
    [switch] $NoAutoRollback,
    [switch] $EnableAssetManagement,
    [switch] $NoPause
)

$ErrorActionPreference = "Stop"

$projectRoot = Split-Path $PSScriptRoot -Parent
$projectFile = Join-Path $projectRoot "Inventory.RequestPortal.csproj"
$usingDefaultTarget = [string]::IsNullOrWhiteSpace($TargetPath)
if ($usingDefaultTarget) { $TargetPath = "\\$Server\$($SitePath.Replace(':','$'))" }
if ([string]::IsNullOrWhiteSpace($SiteUrl)) { $SiteUrl = "http://$($Server):8080" }

$offlineHtml = "<html><body style='font-family:Segoe UI,Arial;padding:40px'><h2>Updating</h2><p>The Request Portal is being updated. Please try again in a minute.</p></body></html>"
$script:offlineFile = $null
$script:keepOffline = $false

function Write-Step($text) { Write-Host "`n>> $text" -ForegroundColor Cyan }
function Write-Ok($text)   { Write-Host "   [OK] $text" -ForegroundColor Green }
function Write-Err($text)  { Write-Host "   [FAIL] $text" -ForegroundColor Red }
function Write-Warn($text) { Write-Host "   [WARN] $text" -ForegroundColor Yellow }

function Finish([int] $code) {
    Write-Host ""
    if ($NoPause) { exit $code }
    if ($code -ne 0) {
        Read-Host "Press Enter to close" | Out-Null
    } else {
        Write-Host "Closing in 6 seconds..." -ForegroundColor DarkGray
        Start-Sleep -Seconds 6
    }
    exit $code
}

# Copies new files over the target. Never copies the settings file or the offline marker, never deletes anything.
function Invoke-Copy([string] $from, [string] $to) {
    $robocopyArgs = @($from, $to, "/E", "/XF", "appsettings.Local.json", "app_offline.htm", "/R:2", "/W:3", "/NP", "/NDL", "/NJH")
    $out = & robocopy @robocopyArgs 2>&1
    $code = $LASTEXITCODE
    $out | Where-Object { $_ -match '^\s*(Total|Dirs :|Files :|Bytes :)' } | ForEach-Object { Write-Host ("   " + $_.ToString().TrimEnd()) -ForegroundColor DarkGray }
    return $code
}

function Restore-FromBackup([string] $backupDir) {
    Write-Warn "Restoring the previous version from $backupDir"
    $offline = Join-Path $TargetPath "app_offline.htm"
    Set-Content -LiteralPath $offline -Value $offlineHtml -Encoding ASCII
    $script:offlineFile = $offline
    Start-Sleep -Seconds 5
    $code = Invoke-Copy $backupDir $TargetPath
    if ($code -ge 8) { return $false }
    Remove-Item -LiteralPath $offline -Force -ErrorAction SilentlyContinue
    $script:offlineFile = $null
    return $true
}

function Get-HttpCode([string] $url) {
    try {
        $r = Invoke-WebRequest -Uri $url -UseBasicParsing -MaximumRedirection 0 -TimeoutSec 30 -ErrorAction Stop
        return [int] $r.StatusCode
    } catch {
        if ($_.Exception.Response) { return [int] $_.Exception.Response.StatusCode }
        return 0
    }
}

function Test-Site {
    $codeHome = 0
    $codeLogin = 0
    for ($attempt = 1; $attempt -le 6; $attempt++) {
        $codeHome = Get-HttpCode $SiteUrl
        $codeLogin = Get-HttpCode ($SiteUrl.TrimEnd('/') + "/Account/Login")
        $ok = ($codeHome -ge 200 -and $codeHome -lt 400 -and $codeLogin -ge 200 -and $codeLogin -lt 400)
        if ($ok) { return [pscustomobject]@{ Ready = $true; Home = $codeHome; Login = $codeLogin } }
        if ($attempt -lt 6) {
            Write-Host "   Waiting for the site... attempt $attempt/6 (home HTTP $codeHome, login HTTP $codeLogin)" -ForegroundColor Yellow
            Start-Sleep -Seconds 4
        }
    }
    return [pscustomobject]@{ Ready = $false; Home = $codeHome; Login = $codeLogin }
}

Write-Host "`n========================================" -ForegroundColor Cyan
Write-Host "Yakult Request Portal - Publish and Deploy" -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan
Write-Host "  Project     : $projectRoot"
Write-Host "  Build output: $PublishDir"
Write-Host "  Deploy to   : $TargetPath"
Write-Host "  Site URL    : $SiteUrl"
Write-Host "  Backups     : $BackupRoot"
if ($DryRun) { Write-Host "  Mode        : DRY RUN (nothing on the server is changed)" -ForegroundColor Yellow }

$exitCode = 0
try {
    # ---- Checks ----
    Write-Step "Checking"
    if (-not (Test-Path -LiteralPath $projectFile)) { throw "Project file not found: $projectFile" }
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw "dotnet was not found on this computer." }
    if (-not (Test-Path -LiteralPath (Join-Path $TargetPath "Inventory.RequestPortal.dll"))) {
        throw "$TargetPath is not reachable, or it is not the Request Portal folder (no Inventory.RequestPortal.dll)."
    }
    if (-not (Test-Path -LiteralPath (Join-Path $TargetPath "web.config"))) { throw "$TargetPath has no web.config. Not the Request Portal folder." }
    Write-Ok "Server folder reachable ($((Get-ChildItem -LiteralPath $TargetPath -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object).Count) files)"
    try {
        $branch = (& git -C $projectRoot rev-parse --abbrev-ref HEAD 2>$null)
        $changed = @(& git -C $projectRoot status --porcelain 2>$null).Count
        if ($branch) { Write-Host "   Branch: $branch, uncommitted entries: $changed (everything in the working tree is deployed)" -ForegroundColor DarkGray }
    } catch { }

    $fullPublish = [System.IO.Path]::GetFullPath($PublishDir).TrimEnd('\')
    if ($fullPublish.Length -lt 10 -or $fullPublish.StartsWith($projectRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "PublishDir must be a dedicated folder outside the project. Got: $fullPublish"
    }

    # ---- Build ----
    if (-not $SkipBuild) {
        Write-Step "Publishing the portal (Release)"
        if (Test-Path -LiteralPath $PublishDir) { Remove-Item -LiteralPath $PublishDir -Recurse -Force }
        & dotnet publish $projectFile -c Release -o $PublishDir --self-contained false -nologo "-consoleloggerparameters:ErrorsOnly"
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
        Write-Ok "Build complete"
    } else {
        Write-Step "Using the existing build in $PublishDir"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $PublishDir "Inventory.RequestPortal.dll"))) { throw "No Inventory.RequestPortal.dll in $PublishDir. Run without -SkipBuild." }
    if (Test-Path -LiteralPath (Join-Path $PublishDir "appsettings.Local.json")) {
        throw "The build contains appsettings.Local.json. It must never be published. Check the Content Update line in Inventory.RequestPortal.csproj."
    }
    $builtDll = Get-Item -LiteralPath (Join-Path $PublishDir "Inventory.RequestPortal.dll")
    Write-Ok "Build has $((Get-ChildItem -LiteralPath $PublishDir -Recurse -File | Measure-Object).Count) files, DLL built $($builtDll.LastWriteTime), no local settings file"

    # ---- Dry run ----
    if ($DryRun) {
        Write-Step "Dry run: what would be copied (nothing is changed)"
        $listing = & robocopy $PublishDir $TargetPath /E /XF appsettings.Local.json app_offline.htm /L /NJH /NP /NDL /NFL 2>&1
        $listing | Where-Object { $_ -match '^\s*(Total|Dirs :|Files :|Bytes :)' } | ForEach-Object { Write-Host ("   " + $_.ToString().TrimEnd()) }
        Write-Ok "Dry run finished. Run again without -DryRun to deploy."
    } else {
        # ---- Backup ----
        $stamp = Get-Date -Format "yyyyMMdd_HHmmss"
        $backupDir = Join-Path $BackupRoot "RequestPortal_server_$stamp"
        Write-Step "Backing up the live folder to $backupDir"
        New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
        $backupArgs = @($TargetPath, $backupDir, "/E", "/R:1", "/W:1", "/NP", "/NFL", "/NDL", "/NJH", "/NJS")
        & robocopy @backupArgs | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "The backup failed (robocopy exit code $LASTEXITCODE). Nothing was changed on the server." }
        $liveCount = (Get-ChildItem -LiteralPath $TargetPath -Recurse -File -Force | Measure-Object).Count
        $backupCount = (Get-ChildItem -LiteralPath $backupDir -Recurse -File -Force | Measure-Object).Count
        if ($backupCount -lt $liveCount) { throw "The backup has $backupCount files but the live folder has $liveCount. Nothing was changed on the server." }
        Write-Ok "Backup holds $backupCount of $liveCount files"

        # ---- Offline, copy ----
        Write-Step "Taking the site offline and copying the new files"
        $offline = Join-Path $TargetPath "app_offline.htm"
        Set-Content -LiteralPath $offline -Value $offlineHtml -Encoding ASCII
        $script:offlineFile = $offline
        Write-Ok "Site shows the updating page"
        Start-Sleep -Seconds 6

        $copyCode = Invoke-Copy $PublishDir $TargetPath
        if ($copyCode -ge 8) {
            Write-Err "The copy failed (robocopy exit code $copyCode)."
            if (Restore-FromBackup $backupDir) {
                Write-Warn "The previous version was restored. The site is back online on the old version."
            } else {
                $script:keepOffline = $true
                Write-Err "The restore also failed. The site is left on the updating page."
                Write-Host "   Restore by hand: robocopy `"$backupDir`" `"$TargetPath`" /E /XF appsettings.Local.json" -ForegroundColor Yellow
            }
            throw "Deploy failed during the copy."
        }
        Write-Ok "Files copied"

        # ---- Server settings file ----
        $settingsPath = Join-Path $TargetPath "appsettings.Local.json"
        if (Test-Path -LiteralPath $settingsPath) {
            Write-Ok "Server appsettings.Local.json already exists and was left alone"
        } else {
            $assetFlag = "false"
            if ($EnableAssetManagement) { $assetFlag = "true" }
            $json = '{ "Smtp": { "Host": "192.168.80.41", "Port": 25, "EnableSsl": false, "From": "itd.support@yakult.phil" }, "AssetManagement": { "Enabled": ' + $assetFlag + ' } }'
            $null = $json | ConvertFrom-Json
            [System.IO.File]::WriteAllText($settingsPath, $json, (New-Object System.Text.UTF8Encoding($false)))
            Write-Warn "The server had no appsettings.Local.json. Created one (mail relay, Asset Management = $assetFlag)."
        }

        # ---- Back online ----
        Write-Step "Bringing the site back online"
        Remove-Item -LiteralPath $offline -Force
        $script:offlineFile = $null
        Write-Ok "Updating page removed"

        # ---- Check ----
        if ($SkipHealthCheck) {
            Write-Warn "Site check skipped"
        } else {
            Write-Step "Checking the site"
            Start-Sleep -Seconds 4
            $health = Test-Site
            if ($health.Ready) {
                Write-Ok "Site answers: home HTTP $($health.Home), login HTTP $($health.Login)"
            } else {
                Write-Err "The site does not answer properly (home HTTP $($health.Home), login HTTP $($health.Login))."
                if ($NoAutoRollback) {
                    Write-Warn "Auto rollback is off. Backup: $backupDir"
                    throw "Deploy finished but the site check failed."
                }
                if (Restore-FromBackup $backupDir) {
                    Write-Ok "Previous version restored"
                    $health2 = Test-Site
                    if ($health2.Ready) { Write-Ok "Site answers again on the old version (home HTTP $($health2.Home), login HTTP $($health2.Login))" }
                    else { Write-Err "The site still does not answer after the restore (home HTTP $($health2.Home), login HTTP $($health2.Login)). Check IIS." }
                } else {
                    $script:keepOffline = $true
                    Write-Err "The restore failed. The site is left on the updating page."
                    Write-Host "   Restore by hand: robocopy `"$backupDir`" `"$TargetPath`" /E /XF appsettings.Local.json" -ForegroundColor Yellow
                }
                throw "Deploy rolled back because the site did not answer."
            }

            if ($usingDefaultTarget) {
                try {
                    $events = @(Get-WinEvent -ComputerName $Server -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-3); Level = 1, 2 } -ErrorAction Stop |
                        Where-Object { $_.ProviderName -match 'IIS|AspNetCore' -or $_.Message -match 'Inventory\.RequestPortal' })
                    if ($events.Count -gt 0) {
                        $m = ($events[0].Message -replace '\s+', ' ')
                        Write-Warn "The server log shows $($events.Count) IIS or portal error(s) in the last 3 minutes. First: $($m.Substring(0, [Math]::Min(300, $m.Length)))"
                    } else {
                        Write-Ok "No IIS or portal errors in the server log"
                    }
                } catch {
                    Write-Host "   (could not read the server's event log, skipped)" -ForegroundColor DarkGray
                }
            }
        }

        Write-Host "`n========================================" -ForegroundColor Green
        Write-Host "Deploy complete" -ForegroundColor Green
        Write-Host "========================================" -ForegroundColor Green
        Write-Host "  Site   : $SiteUrl" -ForegroundColor Cyan
        Write-Host "  Backup : $backupDir" -ForegroundColor Cyan
        Write-Host "  Undo   : robocopy `"$backupDir`" `"$TargetPath`" /E /XF appsettings.Local.json" -ForegroundColor DarkGray
    }
} catch {
    Write-Err $_.Exception.Message
    $exitCode = 1
} finally {
    if ($script:offlineFile -and -not $script:keepOffline -and (Test-Path -LiteralPath $script:offlineFile)) {
        Remove-Item -LiteralPath $script:offlineFile -Force -ErrorAction SilentlyContinue
        Write-Host "   (updating page removed)" -ForegroundColor DarkGray
    }
}

Finish $exitCode
