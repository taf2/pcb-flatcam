# FlatCAM Checklist

Use `gerber/ready/` files only.

## Import

1. Open `Gerber_TopLayer.GTL`.
2. Open `Gerber_TopSolderMaskLayer.GTS`.
3. Open `Gerber_TopSilkscreenLayer.GTO`.
4. Open mirrored `Gerber_BottomLayer.GBL`.
5. Open mirrored `Gerber_BottomSolderMaskLayer.GBS`.
6. Open `Drill_PTH_Through.DRL` and `Drill_PTH_Through_Via.DRL`.
7. Open `Gerber_BoardOutlineLayer.GKO`.

## Export Names

- `flatcam/step1-top-iso.nc`
- `flatcam/step2-top-pads.nc`
- `flatcam/step2-top-silk.nc`
- `flatcam/step3-top-pads.nc`
- `flatcam/step4-top-align.nc`
- `flatcam/step5-bot-iso.nc`
- `flatcam/step6-bot-pads.nc`
- `flatcam/step6-bot-silk.nc`
- `flatcam/step7-bot-pads.nc`
- `flatcam/step8-small-holes.nc`
- `flatcam/step9-big-holes.nc`
- `flatcam/step10-cutout.nc`

## Isolation Tool Settings

Use these when creating the top and bottom copper isolation jobs.

- Source objects:
  - Top: `gerber/ready/Gerber_TopLayer.GTL`
  - Bottom: mirrored `gerber/ready/Gerber_BottomLayer.GBL`
- Tool: `T2`, 0.1 mm / 60 degree V-bit.
- FlatCAM tool diameter: `0.2155 mm`.
- Tool type: `V`.
- Tool order: `No`.
- Passes: `1`.
- Overlap: `20%`.
- Milling type: `Climb`.
- Isolation type: `Full`.
- Common parameters: `Combine` checked.
- Cut depth: about `-0.1 mm`.
- Export names:
  - Top isolation: `flatcam/step1-top-iso.nc`
  - Bottom isolation: `flatcam/step5-bot-iso.nc`
- Carvera probing: use scan margins and a `5 x 5` height map for top isolation, then make a fresh height map after flipping for bottom isolation.

After exporting from FlatCAM, post-process with:

```sh
ruby scripts/post-makera.rb flatcam/step1-top-iso.nc T2
ruby scripts/post-makera.rb flatcam/step5-bot-iso.nc T2
```

## Paint Tool Settings

Use these for solder mask pad clearing and laser silkscreen geometry.

- Solder mask pad clearing:
  - Source objects: top/bottom solder mask Gerbers.
  - Tool: `T5`.
  - FlatCAM paint tool diameter: `0.2268 mm`.
  - Tool type: `V`.
  - Tool order: `Reverse`.
  - Overlap: `20%`.
  - Offset: `0`.
  - Method: `Seed`.
  - `Connect` and `Contour` checked.
- Laser silkscreen:
  - Source objects: top/bottom silkscreen Gerbers.
  - FlatCAM paint tool diameter: `0.1 mm`.
  - Tool type: `C1`.
  - Tool order: `Reverse`.
  - Overlap: `20%`.
  - Offset: `0`.
  - Method: `Lines`.
- Carvera laser output should use `M321` to enter laser mode, `M03` to enable the laser/spindle gate, `M325 S10` or similar to set power, `M325 S0` to turn power off, and `M322` to exit laser mode.
- Historical video-era laser post settings were `003 -0.5 0.3`; the current script defaults are more explicit and split pad clearing from silkscreen.

## Alignment, Drill, And Cutout Settings

- Alignment peg holes:
  - Tool: `T3`, `2.0 mm`.
  - Old video cut depth: `-6.0 mm` for deep peg support through spoilboard material.
  - Run as the last top-side operation before flipping the board.
- Through drills:
  - Small holes/vias: `T6`, about `0.5 mm`.
  - Big holes: `T1`.
  - Old video drill cut depth: `-1.8 mm`, multi-depth `0.7 mm`.
- Cutout:
  - Source object: board outline Gerber.
  - Tool: `T1`.
  - Old video settings: tool diameter `0.8 mm`, cut depth `-1.8 mm`, multi-depth `0.6 mm`, margin `0.1 mm`, `4` thin bridge gaps, gap size `4.0 mm`.

## Notes

- Keep top and bottom jobs in the same origin after using `prepare-position`.
- Mirror axis defaults to `Y`, matching the old flip-on-pegs workflow.
- Use new height maps after flipping the board.
- Keep solder mask clearing shallow. The old process used roughly `0.01` to `0.013 mm`.

