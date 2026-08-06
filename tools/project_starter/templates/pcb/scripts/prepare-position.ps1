param(
  [Parameter(Mandatory=$true)][double]$X,
  [Parameter(Mandatory=$true)][double]$Y,
  [ValidateSet("x","y")][string]$MirrorAxis = "y"
)

$ErrorActionPreference = "Stop"

New-Item -ItemType Directory -Force -Path "gerber\prepared", "gerber\ready" | Out-Null
Remove-Item -Force -ErrorAction SilentlyContinue "gerber\prepared\*"
Remove-Item -Force -ErrorAction SilentlyContinue "gerber\ready\*"

ruby scripts/prepare-drill.rb  gerber/Drill_PTH_Through.DRL     gerber/prepared/Drill_PTH_Through.DRL     $X $Y
ruby scripts/prepare-drill.rb  gerber/Drill_PTH_Through_Via.DRL gerber/prepared/Drill_PTH_Through_Via.DRL $X $Y

ruby scripts/prepare-gerber.rb gerber/Gerber_BoardOutlineLayer.GKO  gerber/prepared/Gerber_BoardOutlineLayer.GKO  $X $Y
ruby scripts/prepare-gerber.rb gerber/Gerber_BottomLayer.GBL        gerber/prepared/Gerber_BottomLayer.GBL        $X $Y
if (Test-Path gerber/Gerber_BottomSilkscreenLayer.GBO) {
  ruby scripts/prepare-gerber.rb gerber/Gerber_BottomSilkscreenLayer.GBO gerber/prepared/Gerber_BottomSilkscreenLayer.GBO $X $Y
}
ruby scripts/prepare-gerber.rb gerber/Gerber_BottomSolderMaskLayer.GBS gerber/prepared/Gerber_BottomSolderMaskLayer.GBS $X $Y
ruby scripts/prepare-gerber.rb gerber/Gerber_TopLayer.GTL           gerber/prepared/Gerber_TopLayer.GTL           $X $Y
ruby scripts/prepare-gerber.rb gerber/Gerber_TopSilkscreenLayer.GTO gerber/prepared/Gerber_TopSilkscreenLayer.GTO $X $Y
ruby scripts/prepare-gerber.rb gerber/Gerber_TopSolderMaskLayer.GTS gerber/prepared/Gerber_TopSolderMaskLayer.GTS $X $Y

Copy-Item gerber/prepared/Gerber_BoardOutlineLayer.GKO  gerber/ready/
Copy-Item gerber/prepared/Gerber_TopLayer.GTL           gerber/ready/
Copy-Item gerber/prepared/Gerber_TopSilkscreenLayer.GTO gerber/ready/
Copy-Item gerber/prepared/Gerber_TopSolderMaskLayer.GTS gerber/ready/

ruby scripts/mirror-gerber.rb gerber/prepared/Gerber_BoardOutlineLayer.GKO gerber/prepared/Gerber_BottomLayer.GBL gerber/ready/Gerber_BottomLayer.GBL $MirrorAxis
if (Test-Path gerber/prepared/Gerber_BottomSilkscreenLayer.GBO) {
  ruby scripts/mirror-gerber.rb gerber/prepared/Gerber_BoardOutlineLayer.GKO gerber/prepared/Gerber_BottomSilkscreenLayer.GBO gerber/ready/Gerber_BottomSilkscreenLayer.GBO $MirrorAxis
}
ruby scripts/mirror-gerber.rb gerber/prepared/Gerber_BoardOutlineLayer.GKO gerber/prepared/Gerber_BottomSolderMaskLayer.GBS gerber/ready/Gerber_BottomSolderMaskLayer.GBS $MirrorAxis
ruby scripts/mirror-drill.rb  gerber/prepared/Gerber_BoardOutlineLayer.GKO gerber/prepared/Drill_PTH_Through.DRL gerber/ready/Drill_PTH_Through.DRL $MirrorAxis
ruby scripts/mirror-drill.rb  gerber/prepared/Gerber_BoardOutlineLayer.GKO gerber/prepared/Drill_PTH_Through_Via.DRL gerber/ready/Drill_PTH_Through_Via.DRL $MirrorAxis

Write-Host ""
Write-Host "Prepared files are in gerber\ready"
Write-Host "Open those files in FlatCAM, not the raw files in gerber\."

