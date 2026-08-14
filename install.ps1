#Requires -Version 7
<#
.SYNOPSIS
    Builds ThemeToggleTray, installs it to a stable location, and registers it to start at logon.
.DESCRIPTION
    The exe is copied out of bin\ into %LOCALAPPDATA%\ThemeToggleTray so the Run key points at a
    path that survives a rebuild or a clean. No admin rights are needed; everything is per-user.
#>

$ErrorActionPreference = 'Stop'

$projectDir = $PSScriptRoot
$publishDir = Join-Path $projectDir 'publish'
$installDir = Join-Path $env:LOCALAPPDATA 'ThemeToggleTray'
$targetExe  = Join-Path $installDir 'ThemeToggleTray.exe'
$runKey     = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runValue   = 'ThemeToggleTray'

Write-Host 'Publishing...' -ForegroundColor Cyan
dotnet publish (Join-Path $projectDir 'ThemeToggleTray.csproj') -c Release -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$running = Get-Process -Name 'ThemeToggleTray' -ErrorAction SilentlyContinue
if ($running) {
    Write-Host 'Stopping the running instance...' -ForegroundColor Cyan
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 300   # let the file lock clear before overwriting
}

New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Copy-Item (Join-Path $publishDir 'ThemeToggleTray.exe') $targetExe -Force

New-ItemProperty -Path $runKey -Name $runValue -Value "`"$targetExe`"" -PropertyType String -Force | Out-Null
Write-Host "Registered for startup: $runKey\$runValue" -ForegroundColor Cyan

Start-Process $targetExe
Write-Host "Running from $targetExe - look for the sun/moon icon in the tray." -ForegroundColor Green
