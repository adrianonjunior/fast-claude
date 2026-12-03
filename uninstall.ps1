<#
.SYNOPSIS
  Removes Fast Claude for the current user.
.EXAMPLE
  & "$env:LOCALAPPDATA\FastClaude\uninstall.ps1"            # removes everything
  & "$env:LOCALAPPDATA\FastClaude\uninstall.ps1" -KeepData  # keeps conversations, watch logs and settings
  Notes saved in Documents are never touched.
#>
param([switch]$KeepData)
$ErrorActionPreference = 'Continue'
$Dir = Join-Path $env:LOCALAPPDATA 'FastClaude'

schtasks.exe /Delete /F /TN FastClaude 2>$null | Out-Null
Get-Process FastClaude, FastClaudePC -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 600
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name FastClaude -ErrorAction SilentlyContinue
$programs = [Environment]::GetFolderPath('Programs')
Remove-Item (Join-Path $programs 'Fast Claude.lnk'), (Join-Path $programs 'Fast Claude Settings.lnk') -ErrorAction SilentlyContinue

if ($KeepData) {
    Get-ChildItem $Dir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne 'config.txt' } | Remove-Item -Force
    Remove-Item (Join-Path $Dir 'tmp') -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "Fast Claude removed. Conversations and settings kept in $Dir"
}
else {
    Remove-Item $Dir -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host 'Fast Claude removed.'
}
