param(
  [string]$Ruby = "ruby",
  [string]$LaserXOffset = "-0.5",
  [string]$LaserYOffset = "0.3",
  [string]$TopPadDepthRule = "0.1366=0.012",
  [string]$BottomPadDepthRule = "0.1366=0.012"
)

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path "cut" | Out-Null

# T1: 1.0 mm endmill, large holes and final cutout
# T2: 0.1 mm / 60 deg V-bit, isolation
# T3: 2.0 mm endmill, alignment peg holes
# T5: 0.3 mm / 30 deg V-bit or spring bit, solder mask pad clearing
# T6: 0.5 mm endmill, vias/small holes

& $Ruby scripts/post-makera.rb flatcam/step1-top-iso.nc T2

# Laser steps are optional. Comment these if using only CNC pad clearing / no silkscreen.
if (Test-Path flatcam/step2-top-pads.nc) {
  & $Ruby scripts/post-laser-makera.rb flatcam/step2-top-pads.nc 70 $LaserXOffset $LaserYOffset 900
}
if (Test-Path flatcam/step2-top-silk.nc) {
  & $Ruby scripts/post-laser-makera.rb flatcam/step2-top-silk.nc 10 $LaserXOffset $LaserYOffset 150
}

if (Test-Path flatcam/step3-top-pads.nc) {
  & $Ruby scripts/post-makera.rb flatcam/step3-top-pads.nc T5 $TopPadDepthRule
}

& $Ruby scripts/post-makera.rb flatcam/step4-top-align.nc T3
& $Ruby scripts/post-makera.rb flatcam/step5-bot-iso.nc T2

if (Test-Path flatcam/step6-bot-pads.nc) {
  & $Ruby scripts/post-laser-makera.rb flatcam/step6-bot-pads.nc 70 $LaserXOffset $LaserYOffset 900
}
if (Test-Path flatcam/step6-bot-silk.nc) {
  & $Ruby scripts/post-laser-makera.rb flatcam/step6-bot-silk.nc 10 $LaserXOffset $LaserYOffset 150
}

if (Test-Path flatcam/step7-bot-pads.nc) {
  & $Ruby scripts/post-makera.rb flatcam/step7-bot-pads.nc T5 $BottomPadDepthRule
}

# Final combined operation. Create these three FlatCAM files before enabling:
# flatcam/step8-small-holes.nc, flatcam/step9-big-holes.nc, flatcam/step10-cutout.nc
if ((Test-Path flatcam/step8-small-holes.nc) -and (Test-Path flatcam/step9-big-holes.nc) -and (Test-Path flatcam/step10-cutout.nc)) {
  & $Ruby scripts/combine.rb cut/step8-final.nc flatcam/step8-small-holes.nc:T6 flatcam/step9-big-holes.nc:T1 flatcam/step10-cutout.nc:T1
}

