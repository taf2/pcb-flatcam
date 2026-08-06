# Video Workflow Notes

These notes were mined from the local videos in `C:\Users\taf2\Videos\PCB_2_SIDE_TUTORIAL`.

Raw transcripts are in `docs/video-transcripts/`. Sampled frames are in `docs/video-frames/`, with the most useful screenshots in `docs/video-frames/keyframes/`.

## Video Set

- `Design Overview P1.mp4`: project intro and EasyEDA design context.
- `P2.mp4`, `P2.1.mp4`, `P2.5.mp4`: Gerber/drill import, folder layout, and two-sided setup.
- `P3.mp4`: FlatCAM two-sided PCB mirroring and alignment holes.
- `P4.mp4`: operation naming, post-processing command order, top isolation, and laser silkscreen paint settings.
- `P5.mp4`: solder mask pad clearing, alignment hole drilling, bottom-side operations, drills, cutout, and final combine.
- `P6.mp4`: Carvera run setup for top isolation.
- `P7.mp4`: Carvera pad-clearing Z-depth check.
- `P8.mp4`, `P9.mp4`: alignment step before flipping.
- `P10.mp4`: bottom-side isolation after flipping.
- `P11.mp4`: bottom-side pad clearing Z-depth check.

## Confirmed FlatCAM Settings

- Isolation uses FlatCAM `Isolation Tool`.
- Top isolation source is `Gerber_TopLayer.GTL`.
- Bottom isolation source is the mirrored bottom layer.
- Isolation tool diameter is `0.2155 mm`.
- Tool type is `V`.
- Passes is `1`.
- Overlap is `20%`.
- Milling type is `Climb`.
- Isolation type is `Full`.
- `Combine` is checked.

## Paint Tool Settings

- Solder mask pad clearing uses FlatCAM `Paint Tool` on the solder mask Gerber.
- Pad clearing tool diameter is `0.2268 mm`.
- Pad clearing overlap is `20%`.
- Pad clearing method should be `Seed`; the video explicitly says `Standard` leaves pad centers filled.
- Laser silkscreen paint uses tool diameter `0.1 mm`, overlap `20%`, and method `Lines`.
- Laser post-processing in the older video used power `003` and offsets `X -0.5`, `Y 0.3`.

## Carvera Run Notes

- For top isolation, confirm `T2`, then use scan margins, Z probe, and auto-level.
- The video says the probing may be excessive, but it was chosen because the traces are small and clean copper clearing matters.
- After flipping the board, run bottom isolation with scan and auto-probe again.
- Pad clearing does not need a fresh auto-level if the existing height map is still valid, but Z-depth must be checked.
- The video repeatedly calls out `0.013 mm` as the pad-clearing depth that worked best for that solder mask thickness.

## Alignment And Flip Notes

- The board is mirrored across the `Y` axis.
- Bottom Gerbers and drill files are mirrored so the board only needs to be flipped once.
- Alignment holes are drilled as the last top-side step before the flip.
- The old video uses four `2.0 mm` alignment peg holes and a `-6.0 mm` cut depth for deep peg support in the spoilboard stack.

## Drills And Cutout

- Vias/small holes are separated from larger holes so the Carvera can use `T6` first and then switch to `T1`.
- The old video shows drill cut depth `-1.8 mm` and multi-depth `0.7 mm`.
- The old video cutout settings show tool diameter `0.8 mm`, cut depth `-1.8 mm`, multi-depth `0.6 mm`, margin `0.1 mm`, four thin bridge gaps, and gap size `4.0 mm`.

## Historical Command Order

The video-era command note used older filenames, but the ordering is still useful:

```sh
/usr/bin/ruby scripts/post-makera.rb flatcam/step1-iso-top.nc T2
/usr/bin/ruby scripts/post-laser-makera.rb flatcam/step2-silk-top.nc 003 -0.5 0.3
/usr/bin/ruby scripts/post-makera.rb flatcam/step3-pads-top.nc T5 0.0000=0.0130
/usr/bin/ruby scripts/post-makera.rb flatcam/step4-align.nc T3
/usr/bin/ruby scripts/post-makera.rb flatcam/step5-iso-bot.nc T2
/usr/bin/ruby scripts/post-laser-makera.rb flatcam/step6-silk-bot.nc 003 -0.5 0.3
/usr/bin/ruby scripts/post-makera.rb flatcam/step7-pads-bot.nc T5 0.1366=0.0130
/usr/bin/ruby scripts/combine.rb cut/final.nc flatcam/step8-small-holes.nc:T6 flatcam/step9-bigholes.nc:T1 flatcam/cutout.nc:T1
```

The current project scripts normalize the names to `step1-top-iso.nc`, `step5-bot-iso.nc`, `step9-big-holes.nc`, and `step10-cutout.nc`.

