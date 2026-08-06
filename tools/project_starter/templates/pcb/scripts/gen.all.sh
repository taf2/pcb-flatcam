#!/usr/bin/env bash
set -euo pipefail

RB="${RB:-ruby}"
LASER_X_OFFSET="${LASER_X_OFFSET:--0.5}"
LASER_Y_OFFSET="${LASER_Y_OFFSET:-0.3}"
TOP_PAD_DEPTH_RULE="${TOP_PAD_DEPTH_RULE:-0.1366=0.012}"
BOTTOM_PAD_DEPTH_RULE="${BOTTOM_PAD_DEPTH_RULE:-0.1366=0.012}"

mkdir -p cut

# T1: 1.0 mm endmill, large holes and final cutout
# T2: 0.1 mm / 60 deg V-bit, isolation
# T3: 2.0 mm endmill, alignment peg holes
# T5: 0.3 mm / 30 deg V-bit or spring bit, solder mask pad clearing
# T6: 0.5 mm endmill, vias/small holes

"$RB" scripts/post-makera.rb flatcam/step1-top-iso.nc T2

[[ -f flatcam/step2-top-pads.nc ]] && "$RB" scripts/post-laser-makera.rb flatcam/step2-top-pads.nc 70 "$LASER_X_OFFSET" "$LASER_Y_OFFSET" 900
[[ -f flatcam/step2-top-silk.nc ]] && "$RB" scripts/post-laser-makera.rb flatcam/step2-top-silk.nc 10 "$LASER_X_OFFSET" "$LASER_Y_OFFSET" 150
[[ -f flatcam/step3-top-pads.nc ]] && "$RB" scripts/post-makera.rb flatcam/step3-top-pads.nc T5 "$TOP_PAD_DEPTH_RULE"

"$RB" scripts/post-makera.rb flatcam/step4-top-align.nc T3
"$RB" scripts/post-makera.rb flatcam/step5-bot-iso.nc T2

[[ -f flatcam/step6-bot-pads.nc ]] && "$RB" scripts/post-laser-makera.rb flatcam/step6-bot-pads.nc 70 "$LASER_X_OFFSET" "$LASER_Y_OFFSET" 900
[[ -f flatcam/step6-bot-silk.nc ]] && "$RB" scripts/post-laser-makera.rb flatcam/step6-bot-silk.nc 10 "$LASER_X_OFFSET" "$LASER_Y_OFFSET" 150
[[ -f flatcam/step7-bot-pads.nc ]] && "$RB" scripts/post-makera.rb flatcam/step7-bot-pads.nc T5 "$BOTTOM_PAD_DEPTH_RULE"

CUTOUT_FILE=""
if [[ -f flatcam/step10-cutout.nc ]]; then
  CUTOUT_FILE="flatcam/step10-cutout.nc"
elif [[ -f flatcam/cutout.nc ]]; then
  CUTOUT_FILE="flatcam/cutout.nc"
fi

if [[ -f flatcam/step8-small-holes.nc && -f flatcam/step9-big-holes.nc && -n "$CUTOUT_FILE" ]]; then
  "$RB" scripts/combine.rb cut/step8-final.nc flatcam/step8-small-holes.nc:T6 flatcam/step9-big-holes.nc:T1 "$CUTOUT_FILE":T1
fi

