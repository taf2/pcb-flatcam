param(
  [string]$FlatcamExe = $env:FLATCAM_EXE,
  [switch]$AllowRunningFlatcam
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $Root

if ($FlatcamExe -eq "") {
  $FlatcamExe = "C:\Users\taf2\Documents\FlatCAM\FlatCAM.exe"
}

if (-not (Test-Path $FlatcamExe)) {
  throw "FlatCAM executable not found: $FlatcamExe. Set FLATCAM_EXE or pass -FlatcamExe."
}

$Script = Get-ChildItem -Path "flatcam" -Filter "load_*.FlatScript" -File |
  Sort-Object LastWriteTime -Descending |
  Select-Object -First 1

if (-not $Script) {
  throw "No flatcam/load_*.FlatScript found. Run .\scripts\setup.ps1 first."
}

if (-not $AllowRunningFlatcam -and (Get-Process -Name "FlatCAM" -ErrorAction SilentlyContinue)) {
  throw "FlatCAM.exe is already running. Close it first, or pass -AllowRunningFlatcam."
}

Write-Host "Opening FlatCAM with: $($Script.FullName)"
& $FlatcamExe "--shellfile=$($Script.FullName)"

