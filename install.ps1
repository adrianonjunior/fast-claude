<#
.SYNOPSIS
  Installs Fast Claude for the current user (no admin needed).

.DESCRIPTION
  One-line install (PowerShell):
    irm https://raw.githubusercontent.com/adrianonjunior/fast-claude/main/install.ps1 | iex

  Or from an extracted release zip:
    powershell -ExecutionPolicy Bypass -File .\install.ps1

  What it does:
    - copies FastClaude.exe and FastClaudePC.exe to %LOCALAPPDATA%\FastClaude
    - adds a Start menu shortcut and (unless -NoStartup) starts it with Windows
    - starts Fast Claude; the first run asks which shortcut opens it

.PARAMETER Hotkey
  Shortcut to set right away, e.g. "Ctrl+Alt+Space", "Ctrl+Shift+K", "Copilot". Skips the welcome dialog.
.PARAMETER FromSource
  Downloads the source and compiles it on this PC with the C# compiler built into Windows instead of using the prebuilt exes.
.PARAMETER Version
  Release tag to install (default: latest).
.PARAMETER NoStartup
  Don't start with Windows.
.PARAMETER NoClaudeIcon
  Don't use the Claude Desktop icon even if Claude Desktop is installed.
#>
param(
    [string]$Hotkey = '',
    [switch]$FromSource,
    [string]$Version = 'latest',
    [switch]$NoStartup,
    [switch]$NoClaudeIcon
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$Repo = 'adrianonjunior/fast-claude'
$Dir = Join-Path $env:LOCALAPPDATA 'FastClaude'

function Say($msg, $color = 'Gray') { Write-Host $msg -ForegroundColor $color }

Say ''
Say '  Fast Claude installer' 'White'
Say ''

# 1. get the exes: next to this script (zip), compiled from source, or from the GitHub release
$here = if ($PSCommandPath) { Split-Path $PSCommandPath } else { $null }
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("fastclaude-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $tmp | Out-Null
try {
    if (-not $FromSource -and $here -and (Test-Path (Join-Path $here 'FastClaude.exe'))) {
        $src = $here
        Say "  Using files from $here"
    }
    elseif ($FromSource) {
        $ref = if ($Version -eq 'latest') { 'refs/heads/main' } else { "refs/tags/$Version" }
        Say "  Downloading source ($ref)..."
        Invoke-WebRequest "https://github.com/$Repo/archive/$ref.zip" -OutFile "$tmp\src.zip" -UseBasicParsing
        Expand-Archive "$tmp\src.zip" "$tmp\src"
        $proj = (Get-ChildItem "$tmp\src" -Directory | Select-Object -First 1).FullName
        Say '  Compiling...'
        & powershell -NoProfile -ExecutionPolicy Bypass -File "$proj\build.ps1" | Out-Null
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path "$proj\dist\FastClaude.exe")) { throw 'Compilation failed' }
        $src = "$proj\dist"
    }
    else {
        $api = if ($Version -eq 'latest') { "https://api.github.com/repos/$Repo/releases/latest" } else { "https://api.github.com/repos/$Repo/releases/tags/$Version" }
        Say '  Looking up the release...'
        $rel = Invoke-RestMethod $api -UseBasicParsing -Headers @{ 'User-Agent' = 'fast-claude-installer' }
        $asset = $rel.assets | Where-Object { $_.name -like 'FastClaude-*.zip' } | Select-Object -First 1
        if (-not $asset) { throw "No FastClaude zip in release $($rel.tag_name)" }
        Say "  Downloading $($asset.name) ($($rel.tag_name))..."
        Invoke-WebRequest $asset.browser_download_url -OutFile "$tmp\fc.zip" -UseBasicParsing
        $sum = $rel.assets | Where-Object { $_.name -eq "$($asset.name).sha256" } | Select-Object -First 1
        if ($sum) {
            Invoke-WebRequest $sum.browser_download_url -OutFile "$tmp\fc.sha256" -UseBasicParsing
            $want = ((Get-Content "$tmp\fc.sha256" -Raw) -split '\s+')[0].ToLower()
            $got = (Get-FileHash "$tmp\fc.zip" -Algorithm SHA256).Hash.ToLower()
            if ($want -ne $got) { throw "Checksum mismatch: expected $want, got $got" }
            Say '  Checksum OK'
        }
        Expand-Archive "$tmp\fc.zip" "$tmp\fc"
        $src = "$tmp\fc"
    }

    # 2. stop a running copy and copy the files
    Get-Process FastClaude -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    New-Item -ItemType Directory -Force $Dir | Out-Null
    Copy-Item "$src\FastClaude.exe", "$src\FastClaudePC.exe" $Dir -Force
    foreach ($f in 'uninstall.ps1', 'README.md', 'LICENSE') { if (Test-Path "$src\$f") { Copy-Item "$src\$f" $Dir -Force } }
    Say "  Installed to $Dir" 'Green'
}
finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }

# 3. optional: use the Claude Desktop icon if it is installed on this PC (never shipped with Fast Claude)
if (-not $NoClaudeIcon -and -not (Test-Path "$Dir\logo.png")) {
    try {
        $pkg = Get-AppxPackage -Name '*Claude*' -ErrorAction SilentlyContinue | Where-Object { $_.Publisher -match 'Anthropic' } | Select-Object -First 1
        if ($pkg) {
            $logo = Get-ChildItem $pkg.InstallLocation -Recurse -Filter 'Square44x44Logo.targetsize-256*.png' -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($logo) { Copy-Item $logo.FullName "$Dir\logo.png"; Say '  Using the Claude Desktop icon' }
        }
    } catch { }
}

# 4. shortcut setting
if ($Hotkey) {
    $cfg = "$Dir\config.txt"
    $lines = @(); if (Test-Path $cfg) { $lines = @(Get-Content $cfg | Where-Object { $_ -notmatch '^hotkey=' }) }
    $lines += "hotkey=$Hotkey"
    [IO.File]::WriteAllLines($cfg, [string[]]$lines, (New-Object Text.UTF8Encoding $false))
}

# 5. Start menu shortcut and startup
$sh = New-Object -ComObject WScript.Shell
$lnk = $sh.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'Fast Claude.lnk'))
$lnk.TargetPath = "$Dir\FastClaude.exe"
$lnk.WorkingDirectory = $Dir
$lnk.Description = 'Fast Claude'
$lnk.Save()
$lnk = $sh.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'Fast Claude Settings.lnk'))
$lnk.TargetPath = "$Dir\FastClaude.exe"
$lnk.Arguments = '--settings'
$lnk.WorkingDirectory = $Dir
$lnk.Save()
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
# Run key starts it at sign-in; Fast Claude itself then creates a hidden task that reopens it within
# 10 minutes if it was closed or killed (Windows sometimes restarts the shell without running startup apps)
$cfg = "$Dir\config.txt"
$lines = @(); if (Test-Path $cfg) { $lines = @(Get-Content $cfg | Where-Object { $_ -notmatch '^autostart=' }) }
$lines += "autostart=$(if ($NoStartup) { '0' } else { '1' })"
[IO.File]::WriteAllLines($cfg, [string[]]$lines, (New-Object Text.UTF8Encoding $false))
if ($NoStartup) {
    Remove-ItemProperty $run -Name FastClaude -ErrorAction SilentlyContinue
    schtasks.exe /Delete /F /TN FastClaude 2>$null | Out-Null
}
else { Set-ItemProperty $run -Name FastClaude -Value "`"$Dir\FastClaude.exe`" --startup" }

# 6. Claude Code check
$claude = Join-Path $env:USERPROFILE '.local\bin\claude.exe'
if (-not (Test-Path $claude) -and -not (Get-Command claude -ErrorAction SilentlyContinue)) {
    Say ''
    Say '  Claude Code is not installed yet. Fast Claude needs it. Install it with:' 'Yellow'
    Say '    irm https://claude.ai/install.ps1 | iex' 'White'
    Say '  then run "claude" once in a terminal to sign in.' 'Yellow'
}

# 7. start
Start-Process "$Dir\FastClaude.exe" -ArgumentList '--startup'
Say ''
$current = $null
if (Test-Path "$Dir\config.txt") { $current = (Get-Content "$Dir\config.txt" | Where-Object { $_ -match '^hotkey=' } | Select-Object -First 1) -replace '^hotkey=', '' }
if ($current) { Say "  Done! Press $current anywhere to open Fast Claude." 'Green' }
else { Say '  Done! Fast Claude is running: pick your shortcut in the window that opened.' 'Green' }
Say '  Settings: tray icon > Settings, or type /settings in the window.'
Say ''
