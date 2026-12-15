# Developer app catalogue for the Release Desk toolkit.
# Installed apps are discovered from known install locations and Start Menu
# shortcuts. Custom apps are stored in workspace.json under DevApps.

$script:deskAppDefinitions = @(
    [pscustomobject]@{
        Name = 'Visual Studio'
        Hint = 'IDE / .NET, C++, MSBuild'
        Resolver = 'vswhere'
        StartMenu = 'Visual Studio.lnk'
        Candidates = @(
            "${env:ProgramFiles}\Microsoft Visual Studio\*\*\Common7\IDE\devenv.exe",
            "${env:ProgramFiles(x86)}\Microsoft Visual Studio\*\*\Common7\IDE\devenv.exe"
        )
    },
    [pscustomobject]@{
        Name = 'Visual Studio Code'
        Hint = 'Editor / extensions, remote, Git'
        StartMenu = 'Visual Studio Code.lnk'
        Candidates = @(
            "$env:LOCALAPPDATA\Programs\Microsoft VS Code\Code.exe",
            "$env:ProgramFiles\Microsoft VS Code\Code.exe"
        )
    },
    [pscustomobject]@{
        Name = 'Devin'
        Hint = 'Web / autonomous coding agent'
        Url = 'https://app.devin.ai/'
        Candidates = @()
    },
    [pscustomobject]@{
        Name = 'Kiro'
        Hint = 'AI IDE / spec-driven workflow'
        StartMenu = 'Kiro.lnk'
        Candidates = @(
            "$env:LOCALAPPDATA\Programs\Kiro\Kiro.exe"
        )
    },
    [pscustomobject]@{
        Name = 'SQL Server Management Studio'
        Hint = 'SQL Server 22 / database workbench'
        StartMenu = 'SQL Server Management Studio*.lnk'
        Candidates = @(
            "$env:ProgramFiles\Microsoft SQL Server Management Studio *\Release\Common7\IDE\SSMS.exe",
            "${env:ProgramFiles(x86)}\Microsoft SQL Server Management Studio *\Release\Common7\IDE\SSMS.exe"
        )
    },
    [pscustomobject]@{
        Name = 'Remote Desktop Connection'
        Hint = 'Windows / mstsc'
        StartMenu = 'Remote Desktop Connection.lnk'
        Candidates = @(
            "$env:SystemRoot\System32\mstsc.exe"
        )
    },
    [pscustomobject]@{
        Name = 'PowerShell 7'
        Hint = 'Shell / pwsh 7'
        StartMenu = 'PowerShell 7*.lnk'
        Candidates = @(
            "$env:ProgramFiles\PowerShell\7\pwsh.exe"
        )
    },
    [pscustomobject]@{
        Name = 'Git Bash'
        Hint = 'Shell / Git for Windows'
        StartMenu = 'Git Bash.lnk'
        Candidates = @(
            "$env:ProgramFiles\Git\git-bash.exe",
            "${env:ProgramFiles(x86)}\Git\git-bash.exe"
        )
    },
    [pscustomobject]@{
        Name = 'Cursor'
        Hint = 'AI editor / Cursor'
        StartMenu = 'Cursor.lnk'
        Candidates = @(
            "$env:LOCALAPPDATA\Programs\cursor\Cursor.exe"
        )
    },
    [pscustomobject]@{
        Name = 'Windsurf'
        Hint = 'AI editor / Windsurf'
        StartMenu = 'Windsurf.lnk'
        Candidates = @(
            "$env:LOCALAPPDATA\Programs\Windsurf\Windsurf.exe"
        )
    },
    [pscustomobject]@{
        Name = 'Zed'
        Hint = 'Editor / Zed'
        StartMenu = 'Zed.lnk'
        Candidates = @(
            "$env:LOCALAPPDATA\Programs\Zed\Zed.exe"
        )
    },
    [pscustomobject]@{
        Name = 'OpenCode'
        Hint = 'AI coding agent / desktop'
        StartMenu = 'OpenCode.lnk'
        Candidates = @(
            "$env:LOCALAPPDATA\Programs\@opencode-aidesktop\OpenCode.exe"
        )
    },
    [pscustomobject]@{
        Name = 'Antigravity'
        Hint = 'AI IDE / Antigravity'
        StartMenu = 'Antigravity.lnk'
        Candidates = @(
            "$env:LOCALAPPDATA\Programs\Antigravity\Antigravity.exe"
        )
    },
    [pscustomobject]@{
        Name = 'Postman'
        Hint = 'API / collections and testing'
        StartMenu = 'Postman.lnk'
        Candidates = @(
            "$env:LOCALAPPDATA\Postman\Postman.exe"
        )
    },
    [pscustomobject]@{
        Name = 'ZCode'
        Hint = 'Editor / ZCode'
        StartMenu = 'ZCode.lnk'
        Candidates = @(
            "$env:LOCALAPPDATA\Programs\ZCode\ZCode.exe"
        )
    },
    [pscustomobject]@{
        Name = 'Visual Studio Installer'
        Hint = 'Setup / workloads and updates'
        StartMenu = 'Visual Studio Installer.lnk'
        Candidates = @(
            "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\setup.exe"
        )
    }
)

$script:appIconCache = @{}
$script:appTargetCache = @{}

function Resolve-DeskShortcutTarget([string]$Path) {
    if (-not $Path -or $Path -notmatch '\.lnk$') { return $Path }
    if ($script:appTargetCache.ContainsKey($Path)) { return $script:appTargetCache[$Path] }
    $target = $Path
    try {
        $shell = New-Object -ComObject WScript.Shell
        try {
            $shortcut = $shell.CreateShortcut($Path)
            try {
                if ($shortcut.TargetPath) { $target = $shortcut.TargetPath }
            } finally {
                [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut)
            }
        } finally {
            [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)
        }
    } catch { $target = $Path }
    $script:appTargetCache[$Path] = $target
    return $target
}

function Resolve-DeskVisualStudioPath {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) { return $null }
    try {
        $installations = @(& $vswhere -products * -requires Microsoft.VisualStudio.Component.CoreEditor -property installationPath 2>$null)
        foreach ($installation in $installations) {
            $devenv = Join-Path ([string]$installation) 'Common7\IDE\devenv.exe'
            if (Test-Path -LiteralPath $devenv -PathType Leaf) { return $devenv }
        }
    } catch { }
    return $null
}

function Resolve-DeskAppPath($Definition) {
    if ($Definition.Resolver -eq 'vswhere') {
        $visualStudio = Resolve-DeskVisualStudioPath
        if ($visualStudio) { return $visualStudio }
    }
    foreach ($candidate in @($Definition.Candidates)) {
        if (-not $candidate) { continue }
        $expanded = [Environment]::ExpandEnvironmentVariables([string]$candidate)
        if ($expanded -match '[\*\?]') {
            try {
                $match = Get-ChildItem -Path $expanded -File -ErrorAction SilentlyContinue | Select-Object -First 1
                if ($match -and (Test-Path -LiteralPath $match.FullName -PathType Leaf)) { return $match.FullName }
            } catch { }
        } elseif (Test-Path -LiteralPath $expanded -PathType Leaf) {
            return $expanded
        }
    }
    if ($Definition.StartMenu) {
        foreach ($folder in @("$env:APPDATA\Microsoft\Windows\Start Menu\Programs", "$env:ProgramData\Microsoft\Windows\Start Menu\Programs")) {
            if (-not (Test-Path -LiteralPath $folder -PathType Container)) { continue }
            try {
                $match = Get-ChildItem -LiteralPath $folder -Recurse -File -Filter $Definition.StartMenu -ErrorAction SilentlyContinue | Select-Object -First 1
                if ($match) { return $match.FullName }
            } catch { }
        }
    }
    return $null
}

function New-DeskLetterIcon([string]$Text) {
    $letter = if ([string]::IsNullOrWhiteSpace($Text)) { '?' } else { $Text.Substring(0, 1).ToUpperInvariant() }
    $visual = [Windows.Media.DrawingVisual]::new()
    $drawing = $visual.RenderOpen()
    try {
        $background = [Windows.Media.SolidColorBrush]::new([Windows.Media.Color]::FromRgb(9, 24, 15))
        $border = [Windows.Media.SolidColorBrush]::new([Windows.Media.Color]::FromRgb(31, 92, 56))
        $pen = [Windows.Media.Pen]::new($border, 2)
        $drawing.DrawRoundedRectangle($background, $pen, [Windows.Rect]::new(1, 1, 62, 62), 12, 12)
        $typeface = [Windows.Media.Typeface]::new('Segoe UI Semibold')
        $brush = [Windows.Media.SolidColorBrush]::new([Windows.Media.Color]::FromRgb(0, 255, 156))
        $formatted = [Windows.Media.FormattedText]::new($letter, [Globalization.CultureInfo]::InvariantCulture, [Windows.FlowDirection]::LeftToRight, $typeface, 30, $brush, 1.0)
        $x = (64 - $formatted.Width) / 2
        $y = (64 - $formatted.Height) / 2
        $drawing.DrawText($formatted, [Windows.Point]::new($x, $y))
    } finally {
        $drawing.Close()
    }
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new(64, 64, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $bitmap.Freeze()
    return $bitmap
}

function Get-DeskAppIcon($App) {
    $key = if ($App.Url) { 'url|' + $App.Url.ToLowerInvariant() } else { 'file|' + ([string]$App.Path).ToLowerInvariant() }
    if ($script:appIconCache.ContainsKey($key)) { return $script:appIconCache[$key] }

    $icon = $null
    if (-not $App.Url) {
        $target = Resolve-DeskShortcutTarget $App.Path
        if ($target -and (Test-Path -LiteralPath $target -PathType Leaf)) {
            try {
                Add-Type -AssemblyName System.Drawing -ErrorAction SilentlyContinue
                $drawingIcon = [System.Drawing.Icon]::ExtractAssociatedIcon($target)
                if ($drawingIcon) {
                    try {
                        # Decode the icon straight from its handle. A BitmapImage built
                        # from a saved ICO stream renders blank once the stream closes.
                        $source = [System.Windows.Interop.Imaging]::CreateBitmapSourceFromHIcon(
                            $drawingIcon.Handle,
                            [System.Windows.Int32Rect]::Empty,
                            [System.Windows.Media.Imaging.BitmapSizeOptions]::FromEmptyOptions())
                        $source.Freeze()
                        $icon = $source
                    } finally {
                        $drawingIcon.Dispose()
                    }
                }
            } catch { }
        }
    }
    if (-not $icon) { $icon = New-DeskLetterIcon $App.Name }
    $script:appIconCache[$key] = $icon
    return $icon
}

function Get-DeskAppCatalog {
    $apps = @()
    foreach ($definition in $script:deskAppDefinitions) {
        $path = if ($definition.Url) { '' } else { Resolve-DeskAppPath $definition }
        if (-not $definition.Url -and -not $path) { continue }
        $apps += [pscustomobject]@{
            Name = $definition.Name
            Hint = $definition.Hint
            Path = $path
            Url = [string]$definition.Url
            Location = if ($definition.Url) { [string]$definition.Url } else { $path }
            IsCustom = $false
            Icon = $null
        }
    }
    foreach ($custom in @($script:state.DevApps)) {
        if (-not $custom -or -not $custom.Path) { continue }
        if (-not (Test-Path -LiteralPath $custom.Path -PathType Leaf)) { continue }
        $apps += [pscustomobject]@{
            Name = if ($custom.Name) { [string]$custom.Name } else { [IO.Path]::GetFileNameWithoutExtension([string]$custom.Path) }
            Hint = 'Custom app / added by you'
            Path = [string]$custom.Path
            Url = ''
            Location = [string]$custom.Path
            IsCustom = $true
            Icon = $null
        }
    }

    $seen = @{}
    $unique = @()
    foreach ($app in $apps) {
        $key = if ($app.Url) { 'url|' + $app.Url.ToLowerInvariant() } else { 'file|' + (Resolve-DeskShortcutTarget $app.Path).ToLowerInvariant() }
        if ($seen.ContainsKey($key)) { continue }
        $seen[$key] = $true
        $unique += $app
    }
    foreach ($app in $unique) { $app.Icon = Get-DeskAppIcon $app }
    return @($unique)
}

function Resolve-DeskAppLaunch($App) {
    if (-not $App) { throw 'Choose an app first.' }
    if ($App.Url) {
        return [pscustomobject]@{ FilePath = [string]$App.Url; Arguments = ''; WorkingDirectory = '' }
    }
    if (-not $App.Path -or -not (Test-Path -LiteralPath $App.Path -PathType Leaf)) {
        throw "The app could not be found: $($App.Path)"
    }
    return [pscustomobject]@{
        FilePath = [string]$App.Path
        Arguments = ''
        WorkingDirectory = (Split-Path ([string]$App.Path) -Parent)
    }
}

function Launch-DeskApp($App) {
    if (-not $App) { return }
    try {
        $launch = Resolve-DeskAppLaunch $App
        if ($launch.Arguments) {
            Start-Process -FilePath $launch.FilePath -ArgumentList $launch.Arguments -WorkingDirectory $launch.WorkingDirectory
        } elseif ($launch.WorkingDirectory) {
            Start-Process -FilePath $launch.FilePath -WorkingDirectory $launch.WorkingDirectory
        } else {
            Start-Process -FilePath $launch.FilePath
        }
        Add-DeskLog "Launched $($App.Name) from the dev toolkit."
        $script:ui.Status.Text = "Launched $($App.Name)."
    } catch {
        Add-DeskLog ('Could not launch ' + $App.Name + ': ' + $_.Exception.Message)
        [void][Windows.MessageBox]::Show($script:window, ('Could not launch ' + $App.Name + '.' + "`n`n" + $_.Exception.Message), 'Dev toolkit', 'OK', 'Warning')
    }
}

function Add-DeskCustomApp {
    $dialog = New-Object Windows.Forms.OpenFileDialog
    $dialog.Title = 'Add an app to the dev toolkit'
    $dialog.Filter = 'Applications and shortcuts (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd|All files (*.*)|*.*'
    $dialog.CheckFileExists = $true
    try {
        if ($dialog.ShowDialog() -ne 'OK') { return }
        $path = $dialog.FileName
        if (@($script:state.DevApps | Where-Object { $_.Path -eq $path }).Count) {
            $script:ui.Status.Text = 'That app is already on the toolkit.'
            return
        }
        $name = [IO.Path]::GetFileNameWithoutExtension($path)
        try {
            $info = [Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-DeskShortcutTarget $path))
            if ($info.ProductName) { $name = $info.ProductName.Trim() }
        } catch { }
        $script:state.DevApps = @($script:state.DevApps) + [pscustomobject]@{ Name = $name; Path = $path }
        Save-Workspace
        $script:ui.AppSearch.Text = ''
        Refresh-Apps $path
        $script:ui.Status.Text = "Added $name to the dev toolkit."
    } finally {
        $dialog.Dispose()
    }
}

function Remove-DeskCustomApp {
    $app = $script:ui.AppTiles.SelectedItem
    if (-not $app -or -not $app.IsCustom) { return }
    if ([Windows.MessageBox]::Show($script:window, "Remove $($app.Name) from the toolkit? The app itself is not uninstalled.", 'Remove app', 'YesNo', 'Question') -ne 'Yes') { return }
    $script:state.DevApps = @($script:state.DevApps | Where-Object { $_.Path -ne $app.Path })
    Save-Workspace
    Refresh-Apps
    $script:ui.Status.Text = "Removed $($app.Name) from the dev toolkit."
}
