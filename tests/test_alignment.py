import io
import tempfile
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from unittest.mock import Mock

from shapely.geometry import LineString, Point, Polygon, box

from pcb_cam.alignment import (
    AlignmentError,
    alignment_points,
    stock_boundary,
    validate_alignment,
)
from pcb_cam.cnc_jobs import ALIGNMENT_FILENAME
from pcb_cam.flatcam_project import (
    BOARD_OUTLINE_FILE,
    GERBER_FILES,
    PTH_DRILL_FILE,
    build_objects,
    check_alignment_coordinates,
    default_flatcam_source,
    import_flatcam,
    parse_gerber,
)


class AlignmentTests(unittest.TestCase):
    def setUp(self):
        self.log = io.StringIO()
        self.capture = redirect_stdout(self.log)
        self.capture.__enter__()
        self.addCleanup(self.capture.__exit__, None, None, None)

    def check_left_edge(self, x, diameter=2):
        points = [Point(x, 20), Point(80, 20), Point(20, 50), Point(80, 50)]
        validate_alignment(points, diameter, box(0, 0, 100, 70))

    def test_center_or_footprint_outside(self):
        for x in (-2, 0.75):
            with self.subTest(x=x), self.assertRaisesRegex(AlignmentError, "outside material"):
                self.check_left_edge(x)

    def test_touching_or_below_two_blocks(self):
        for x in (1, 2.9999, 2.99999):
            with self.subTest(x=x), self.assertRaisesRegex(AlignmentError, "below minimum"):
                self.check_left_edge(x)

    def test_two_inclusive_to_five_exclusive_warns(self):
        for x in (3, 4.5, 5.9999):
            self.check_left_edge(x)
        self.assertEqual(self.log.getvalue().count("Alignment warning:"), 3)
        self.assertIn("Hole edge to material edge: 2 mm minimum, clamp warning below 5 mm",
                      self.log.getvalue())

    def test_five_and_above_pass_without_warning(self):
        for x in (6, 10):
            self.check_left_edge(x)
        self.assertNotIn("warning:", self.log.getvalue())

    def test_same_center_different_radius(self):
        self.check_left_edge(3.5, diameter=3)
        self.assertIn("Alignment warning:", self.log.getvalue())
        with self.assertRaisesRegex(AlignmentError, "1.5 mm"):
            self.check_left_edge(3.5, diameter=4)

    def test_mirrored_row_alone_fails_on_translated_stock(self):
        outline = Mock()
        outline.bounds.return_value = (3, 32, 76, 83)
        points = alignment_points(outline)
        expected = [(-2, 27), (81, 27), (-2, 88), (81, 88)]
        with self.assertRaisesRegex(AlignmentError, "Hole 3.*Hole 4"):
            validate_alignment(points, 2, box(-10, 20, 90, 90))
        self.assertEqual([(p.x, p.y) for p in points], expected)

    def test_nc_rounding_cannot_hide_a_violation(self):
        points = [Point(3.00004, 10), Point(20, 10), Point(10, 20), Point(20, 20)]
        with self.assertRaisesRegex(AlignmentError, "below minimum"):
            validate_alignment(points, 2, box(0.00003, 0, 30, 30))

    def test_material_must_have_one_valid_closed_metric_boundary(self):
        ring = box(0, 0, 100, 70).exterior
        for paths in (None, [], [ring, ring], [LineString([(1, 2), (3, 4)])],
                      [LineString([(0, 0), (4, 4), (4, 0), (0, 4), (0, 0)])]):
            with self.subTest(paths=paths), self.assertRaises(AlignmentError):
                stock_boundary({"units": "MM", "follow_geometry": paths})
        with self.assertRaises(AlignmentError):
            stock_boundary({"units": "IN", "follow_geometry": [ring]})

    def test_missing_or_ambiguous_stock_blocks_before_parsing(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp) / "gerber" / "ready"
            folder.mkdir(parents=True)
            with self.assertRaisesRegex(AlignmentError, "found 0"):
                build_objects(Path(tmp), None, None, None, {})
            for name in ("Copper_Stock_100x70.GKO", "Copper_Stock_90x60.GKO"):
                (folder / name).touch()
            with self.assertRaisesRegex(AlignmentError, "found 2"):
                build_objects(Path(tmp), None, None, None, {})

    def test_missing_or_unverified_coordinate_system_blocks(self):
        stock = Mock(units="MM")
        for header in ("%FSLAX45Y45*%", "%MOMM*%", "%FSLIX45Y45*%\n%MOMM*%",
                       "%FSLAX45Y45*%\n%MOMM*%\n%OFA-4.0B0*%"):
            stock.source_file = header
            with self.subTest(header=header), self.assertRaises(AlignmentError):
                check_alignment_coordinates("stock", stock)

    def test_missing_or_empty_material_cannot_pass(self):
        for material in (None, Polygon()):
            with self.assertRaisesRegex(AlignmentError, "material bounds"):
                validate_alignment([Point(10, 10)] * 4, 2, material)

    def test_concave_stock_uses_nearest_edge_inside_bounding_box(self):
        material = Polygon([(0, 0), (30, 0), (30, 15), (15, 15), (15, 30), (0, 30)])
        points = [Point(10, 10), Point(20, 10), Point(10, 20), Point(20, 20)]
        with self.assertRaisesRegex(AlignmentError, "Hole 4.*outside material"):
            validate_alignment(points, 2, material)

    def test_bad_outline_bounds_block(self):
        outline = Mock()
        for bounds in (None, (), (0, 0, 0, 0), (1, 2, float("inf"), 5), (0, float("nan"), 1, 2)):
            outline.bounds.return_value = bounds
            with self.assertRaises(AlignmentError):
                alignment_points(outline)


def rectangle(x, y, right, top):
    # Same coordinate format and aperture as prepare.rb's stock outline.
    return f"""%FSLAX45Y45*%
%MOMM*%
%ADD10C,0.2540*%
D10*
X{x}Y{y}D02*
G01*
X{right}Y{y}D01*
X{right}Y{top}D01*
X{x}Y{top}D01*
X{x}Y{y}D01*
%LPD*%
M02*
"""


@unittest.skipUnless((default_flatcam_source() / "camlib.py").exists(), "FlatCAM checkout required")
class FlatCAMAlignmentTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.flatcam = import_flatcam(default_flatcam_source())

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        ready = self.root / "gerber" / "ready"
        ready.mkdir(parents=True)
        # The name deliberately disagrees with the translated, 90 x 60 mm stock.
        self.stock = ready / "Copper_Stock_100x70.GKO"
        self.stock.write_text(rectangle(-1000000, 2000000, 8000000, 8000000))
        self.board = ready / BOARD_OUTLINE_FILE

    def test_step_four_uses_same_translated_and_mirrored_xy_as_report(self):
        _, Gerber, _, defaults = self.flatcam
        stock = parse_gerber(self.stock, Gerber, defaults)
        material = stock_boundary(stock.to_dict())
        self.assertAlmostEqual(material.bounds[0], -10)
        self.assertLess(stock.bounds()[0], -10.12)
        self.board.write_text(rectangle(200000, 3200000, 6500000, 7100000))
        ready = self.board.parent
        for name in GERBER_FILES:
            if name != BOARD_OUTLINE_FILE:
                (ready / name).write_text(rectangle(2000000, 4000000, 2200000, 4200000))
        (ready / PTH_DRILL_FILE).write_text(
            "M48\n;FILE_FORMAT=3:3\nMETRIC,TZ\nT01C1.100\n%\nT01\nX021000Y041000\nM30\n"
        )
        log = io.StringIO()
        with redirect_stdout(log):
            objects = build_objects(self.root, *self.flatcam)
        nc = (self.root / "flatcam" / ALIGNMENT_FILENAME).read_text()
        step = next(obj for obj in objects if obj["options"]["name"] == "step4")
        self.assertEqual(nc, step["gc_header"] + step["gcode"])
        self.assertIn("Clamp risk for holes 3, 4.", log.getvalue())
        xy_lines = [line for line in nc.splitlines() if line.startswith("G00 X")]
        self.assertEqual(len(xy_lines), 4)
        for index, line in enumerate(xy_lines, 1):
            x, y = line[5:].split(" Y")
            self.assertIn(f"Hole {index} at ({x}, {y})", log.getvalue())

    def test_invalid_mirrored_holes_stop_before_any_output(self):
        # The aperture's outer edge would incorrectly allow this 1.97 mm gap.
        self.board.write_text(rectangle(200000, 3200000, 6500000, 7190000))
        output = self.root / "flatcam" / ALIGNMENT_FILENAME
        output.parent.mkdir()
        output.write_text("untouched")
        with redirect_stdout(io.StringIO()), self.assertRaisesRegex(AlignmentError, "Hole 3.*below minimum"):
            build_objects(self.root, *self.flatcam)
        self.assertEqual(output.read_text(), "untouched")
        self.assertFalse((self.root / "cut").exists())
