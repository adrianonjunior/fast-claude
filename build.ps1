<#
.SYNOPSIS
  Builds Fast Claude with the C# compiler that ships with Windows (.NET Framework 4.x). No SDK needed.
.EXAMPLE
  .\build.ps1                 # builds dist\FastClaude.exe and dist\FastClaudePC.exe
  .\build.ps1 -Package        # also creates dist\FastClaude-<version>.zip for a release
#>
param([switch]$Package)
$ErrorActionPreference = 'Stop'
$root = Split-Path $MyInvocation.MyCommand.Path
$dist = Join-Path $root 'dist'
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path "$fw\csc.exe")) { $fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$csc = Join-Path $fw 'csc.exe'
if (-not (Test-Path $csc)) { throw ".NET Framework 4 compiler not found ($csc)" }
$wpf = Join-Path $fw 'WPF'

$version = (Select-String -Path "$root\src\FastClaude.cs" -Pattern 'AssemblyVersion\("([\d\.]+)"\)').Matches[0].Groups[1].Value
New-Item -ItemType Directory -Force $dist | Out-Null
if (-not (Test-Path "$root\assets\app.ico")) { & "$root\tools\make-icon.ps1" | Out-Null }

$common = '/nologo', '/codepage:65001', '/optimize+', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Web.Extensions.dll'

& $csc @common /target:winexe "/win32icon:$root\assets\app.ico" "/out:$dist\FastClaude.exe" `
    "/r:$wpf\UIAutomationClient.dll" "/r:$wpf\UIAutomationTypes.dll" "/r:$wpf\WindowsBase.dll" `
    "$root\src\FastClaude.cs"
if ($LASTEXITCODE -ne 0) { throw 'FastClaude.exe failed to compile' }

& $csc @common /target:exe "/win32icon:$root\assets\app.ico" "/out:$dist\FastClaudePC.exe" "$root\src\FastClaudePC.cs"
if ($LASTEXITCODE -ne 0) { throw 'FastClaudePC.exe failed to compile' }

"built v$version -> $dist"

if ($Package) {
    $stage = Join-Path $dist 'pkg'
    Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory $stage | Out-Null
    Copy-Item "$dist\FastClaude.exe", "$dist\FastClaudePC.exe", "$root\install.ps1", "$root\uninstall.ps1", "$root\README.md", "$root\LICENSE" $stage
    $zip = Join-Path $dist "FastClaude-$version.zip"
    Remove-Item $zip -ErrorAction SilentlyContinue
    Compress-Archive -Path "$stage\*" -DestinationPath $zip
    Remove-Item $stage -Recurse -Force
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
    "$hash  FastClaude-$version.zip" | Set-Content "$zip.sha256" -Encoding ascii
    "package: $zip"
    "sha256:  $hash"
}
