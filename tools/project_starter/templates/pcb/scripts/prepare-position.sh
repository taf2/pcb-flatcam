#!/usr/bin/env bash
set -euo pipefail

X="${1:?Usage: sh scripts/prepare-position.sh x_offset_mm y_offset_mm [mirror_axis]}"
Y="${2:?Usage: sh scripts/prepare-position.sh x_offset_mm y_offset_mm [mirror_axis]}"
MIRROR_AXIS="${3:-y}"

mkdir -p gerber/prepared gerber/ready
rm -f gerber/prepared/* gerber/ready/*

ruby scripts/prepare-drill.rb  gerber/Drill_PTH_Through.DRL     gerber/prepared/Drill_PTH_Through.DRL     "$X" "$Y"
ruby scripts/prepare-drill.rb  gerber/Drill_PTH_Through_Via.DRL gerber/prepared/Drill_PTH_Through_Via.DRL "$X" "$Y"

ruby scripts/prepare-gerber.rb gerber/Gerber_BoardOutlineLayer.GKO  gerber/prepared/Gerber_BoardOutlineLayer.GKO  "$X" "$Y"
ruby scripts/prepare-gerber.rb gerber/Gerber_BottomLayer.GBL        gerber/prepared/Gerber_BottomLayer.GBL        "$X" "$Y"
[[ -f gerber/Gerber_BottomSilkscreenLayer.GBO ]] && ruby scripts/prepare-gerber.rb gerber/Gerber_BottomSilkscreenLayer.GBO gerber/prepared/Gerber_BottomSilkscreenLayer.GBO "$X" "$Y"
ruby scripts/prepare-gerber.rb gerber/Gerber_BottomSolderMaskLayer.GBS gerber/prepared/Gerber_BottomSolderMaskLayer.GBS "$X" "$Y"
ruby scripts/prepare-gerber.rb gerber/Gerber_TopLayer.GTL           gerber/prepared/Gerber_TopLayer.GTL           "$X" "$Y"
ruby scripts/prepare-gerber.rb gerber/Gerber_TopSilkscreenLayer.GTO gerber/prepared/Gerber_TopSilkscreenLayer.GTO "$X" "$Y"
ruby scripts/prepare-gerber.rb gerber/Gerber_TopSolderMaskLayer.GTS gerber/prepared/Gerber_TopSolderMaskLayer.GTS "$X" "$Y"

cp gerber/prepared/Gerber_BoardOutlineLayer.GKO  gerber/ready/
cp gerber/prepared/Gerber_TopLayer.GTL           gerber/ready/
cp gerber/prepared/Gerber_TopSilkscreenLayer.GTO gerber/ready/
cp gerber/prepared/Gerber_TopSolderMaskLayer.GTS gerber/ready/

ruby scripts/mirror-gerber.rb gerber/prepared/Gerber_BoardOutlineLayer.GKO gerber/prepared/Gerber_BottomLayer.GBL gerber/ready/Gerber_BottomLayer.GBL "$MIRROR_AXIS"
[[ -f gerber/prepared/Gerber_BottomSilkscreenLayer.GBO ]] && ruby scripts/mirror-gerber.rb gerber/prepared/Gerber_BoardOutlineLayer.GKO gerber/prepared/Gerber_BottomSilkscreenLayer.GBO gerber/ready/Gerber_BottomSilkscreenLayer.GBO "$MIRROR_AXIS"
ruby scripts/mirror-gerber.rb gerber/prepared/Gerber_BoardOutlineLayer.GKO gerber/prepared/Gerber_BottomSolderMaskLayer.GBS gerber/ready/Gerber_BottomSolderMaskLayer.GBS "$MIRROR_AXIS"
ruby scripts/mirror-drill.rb  gerber/prepared/Gerber_BoardOutlineLayer.GKO gerber/prepared/Drill_PTH_Through.DRL gerber/ready/Drill_PTH_Through.DRL "$MIRROR_AXIS"
ruby scripts/mirror-drill.rb  gerber/prepared/Gerber_BoardOutlineLayer.GKO gerber/prepared/Drill_PTH_Through_Via.DRL gerber/ready/Drill_PTH_Through_Via.DRL "$MIRROR_AXIS"

echo
echo "Prepared files are in gerber/ready"
echo "Open those files in FlatCAM, not the raw files in gerber/."

