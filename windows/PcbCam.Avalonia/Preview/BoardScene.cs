using Avalonia;
using Avalonia.Media;
using PcbCam.Core.Pcb;

namespace PcbCam.Avalonia.Preview;

/// <summary>How a scene layer is drawn: most are flat sheets, two need dedicated 3D handling.</summary>
public enum SceneLayerRole
{
    Sheet,
    Substrate,
    Drills,
}

/// <summary>One entry of the board stack, already converted to Avalonia geometry in board millimetres.</summary>
public sealed class SceneLayer
{
    public required string Name { get; init; }

    public required string Detail { get; init; }

    public required SceneLayerRole Role { get; init; }

    /// <summary>Height of the sheet in millimetres before the explode spread is applied.</summary>
    public required double BaseZ { get; init; }

    /// <summary>Distance from the substrate in stack positions; negative values sit below the board.</summary>
    public required int StackIndex { get; init; }

    public required Color Color { get; init; }

    public double Opacity { get; init; } = 1;

    public bool VisibleByDefault { get; init; } = true;

    public Geometry? Fill { get; init; }

    /// <summary>The same sheet with the drilled holes filled back in, used when drills are hidden.</summary>
    public Geometry? FillIntact { get; init; }

    public IReadOnlyList<(double Width, Geometry Geometry)> Strokes { get; init; } =
        Array.Empty<(double, Geometry)>();

    public Geometry? FillFor(bool showDrills) => showDrills ? Fill : FillIntact ?? Fill;

    public bool IsVisible { get; set; } = true;

    public bool HasContent => Fill is not null || Strokes.Count > 0 || Role != SceneLayerRole.Sheet;
}

/// <summary>
/// The renderable form of a <see cref="BoardPreview"/>: a vertical stack of sheets around an extruded
/// substrate, plus the drilled holes that punch through all of them.
/// </summary>
public sealed class BoardScene
{
    public const double BoardThicknessMm = 1.6;
    public const double CopperHeightMm = 0.8;

    private BoardScene(BoardPreview board, List<SceneLayer> layers, IReadOnlyList<HoleShape> holes)
    {
        Board = board;
        Layers = layers;
        Holes = holes;
    }

    public BoardPreview Board { get; }

    public IReadOnlyList<SceneLayer> Layers { get; }

    public IReadOnlyList<HoleShape> Holes { get; }

    /// <summary>
    /// Vertical spacing between neighbouring layers at full explode. It is derived from the board size
    /// so a small board separates as clearly as a large one.
    /// </summary>
    public double ExplodeGapMm => Math.Max(5.0, Math.Max(Bounds.Width, Bounds.Height) * 0.24);

    /// <summary>
    /// Sideways slide per layer at full explode. Height alone leaves every layer hidden under the one
    /// above it, so exploding also fans the stack out like a hand of cards.
    /// </summary>
    public double ExplodeFanMm => Math.Max(8.0, Math.Max(Bounds.Width, Bounds.Height) * 0.42);

    /// <summary>The outer boundary in draw order, used for the extruded board edge.</summary>
    public IReadOnlyList<IReadOnlyList<Vec2>> OutlineRings { get; private set; } = Array.Empty<IReadOnlyList<Vec2>>();

    public Bounds2 Bounds => Board.Bounds;

    public sealed record HoleShape(Vec2 Center, double Diameter, IReadOnlyList<Vec2> Rim);

    private static class Palette
    {
        public static readonly Color Substrate = Color.FromRgb(0xC9, 0xA4, 0x6B);
        public static readonly Color SubstrateEdge = Color.FromRgb(0x9A, 0x77, 0x45);
        public static readonly Color Copper = Color.FromRgb(0xC4, 0x8B, 0x33);
        public static readonly Color SolderMask = Color.FromRgb(0x0D, 0x6E, 0x3F);
        public static readonly Color Silkscreen = Color.FromRgb(0xF4, 0xF7, 0xFA);
        public static readonly Color Paste = Color.FromRgb(0xC3, 0xCA, 0xD2);
        public static readonly Color Barrel = Color.FromRgb(0xB4, 0x82, 0x35);
        public static readonly Color HoleVoid = Color.FromRgb(0x1B, 0x20, 0x27);
        public static readonly Color Outline = Color.FromRgb(0x35, 0xC3, 0xE8);
        public static readonly Color Documentation = Color.FromRgb(0x8A, 0x95, 0xA6);
    }

    public static BoardScene Create(BoardPreview board)
    {
        var holes = CollectHoles(board);
        var drillCutouts = holes.Select(hole => new Contour(hole.Rim).Oriented(counterClockwise: false)).ToList();
        var layers = new List<SceneLayer>();

        void AddGerber(PcbLayerKind kind, string name, double baseZ, int stackIndex, Color color,
            double opacity = 1, bool visibleByDefault = true, bool subtractHoles = false)
        {
            var layer = board.Layer(kind);
            if (layer is null) return;
            var intact = BuildFill(layer.Fills);
            layers.Add(new SceneLayer
            {
                Name = name,
                Detail = Describe(layer),
                Role = SceneLayerRole.Sheet,
                BaseZ = baseZ,
                StackIndex = stackIndex,
                Color = color,
                Opacity = opacity,
                VisibleByDefault = visibleByDefault,
                IsVisible = visibleByDefault,
                Fill = subtractHoles ? Subtract(intact, drillCutouts) : intact,
                FillIntact = intact,
                Strokes = BuildStrokes(layer.Strokes),
            });
        }

        void AddSolderMask(PcbLayerKind kind, string name, double baseZ, int stackIndex)
        {
            var layer = board.Layer(kind);
            if (layer is null) return;

            // The Gerber holds the openings, so the visible mask is the board minus those shapes.
            var sheet = board.Outline.Count > 0 && layer.Fills.Count > 0
                ? BuildFill(board.Outline.Concat(layer.Fills.Select(fill => fill.Oriented(counterClockwise: false))))
                : BuildFill(layer.Fills);

            layers.Add(new SceneLayer
            {
                Name = name,
                Detail = $"{layer.Fills.Count + layer.Strokes.Count} openings",
                Role = SceneLayerRole.Sheet,
                BaseZ = baseZ,
                StackIndex = stackIndex,
                Color = Palette.SolderMask,
                Opacity = 0.86,
                Fill = sheet,
                Strokes = BuildStrokes(layer.Strokes),
            });
        }

        AddGerber(PcbLayerKind.TopPaste, "Top paste", 0.92, 4, Palette.Paste, visibleByDefault: false);
        AddGerber(PcbLayerKind.TopSilkscreen, "Top silkscreen", 0.88, 3, Palette.Silkscreen);
        AddSolderMask(PcbLayerKind.TopSolderMask, "Top solder mask", 0.84, 2);
        AddGerber(PcbLayerKind.TopCopper, "Top copper", CopperHeightMm, 1, Palette.Copper, subtractHoles: true);

        layers.Add(new SceneLayer
        {
            Name = "Substrate",
            Detail = FormatSubstrate(board),
            Role = SceneLayerRole.Substrate,
            BaseZ = 0,
            StackIndex = 0,
            Color = Palette.Substrate,
            Fill = board.Outline.Count > 0 ? BuildFill(board.Outline.Concat(drillCutouts)) : null,
            FillIntact = board.Outline.Count > 0 ? BuildFill(board.Outline) : null,
        });

        AddGerber(PcbLayerKind.BottomCopper, "Bottom copper", -CopperHeightMm, -1, Palette.Copper, subtractHoles: true);
        AddSolderMask(PcbLayerKind.BottomSolderMask, "Bottom solder mask", -0.84, -2);
        AddGerber(PcbLayerKind.BottomSilkscreen, "Bottom silkscreen", -0.88, -3, Palette.Silkscreen);
        AddGerber(PcbLayerKind.BottomPaste, "Bottom paste", -0.92, -4, Palette.Paste, visibleByDefault: false);

        if (board.HoleCount > 0)
        {
            layers.Add(new SceneLayer
            {
                Name = "Drill holes",
                Detail = FormatDrills(board),
                Role = SceneLayerRole.Drills,
                BaseZ = 0,
                StackIndex = 0,
                Color = Palette.Barrel,
            });
        }

        AddGerber(PcbLayerKind.BoardOutline, "Board outline", 1.05, 5, Palette.Outline, visibleByDefault: false);
        AddGerber(PcbLayerKind.Mechanical, "Mechanical", 1.10, 6, Palette.Documentation, visibleByDefault: false);
        AddGerber(PcbLayerKind.DrillDrawing, "Drill drawing", 1.15, 7, Palette.Documentation, visibleByDefault: false);
        AddGerber(PcbLayerKind.Document, "Document", 1.20, 8, Palette.Documentation, visibleByDefault: false);

        var scene = new BoardScene(board, layers.Where(layer => layer.HasContent).ToList(), holes)
        {
            OutlineRings = board.Outline.Select(contour => contour.Points).ToList(),
        };
        return scene;
    }

    public static Color SubstrateEdgeColor => Palette.SubstrateEdge;

    public static Color BarrelColor => Palette.Barrel;

    public static Color HoleVoidColor => Palette.HoleVoid;

    private static IReadOnlyList<HoleShape> CollectHoles(BoardPreview board)
    {
        var holes = new List<HoleShape>();
        foreach (var drill in board.Drills)
        {
            foreach (var hit in drill.Holes)
                holes.Add(new HoleShape(hit.Position, hit.Diameter, Rim(hit.Position, hit.Diameter)));

            foreach (var slot in drill.Slots)
            {
                var center = new Vec2((slot.Start.X + slot.End.X) / 2, (slot.Start.Y + slot.End.Y) / 2);
                var span = (slot.End - slot.Start).Length;
                var angle = Math.Atan2(slot.End.Y - slot.Start.Y, slot.End.X - slot.Start.X) * 180 / Math.PI;
                var shape = Curves.Rotate(Curves.Obround(default, span + slot.Diameter, slot.Diameter), angle);
                holes.Add(new HoleShape(center, slot.Diameter,
                    shape.Points.Select(point => point + center).ToArray()));
            }
        }
        return holes;
    }

    private static IReadOnlyList<Vec2> Rim(Vec2 center, double diameter) =>
        Curves.Circle(center, diameter).Points;

    private static string Describe(GerberLayer layer)
    {
        var parts = new List<string>();
        if (layer.Fills.Count > 0) parts.Add($"{layer.Fills.Count} shapes");
        if (layer.Strokes.Count > 0) parts.Add($"{layer.Strokes.Count} traces");
        return parts.Count == 0 ? "empty" : string.Join(" · ", parts);
    }

    private static string FormatSubstrate(BoardPreview board)
    {
        var bounds = board.Bounds;
        var size = bounds.IsEmpty ? "unknown size" : $"{bounds.Width:0.0} × {bounds.Height:0.0} mm";
        var cutouts = board.Outline.Count > 1 ? $" · {board.Outline.Count - 1} cutouts" : string.Empty;
        return $"{size}{cutouts}";
    }

    private static string FormatDrills(BoardPreview board)
    {
        var sizes = board.Drills
            .SelectMany(drill => drill.ToolDiameters)
            .Distinct()
            .OrderBy(diameter => diameter)
            .ToList();
        var sizeText = sizes.Count == 0
            ? string.Empty
            : $" · {string.Join(", ", sizes.Select(diameter => $"{diameter:0.##}"))} mm";
        return $"{board.HoleCount} holes{sizeText}";
    }

    private static Geometry? BuildFill(IEnumerable<Contour> contours)
    {
        var geometry = new StreamGeometry();
        var any = false;
        using (var context = geometry.Open())
        {
            context.SetFillRule(FillRule.NonZero);
            foreach (var contour in contours)
            {
                if (contour.Points.Count < 3) continue;
                context.BeginFigure(ToPoint(contour.Points[0]), isFilled: true);
                for (var i = 1; i < contour.Points.Count; i++) context.LineTo(ToPoint(contour.Points[i]));
                context.EndFigure(true);
                any = true;
            }
        }
        return any ? geometry : null;
    }

    private static IReadOnlyList<(double Width, Geometry Geometry)> BuildStrokes(IReadOnlyList<Stroke> strokes)
    {
        if (strokes.Count == 0) return Array.Empty<(double, Geometry)>();

        var result = new List<(double, Geometry)>();
        // One geometry per brush size keeps the whole layer down to a handful of draw calls.
        foreach (var group in strokes.GroupBy(stroke => Math.Round(stroke.Width, 4)))
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                foreach (var stroke in group)
                {
                    if (stroke.Points.Count < 2) continue;
                    context.BeginFigure(ToPoint(stroke.Points[0]), isFilled: false);
                    for (var i = 1; i < stroke.Points.Count; i++) context.LineTo(ToPoint(stroke.Points[i]));
                    context.EndFigure(false);
                }
            }
            result.Add((Math.Max(group.Key, 0.01), geometry));
        }
        return result;
    }

    private static Geometry? Subtract(Geometry? source, IReadOnlyList<Contour> cutouts)
    {
        if (source is null || cutouts.Count == 0) return source;
        var holes = BuildFill(cutouts);
        if (holes is null) return source;
        try
        {
            // A boolean difference is used instead of winding tricks because copper pours arrive
            // with whichever orientation the exporter chose.
            return new CombinedGeometry(GeometryCombineMode.Exclude, source, holes);
        }
        catch
        {
            return source;
        }
    }

    private static Point ToPoint(Vec2 value) => new(value.X, value.Y);
}
