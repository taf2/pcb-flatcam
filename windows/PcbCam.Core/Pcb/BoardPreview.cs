using System.IO.Compression;
using System.Text;

namespace PcbCam.Core.Pcb;

public enum PcbLayerKind
{
    TopPaste,
    TopSilkscreen,
    TopSolderMask,
    TopCopper,
    BottomCopper,
    BottomSolderMask,
    BottomSilkscreen,
    BottomPaste,
    BoardOutline,
    Mechanical,
    DrillDrawing,
    Document,
    Unknown,
}

public sealed record BoardGerber(PcbLayerKind Kind, GerberLayer Layer)
{
    public string FileName => Layer.FileName;
}

/// <summary>
/// Everything needed to draw a board: the classified Gerber layers, the drill files, and the board
/// outline recovered as closed contours. Built straight from an EasyEDA export ZIP so the preview
/// works before the FlatCAM/Ruby toolchain is involved.
/// </summary>
public sealed class BoardPreview
{
    private BoardPreview(
        string sourceName,
        List<BoardGerber> gerbers,
        List<DrillLayer> drills,
        IReadOnlyList<Contour> outline,
        List<string> warnings)
    {
        SourceName = sourceName;
        Gerbers = gerbers;
        Drills = drills;
        Outline = outline;
        Warnings = warnings;

        var bounds = Bounds2.Empty;
        foreach (var contour in outline)
            foreach (var point in contour.Points)
                bounds = bounds.Include(point);

        if (bounds.IsEmpty)
        {
            foreach (var gerber in gerbers)
            {
                // Documentation layers sit outside the board and would skew the framing.
                if (gerber.Kind is PcbLayerKind.Document or PcbLayerKind.DrillDrawing or PcbLayerKind.Unknown) continue;
                bounds = bounds.Union(gerber.Layer.Bounds);
            }
            foreach (var drill in drills) bounds = bounds.Union(drill.Bounds);
        }
        Bounds = bounds;
    }

    public string SourceName { get; }

    public IReadOnlyList<BoardGerber> Gerbers { get; }

    public IReadOnlyList<DrillLayer> Drills { get; }

    /// <summary>The board body: index 0 is the outer boundary (counter-clockwise), the rest are cutouts.</summary>
    public IReadOnlyList<Contour> Outline { get; }

    public Bounds2 Bounds { get; }

    public IReadOnlyList<string> Warnings { get; }

    public int HoleCount => Drills.Sum(drill => drill.Holes.Count + drill.Slots.Count);

    public GerberLayer? Layer(PcbLayerKind kind) =>
        Gerbers.FirstOrDefault(gerber => gerber.Kind == kind)?.Layer;

    public static BoardPreview LoadFromZip(string zipPath, CancellationToken cancellationToken = default)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var sources = new List<(string Name, string Text)>();
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Length == 0 || entry.FullName.EndsWith('/')) continue;

            var name = Path.GetFileName(entry.FullName);
            if (name.Length == 0 || !IsCandidate(name)) continue;

            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            sources.Add((name, reader.ReadToEnd()));
        }
        return Build(Path.GetFileName(zipPath), sources, cancellationToken);
    }

    private static BoardPreview Build(
        string sourceName, List<(string Name, string Text)> sources, CancellationToken cancellationToken)
    {
        var gerbers = new List<BoardGerber>();
        var drills = new List<DrillLayer>();
        var warnings = new List<string>();

        foreach (var (name, text) in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var extension = Path.GetExtension(name).ToLowerInvariant();

            if (IsDrillExtension(extension))
            {
                if (!ExcellonParser.LooksLikeExcellon(text)) continue;
                var drill = ExcellonParser.Parse(name, text);
                if (!drill.IsEmpty) drills.Add(drill);
                CollectWarnings(warnings, name, drill.Warnings);
                continue;
            }

            var kind = Classify(name, extension);
            if (kind == PcbLayerKind.Unknown && extension is not (".gbr" or ".ger")) continue;

            var layer = GerberParser.Parse(name, text);
            if (layer.IsEmpty) continue;
            gerbers.Add(new BoardGerber(kind, layer));
            CollectWarnings(warnings, name, layer.Warnings);
        }

        gerbers.Sort((left, right) => left.Kind.CompareTo(right.Kind));
        drills.Sort((left, right) => string.CompareOrdinal(left.FileName, right.FileName));

        var outlineLayer = gerbers.FirstOrDefault(gerber => gerber.Kind == PcbLayerKind.BoardOutline)?.Layer
            ?? gerbers.FirstOrDefault(gerber => gerber.Kind == PcbLayerKind.Mechanical)?.Layer;
        var outline = BoardOutline.Extract(outlineLayer);
        if (outline.Count == 0 && outlineLayer is not null)
            warnings.Add($"{outlineLayer.FileName}: the board outline is not a closed loop; using its extent instead");

        return new BoardPreview(sourceName, gerbers, drills, outline, warnings);
    }

    private static void CollectWarnings(List<string> warnings, string name, IReadOnlyList<string> messages)
    {
        foreach (var message in messages) warnings.Add($"{name}: {message}");
    }

    private static bool IsCandidate(string name)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (IsDrillExtension(extension)) return true;
        return extension is ".gtl" or ".gbl" or ".gto" or ".gbo" or ".gts" or ".gbs" or ".gtp" or ".gbp"
            or ".gko" or ".gml" or ".gm1" or ".gme" or ".gdd" or ".gdl" or ".gbr" or ".ger" or ".gpt" or ".gpb";
    }

    // .txt is included because some exporters name drill files that way; the content is checked before use.
    private static bool IsDrillExtension(string extension) =>
        extension is ".drl" or ".xln" or ".txt" or ".tap";

    private static PcbLayerKind Classify(string name, string extension) => extension switch
    {
        ".gtl" => PcbLayerKind.TopCopper,
        ".gbl" => PcbLayerKind.BottomCopper,
        ".gto" => PcbLayerKind.TopSilkscreen,
        ".gbo" => PcbLayerKind.BottomSilkscreen,
        ".gts" => PcbLayerKind.TopSolderMask,
        ".gbs" => PcbLayerKind.BottomSolderMask,
        ".gtp" or ".gpt" => PcbLayerKind.TopPaste,
        ".gbp" or ".gpb" => PcbLayerKind.BottomPaste,
        ".gko" or ".gml" or ".gm1" => PcbLayerKind.BoardOutline,
        ".gme" => PcbLayerKind.Mechanical,
        ".gdd" => PcbLayerKind.DrillDrawing,
        ".gdl" => PcbLayerKind.Document,
        _ => ClassifyByName(name),
    };

    private static PcbLayerKind ClassifyByName(string name)
    {
        var lower = name.ToLowerInvariant();
        var bottom = lower.Contains("bottom") || lower.Contains("_b_") || lower.Contains("-b_");
        if (lower.Contains("outline") || lower.Contains("boardoutline") || lower.Contains("edge"))
            return PcbLayerKind.BoardOutline;
        if (lower.Contains("silk"))
            return bottom ? PcbLayerKind.BottomSilkscreen : PcbLayerKind.TopSilkscreen;
        if (lower.Contains("mask") && !lower.Contains("paste"))
            return bottom ? PcbLayerKind.BottomSolderMask : PcbLayerKind.TopSolderMask;
        if (lower.Contains("paste"))
            return bottom ? PcbLayerKind.BottomPaste : PcbLayerKind.TopPaste;
        if (lower.Contains("copper") || lower.Contains("layer"))
            return bottom ? PcbLayerKind.BottomCopper : PcbLayerKind.TopCopper;
        return PcbLayerKind.Unknown;
    }
}

/// <summary>
/// Recovers the board body from an outline layer. Exporters draw the edge as a thin stroked path, so
/// the segments have to be chained end-to-end before they describe a fillable shape.
/// </summary>
public static class BoardOutline
{
    private const double JoinToleranceMm = 0.02;

    public static IReadOnlyList<Contour> Extract(GerberLayer? layer)
    {
        if (layer is null) return Array.Empty<Contour>();

        var loops = new List<Contour>();
        foreach (var fill in layer.Fills)
            if (Math.Abs(fill.SignedArea) > 1.0) loops.Add(fill);

        loops.AddRange(ChainStrokes(layer.Strokes));
        if (loops.Count == 0) return Array.Empty<Contour>();

        loops.Sort((left, right) => Math.Abs(right.SignedArea).CompareTo(Math.Abs(left.SignedArea)));
        var result = new List<Contour> { loops[0].Oriented(counterClockwise: true) };

        // Anything smaller nested inside the boundary is a routed cutout, so wind it the other way.
        for (var i = 1; i < loops.Count; i++)
        {
            if (Math.Abs(loops[i].SignedArea) < 0.5) continue;
            if (!Contains(result[0], loops[i].Points[0])) continue;
            result.Add(loops[i].Oriented(counterClockwise: false));
        }
        return result;
    }

    private static IEnumerable<Contour> ChainStrokes(IReadOnlyList<Stroke> strokes)
    {
        var open = strokes
            .Select(stroke => Simplify(stroke.Points))
            .Where(points => points.Count >= 2)
            .ToList();
        var used = new bool[open.Count];
        var loops = new List<Contour>();

        for (var i = 0; i < open.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            var chain = new List<Vec2>(open[i]);

            var extended = true;
            while (extended)
            {
                extended = false;
                if (Close(chain[0], chain[^1])) break;

                for (var j = 0; j < open.Count; j++)
                {
                    if (used[j]) continue;
                    var candidate = open[j];

                    if (Close(chain[^1], candidate[0])) chain.AddRange(candidate.Skip(1));
                    else if (Close(chain[^1], candidate[^1])) chain.AddRange(Enumerable.Reverse(candidate).Skip(1));
                    else if (Close(chain[0], candidate[^1])) chain.InsertRange(0, candidate.Take(candidate.Count - 1));
                    else if (Close(chain[0], candidate[0])) chain.InsertRange(0, Enumerable.Reverse(candidate).Take(candidate.Count - 1));
                    else continue;

                    used[j] = true;
                    extended = true;
                    break;
                }
            }

            if (chain.Count < 3 || !Close(chain[0], chain[^1])) continue;
            chain.RemoveAt(chain.Count - 1);
            if (chain.Count >= 3) loops.Add(new Contour(chain));
        }
        return loops;
    }

    private static bool Close(Vec2 left, Vec2 right) => (left - right).Length <= JoinToleranceMm;

    private static List<Vec2> Simplify(IReadOnlyList<Vec2> points)
    {
        var result = new List<Vec2>(points.Count);
        foreach (var point in points)
            if (result.Count == 0 || (result[^1] - point).Length > 1e-9) result.Add(point);
        return result;
    }

    private static bool Contains(Contour contour, Vec2 point)
    {
        var inside = false;
        var points = contour.Points;
        for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
        {
            if (points[i].Y > point.Y == points[j].Y > point.Y) continue;
            var crossing = ((points[j].X - points[i].X) * (point.Y - points[i].Y)
                / (points[j].Y - points[i].Y)) + points[i].X;
            if (point.X < crossing) inside = !inside;
        }
        return inside;
    }
}
