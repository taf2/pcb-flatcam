# pcb-cam

Headless PCB CAM experiments for the EasyEDA -> FlatCAM-style -> NC workflow.

## Windows app

The native Windows wizard in `windows/PcbCam.Windows` provides drag-and-drop
Gerber ZIP input, project-folder selection, prerequisite validation, live build
progress, cancellation, and a shortcut to the finished output. It runs this
same proven Ruby/Python pipeline invisibly, so its FlatCAM and Carvera
outputs match the command-line workflow.

### 3D Gerber preview

Selecting or dropping a Gerber ZIP shows an interactive 3D preview of the board
before anything is built. The app parses the Gerber and Excellon files itself,
so the preview appears immediately and does not need Ruby, the Python venv, or
the FlatCAM checkout.

The view renders the real stack: FR4 substrate extruded to 1.6 mm with a lit
edge, copper, solder mask drawn as the sheet its openings are cut from,
silkscreen, paste, and plated drill barrels you can see through. Drag to orbit,
scroll to zoom, right-drag to pan, double-click to reset. **Top** and **Bottom**
jump to a straight-on view of either side.

The **Layers** panel lists every layer found in the export with its shape and
trace counts, and each one can be toggled. Documentation layers (paste, board
outline, mechanical, drill drawing, document) are parsed and listed but start
hidden. The **Explode** slider fans the stack apart so each layer can be
inspected on its own, with labels naming them.

Passing a ZIP path on the command line opens the app straight into its preview:

```powershell
PcbCam.exe C:\Users\you\Downloads\Gerber_switch-board.zip
```

The preview is read-only. It is there to confirm the export is the board you
expect — right outline, right drill pattern, right side up — before committing
to a build.

Build it from PowerShell with the .NET 6 SDK:

```powershell
.\windows\build.ps1
```

Create a ready-to-run Windows folder under `artifacts/PcbCam`:

```powershell
.\windows\build.ps1 -Publish
```

Run `PcbCam.exe` from that folder. The app locates the repository by walking up
from its executable. If the published folder is moved elsewhere, set
`PCB_CAM_ROOT` to the repository root. The current manufacturing backend still
requires Windows Ruby, the repository `.venv`, FlatCAM source, and Windows
PowerShell; the app checks the local prerequisites before starting and shows
actionable errors without opening a terminal. The project-specific Ruby starter
and PCB template are bundled in `tools/project_starter`, so they are included
in a normal checkout.

### First-time setup on another machine

After cloning this repository, create its Python environment and install the
dependencies:

```powershell
python -m venv .venv
.venv\Scripts\python.exe -m pip install -r requirements.txt
```

Install Windows Ruby and ensure `ruby.exe` is on `PATH`. Also place a FlatCAM
Beta source checkout at `%USERPROFILE%\flatcam` (or
`C:\cygwin64\home\taf2\flatcam` when using the Cygwin layout). No separate
`Desktop\project` checkout is required. `PCB_CAM_LEGACY_NEW_PROJECT` remains
available only as an override for a custom starter.

### Optional Carvera upload

On the project page, enable **Upload generated NC files to my Carvera** to add
the final transfer step. It defaults to the Carvera at `192.168.1.27` and puts
the files in `/sd/PCB-CAM/<project-name>`. The workflow creates that work folder
and uploads every `.nc` file from the generated `cut` directory. It does not
select a file, configure tools, or start the machine; use the Makera Controller
to inspect the uploaded files and begin the job when the physical setup is
ready. Files with the same name in the selected Carvera work folder are
replaced.

The same behavior is available from the shell:

```powershell
ruby scripts/new-project.rb --carvera-upload --carvera-host 192.168.1.27 --carvera-folder PCB-CAM/switch-board C:\Users\you\Desktop\switch-board C:\Users\you\Downloads\Gerber_switch-board.zip
```

`--carvera-port` overrides the Controller TCP port (it defaults to `2222`). For
repeatable shell use, the equivalent environment variables are
`PCB_CAM_CARVERA_UPLOAD=1`, `PCB_CAM_CARVERA_HOST`, `PCB_CAM_CARVERA_PORT`, and
`PCB_CAM_CARVERA_FOLDER`.

To transfer an already-built project again without rerunning the CAM workflow:

```powershell
.venv\Scripts\python.exe -m pcb_cam carvera-upload C:\Users\you\Desktop\switch-board --host 192.168.1.27 --remote-folder PCB-CAM/switch-board
```

Add `--dry-run` to validate the local NC files and see their destination paths
without connecting to the machine.

The first milestone is a project starter that uses the existing PCB template
flow, then uses FlatCAM Beta source parsers directly to write FlatCAM's
compressed JSON `.FlatPrj` format without launching the FlatCAM GUI.

```bash
ruby scripts/new-project.rb ~/Desktop/light/switch-board ~/Downloads/Gerber_light-night_switchboard_2026-06-12.zip
```

The command takes exactly two normal arguments:

1. The project directory to create or refresh.
2. The EasyEDA Gerber zip download.

For a new directory it runs the bundled `tools/project_starter` PCB template
with GUI FlatCAM project creation disabled, then writes:

```text
Project_<gerber-zip-name>_start.FlatPrj
```

For an existing project directory it reruns that project's `prepare.rb` with the
zip, then rewrites the starter FlatCAM project. The project also includes the
first CNC preparation object, `Gerber_TopLayer.GTL_iso_combined`, generated by
`pcb_cam/isolation.py` with these isolation-routing settings:

- Tool diameter: `0.2155`
- Tool type: `V`
- Passes: `1`
- Overlap: `10%`
- Milling type: climb
- Isolation type: full
- Combine: enabled

It then adds two Seed-method paint geometries, both with 20% overlap and
Connect/Contour enabled:

- `Gerber_TopSilkscreenLayer.GTO_mt_paint`: `0.1`, tool type `C1`
- `Gerber_TopSolderMaskLayer.GTS_mt_paint`: `0.2268`, tool type `V`

The same recipes are applied to the bottom-side Gerbers:

- `Gerber_BottomLayer.GBL_iso_combined`: `0.2155`, tool type `V`
- `Gerber_BottomSilkscreenLayer.GBO_mt_paint`: `0.1`, tool type `C1`
- `Gerber_BottomSolderMaskLayer.GBS_mt_paint`: `0.2268`, tool type `V`

The 2-Sided Tool preparation is represented by an `Alignment Drills` Excellon
object. It uses `Gerber_BoardOutlineLayer.GKO` as the bounding-box reference, a
2 mm drill, physical axis X, and four symmetric holes placed 5 mm outside the
outline corners. Two points are calculated below the board and the other two
are their mirrors across the outline's horizontal centerline.

The build checks the **gap from each hole's edge to the nearest material
edge**. For the 2 mm drill it subtracts a 1 mm radius from the center's
distance to the stock outline. The 5 mm offset from the PCB corners above
controls placement and is separate from this check.

| Material edge clearance | Build result |
| --- | --- |
| Any part outside the stock, or less than 2 mm inside | Stop before writing new CNC files |
| At least 2 mm and less than 5 mm | Continue with a clamp warning |
| 5 mm or more | Continue without a clamp warning |

The build log lists the stock bounds, step 4 coordinates and minimum gap for
each hole. PCB CAM checks both the mirrored Excellon positions and the
four-decimal coordinates used for drilling. It never adjusts the holes.
The material edge comes from the centerline of the single
`gerber/ready/Copper_Stock_*.GKO` outline. The build stops if it cannot
establish that closed boundary in the same absolute millimetre coordinates
as the prepared board. Check the stock and board placement before retrying.

A cyan, non-machining horizontal geometry named `PCB Flip Axis X (Alignment)`
runs through the center of the alignment-hole pattern. It shows the physical
X-axis plane used to flip the PCB and makes the hole symmetry easy to verify in
FlatCAM. The FlatCAM 2-Sided Tool alignment and mirror settings are both axis X.
The legacy prep argument remains `mirror-axis y` because that script names the
coordinate it reflects: reflecting Y coordinates is the same physical X-axis
flip. Bottom Gerbers, bottom drills, alignment holes, and the flip guide
therefore all use the transform `(x, y) -> (x, 2 * center_y - y)`.
Operationally, after step 4, flip the stock so its top and bottom edges exchange
places; do not flip it left-to-right.

`Drill_PTH_Through.DRL` is also split into ascending drill groups. Source tool
diameters are merged only when the full group span is within 0.1 mm; each group
diameter is the mean rounded to 0.001 mm. The generated `Drill1.DRL`,
`Drill2.DRL`, and so on are written to `gerber/ready` and included as distinct
Excellon objects in the FlatCAM project. The original source file is preserved.

Raw CNC files are written to `flatcam` and included as CNCJob objects named
`step1`, `step2`, and so on. Steps 1-4 are the top isolation, top silkscreen,
top solder-mask clearing, and alignment drills. After the physical X-axis flip,
steps 5-7 repeat the three geometry operations for the prepared/mirrored bottom
layers. Dynamic `DrillN.DRL` jobs begin at step 8.

The generated `scripts/gen.all.ps1` keeps the existing post-processing pattern
and is what the high-level workflow runs on Windows. A matching `gen.all.sh` is
still written for command-line compatibility, but Cygwin is no longer required.
Steps 3 and 4 are combined into `cut/step3-4.nc`. The final `cut/step8-final.nc`
always starts with step 7's bottom-pad clearing and ends with the board cutout.
Between those fixed endpoints, dynamic drill groups are ordered by their
Carvera tool slot; consecutive jobs using a shared tool use one tool change.
The final managed block has one explicit `DRILLn_TOOL` mapping per dynamic drill
group. The first three groups default to `Drill1=T6` (approximately 0.95 mm),
`Drill2=T1` (1.1 mm), and `Drill3=T4` (3.0 mm). The high-level Ruby command
runs `gen.all.ps1` automatically after generating the FlatCAM project, so it
produces the machine-ready files in `cut` as part of the same workflow. Saved
mappings and environment overrides are preserved. A fourth or later group
defaults to `UNMAPPED`, and the build stops until its physical Carvera slot is
assigned.

CNC depth conventions follow the completed `light-proj2` workflow: isolation
uses -0.100 mm, silkscreen/laser source jobs use -0.050 mm, solder-mask
spring-bit jobs use 0.000 mm, alignment drills use -5.800 mm, and board drills
use -1.850 mm with 0.700 mm pecks.

The final geometry is `Gerber_BoardOutlineLayer.GKO_cutout`, made with a 1.1 mm
C1 cutter at -1.8 mm, 0.6 mm depth per pass, 0.1 mm margin, and 2 mm Thin gaps
at the top and bottom. The thin support regions stop at -1.0 mm. Its dynamic
step is always last in `cut/step8-final.nc` and uses `CUTOUT_TOOL`. When a
1.1 mm dynamic drill group exists, the cutout automatically reuses that group's
Carvera mapping (currently `DRILL2_TOOL`).

To keep FlatCAM startup and inspection fast, generated projects open with only
the board outline, copper-stock outline, alignment drills, and cyan flip-axis
geometry visible. All source layers, generated machining geometries, split
drills, and CNCJob objects remain in the project but start with plotting
disabled; enable individual objects in FlatCAM when they need inspection or
tweaking.

The lower-level FlatCAM project writer is still available for debugging:

```bash
ruby scripts/new-project.rb flatprj ~/Desktop/light/power-board
```
