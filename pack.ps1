#Requires -Version 7
<#
.SYNOPSIS
    Produces the release ZIP: a self-contained, single-file ThemeToggleTray.exe.
.DESCRIPTION
    Unlike install.ps1 (which builds a small framework-dependent exe for this machine), this
    bundles the .NET runtime so the result runs on any x64 Windows PC with no prerequisites.
    Do not add PublishTrimmed: WinForms is not trim-safe and the result breaks at runtime.
.PARAMETER Version
    Version string for the ZIP name. Defaults to <Version> in the .csproj.
#>

param([string]$Version)

$ErrorActionPreference = 'Stop'

$root    = $PSScriptRoot
$project = Join-Path $root 'ThemeToggleTray.csproj'
$output  = Join-Path $root 'release'
$stage   = Join-Path $output 'stage'

if (-not $Version) {
    [xml]$csproj = Get-Content $project
    $Version = @($csproj.Project.PropertyGroup.Version | Where-Object { $_ })[0]
    if (-not $Version) { throw 'No <Version> in the .csproj; pass -Version instead.' }
}

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }

Write-Host "Publishing self-contained v$Version..." -ForegroundColor Cyan
dotnet publish $project -c Release `
    -p:SelfContained=true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -o $stage
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$exe = Join-Path $stage 'ThemeToggleTray.exe'
$zip = Join-Path $output "ThemeToggleTray-v$Version-win-x64.zip"

# README ships alongside the exe so the SmartScreen and startup notes travel with the download.
Copy-Item (Join-Path $root 'README.md') $stage -Force

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip

$exeHash = (Get-FileHash $exe -Algorithm SHA256).Hash
$zipHash = (Get-FileHash $zip -Algorithm SHA256).Hash
Remove-Item $stage -Recurse -Force

Write-Host ''
Write-Host "ZIP        : $zip" -ForegroundColor Green
Write-Host ("size       : {0:N1} MB" -f ((Get-Item $zip).Length / 1MB))
# Publish the ZIP hash: that is what people download. The exe hash is for anyone verifying the
# extracted binary. Note the ZIP hash changes on every pack even for identical input, because
# Compress-Archive stores timestamps.
Write-Host "SHA256 zip : $zipHash"
Write-Host "SHA256 exe : $exeHash"
Write-Host ''
Write-Host 'Attach the ZIP to a GitHub Release - do not commit it.' -ForegroundColor Yellow
