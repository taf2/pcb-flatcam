using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using PcbCam.Core.Pcb;

namespace PcbCam.Avalonia.Preview;

/// <summary>
/// An orbitable 3D view of a board stack.
/// <para>
/// The camera is orthographic, which is what makes this cheap: an orthographic projection maps every
/// horizontal plane through a plain affine transform, so each layer is drawn as ordinary vector
/// geometry under a pushed matrix instead of needing a GPU pipeline. Layers are parallel planes, so
/// painter's-algorithm ordering by height is exact.
/// </para>
/// </summary>
public sealed class PcbPreview : Control
{
    private const double MinElevationDegrees = 4;

    public static readonly StyledProperty<BoardScene?> SceneProperty =
        AvaloniaProperty.Register<PcbPreview, BoardScene?>(nameof(Scene));

    public static readonly StyledProperty<double> ExplodeProperty =
        AvaloniaProperty.Register<PcbPreview, double>(nameof(Explode));

    public static readonly StyledProperty<bool> ShowLabelsProperty =
        AvaloniaProperty.Register<PcbPreview, bool>(nameof(ShowLabels), defaultValue: true);

    private double _azimuth = -32;
    private double _elevation = 34;
    private double _zoom = 1;
    private Point _pan;
    private Point? _dragOrigin;
    private bool _panning;

    static PcbPreview()
    {
        AffectsRender<PcbPreview>(SceneProperty, ExplodeProperty, ShowLabelsProperty);
        SceneProperty.Changed.AddClassHandler<PcbPreview>((view, _) => view.ResetView());
    }

    public PcbPreview()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    public BoardScene? Scene
    {
        get => GetValue(SceneProperty);
        set => SetValue(SceneProperty, value);
    }

    /// <summary>0 keeps the stack assembled; 1 spreads the layers far enough apart to inspect each one.</summary>
    public double Explode
    {
        get => GetValue(ExplodeProperty);
        set => SetValue(ExplodeProperty, value);
    }

    public bool ShowLabels
    {
        get => GetValue(ShowLabelsProperty);
        set => SetValue(ShowLabelsProperty, value);
    }

    public void ResetView()
    {
        _azimuth = -32;
        _elevation = 34;
        _zoom = 1;
        _pan = default;
        InvalidateVisual();
    }

    public void ViewFromTop()
    {
        _azimuth = 0;
        _elevation = 89;
        _pan = default;
        InvalidateVisual();
    }

    public void ViewFromBottom()
    {
        _azimuth = 0;
        _elevation = -89;
        _pan = default;
        InvalidateVisual();
    }

    /// <summary>Refreshes after a caller mutates <see cref="SceneLayer.IsVisible"/>.</summary>
    public void RefreshLayers() => InvalidateVisual();

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var properties = e.GetCurrentPoint(this).Properties;
        _dragOrigin = e.GetPosition(this);
        _panning = properties.IsRightButtonPressed || properties.IsMiddleButtonPressed
            || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        e.Pointer.Capture(this);

        if (e.ClickCount == 2) ResetView();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragOrigin is not { } origin) return;

        var position = e.GetPosition(this);
        var deltaX = position.X - origin.X;
        var deltaY = position.Y - origin.Y;
        _dragOrigin = position;

        if (_panning)
        {
            _pan = new Point(_pan.X + deltaX, _pan.Y + deltaY);
        }
        else
        {
            _azimuth = Wrap(_azimuth - (deltaX * 0.45));
            _elevation = ClampElevation(_elevation + (deltaY * 0.35), deltaY);
        }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragOrigin = null;
        _panning = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _zoom = Math.Clamp(_zoom * Math.Exp(e.Delta.Y * 0.14), 0.25, 40);
        InvalidateVisual();
        e.Handled = true;
    }

    private static double Wrap(double degrees)
    {
        while (degrees > 180) degrees -= 360;
        while (degrees < -180) degrees += 360;
        return degrees;
    }

    /// <summary>Keeps the camera off the exact horizon, where every layer would collapse into one line.</summary>
    private static double ClampElevation(double value, double delta)
    {
        value = Math.Clamp(value, -89, 89);
        if (Math.Abs(value) >= MinElevationDegrees) return value;
        return delta > 0 ? MinElevationDegrees : -MinElevationDegrees;
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        context.FillRectangle(new SolidColorBrush(Color.FromRgb(0x10, 0x16, 0x1F)), new Rect(size));

        var scene = Scene;
        if (scene is null || scene.Bounds.IsEmpty)
        {
            DrawPlaceholder(context, size);
            return;
        }

        var camera = new Camera(_azimuth, _elevation, scene.Bounds.Center);
        var explode = Math.Clamp(Explode, 0, 1);
        var showDrills = scene.Layers
            .FirstOrDefault(layer => layer.Role == SceneLayerRole.Drills)?.IsVisible ?? false;

        var stack = scene.Layers
            .Where(layer => layer.IsVisible && layer.Role != SceneLayerRole.Drills)
            .Select(layer => Place(scene, layer, explode, camera))
            .ToList();

        // Labels get a reserved column so leader lines end in clear space instead of over the board.
        var labels = BuildLabels(stack, explode, size);
        var viewport = new Size(Math.Max(60, size.Width - labels.ColumnWidth), size.Height);

        camera.Scale = FitScale(scene, camera, stack, viewport) * _zoom;
        camera.Origin = new Point((viewport.Width / 2) + _pan.X, (size.Height / 2) + _pan.Y);

        // Parallel planes sort exactly by height; the sign of sin(elevation) says which end is nearest.
        var ascending = camera.SinElevation >= 0;
        stack.Sort((left, right) =>
        {
            var comparison = left.Z.CompareTo(right.Z);
            if (comparison == 0) comparison = left.Layer.StackIndex.CompareTo(right.Layer.StackIndex);
            return ascending ? comparison : -comparison;
        });

        foreach (var placement in stack)
        {
            if (placement.Layer.Role == SceneLayerRole.Substrate) DrawSubstrate(context, scene, placement.Layer, camera, showDrills);
            else DrawSheet(context, placement, camera, showDrills);
        }

        DrawLabels(context, scene, camera, labels, size);
    }

    /// <summary>Where a layer sits once the explode spread is applied: raised, and slid sideways.</summary>
    private readonly record struct Placement(SceneLayer Layer, double Z, Vec2 Offset);

    private static Placement Place(BoardScene scene, SceneLayer layer, double explode, Camera camera)
    {
        var z = layer.BaseZ
            + (Math.Sign(layer.StackIndex) * explode * Math.Abs(layer.StackIndex) * scene.ExplodeGapMm);

        // Fanning along the camera's right vector keeps the cascade horizontal on screen at any orbit
        // angle, and that vector already lies in the board plane so every layer stays flat.
        var slide = layer.StackIndex * explode * scene.ExplodeFanMm;
        return new Placement(layer, z, new Vec2(camera.RightX * slide, camera.RightY * slide));
    }

    private static void DrawPlaceholder(DrawingContext context, Size size)
    {
        var text = new FormattedText(
            "No board geometry to preview", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 14, new SolidColorBrush(Color.FromRgb(0x77, 0x84, 0x9C)));
        context.DrawText(text, new Point((size.Width - text.Width) / 2, (size.Height - text.Height) / 2));
    }

    private static double FitScale(BoardScene scene, Camera camera, IReadOnlyList<Placement> stack, Size size)
    {
        var bounds = scene.Bounds;
        var half = BoardScene.BoardThicknessMm / 2;
        var projected = Bounds2.Empty;

        void Include(Vec2 offset, double z)
        {
            foreach (var x in new[] { bounds.MinX + offset.X, bounds.MaxX + offset.X })
                foreach (var y in new[] { bounds.MinY + offset.Y, bounds.MaxY + offset.Y })
                    projected = projected.Include(camera.ProjectUnscaled(x, y, z));
        }

        Include(default, -half);
        Include(default, half);
        foreach (var placement in stack) Include(placement.Offset, placement.Z);

        if (projected.Width <= 0 || projected.Height <= 0) return 1;
        return Math.Min(size.Width / projected.Width, size.Height / projected.Height) * 0.88;
    }

    private static void DrawSheet(DrawingContext context, Placement placement, Camera camera, bool showDrills)
    {
        var layer = placement.Layer;
        using var _ = context.PushTransform(camera.PlaneMatrix(placement.Z, placement.Offset));
        var brush = new SolidColorBrush(layer.Color, layer.Opacity);

        var fill = layer.FillFor(showDrills);
        if (fill is not null) context.DrawGeometry(brush, null, fill);

        foreach (var (width, geometry) in layer.Strokes)
            context.DrawGeometry(null, new Pen(brush, width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geometry);
    }

    private static void DrawSubstrate(
        DrawingContext context, BoardScene scene, SceneLayer layer, Camera camera, bool showDrills)
    {
        var geometry = layer.FillFor(showDrills);
        if (geometry is null) return;

        var top = BoardScene.BoardThicknessMm / 2;
        var bottom = -top;
        var nearZ = camera.SinElevation >= 0 ? top : bottom;
        var farZ = camera.SinElevation >= 0 ? bottom : top;

        var faceBrush = new SolidColorBrush(layer.Color);
        var farBrush = new SolidColorBrush(Shade(layer.Color, 0.55));

        using (context.PushTransform(camera.PlaneMatrix(farZ)))
            context.DrawGeometry(farBrush, null, geometry);

        DrawEdge(context, scene, camera, top, bottom);
        if (showDrills) DrawBarrels(context, scene, camera, nearZ, farZ);

        using (context.PushTransform(camera.PlaneMatrix(nearZ)))
            context.DrawGeometry(faceBrush, null, geometry);
    }

    private static void DrawEdge(DrawingContext context, BoardScene scene, Camera camera, double top, double bottom)
    {
        // A vertical wall per outline segment, back-face culled and depth sorted, gives the board
        // a lit extruded edge without any of the machinery a real mesh renderer would need.
        var walls = new List<(double Depth, Point[] Quad, double Shade)>();
        foreach (var ring in scene.OutlineRings)
        {
            for (var i = 0; i < ring.Count; i++)
            {
                var start = ring[i];
                var end = ring[(i + 1) % ring.Count];
                var edge = end - start;
                var length = edge.Length;
                if (length < 1e-9) continue;

                var normalX = edge.Y / length;
                var normalY = -edge.X / length;
                var facing = (normalX * camera.NormalX) + (normalY * camera.NormalY);
                if (facing <= 0) continue;

                // Board edges are vertical, so only the horizontal part of the light vector contributes.
                var light = Math.Max(0, (normalX * camera.LightX) + (normalY * camera.LightY));
                walls.Add((
                    camera.Depth((start.X + end.X) / 2, (start.Y + end.Y) / 2, 0),
                    new[]
                    {
                        camera.Project(start.X, start.Y, bottom),
                        camera.Project(end.X, end.Y, bottom),
                        camera.Project(end.X, end.Y, top),
                        camera.Project(start.X, start.Y, top),
                    },
                    0.45 + (0.55 * light)));
            }
        }

        walls.Sort((left, right) => left.Depth.CompareTo(right.Depth));
        foreach (var (_, quad, shade) in walls)
            context.DrawGeometry(new SolidColorBrush(Shade(BoardScene.SubstrateEdgeColor, shade)), null,
                new PolylineGeometry(quad, true));
    }

    private static void DrawBarrels(DrawingContext context, BoardScene scene, Camera camera, double nearZ, double farZ)
    {
        var barrelBrush = new SolidColorBrush(BoardScene.BarrelColor);
        var voidBrush = new SolidColorBrush(BoardScene.HoleVoidColor);

        foreach (var hole in scene.Holes)
        {
            var near = new Point[hole.Rim.Count];
            var far = new Point[hole.Rim.Count];
            for (var i = 0; i < hole.Rim.Count; i++)
            {
                near[i] = camera.Project(hole.Rim[i].X, hole.Rim[i].Y, nearZ);
                far[i] = camera.Project(hole.Rim[i].X, hole.Rim[i].Y, farZ);
            }

            // The rims are congruent convex outlines offset by the board thickness, so their convex
            // hull is exactly the silhouette of the plated barrel.
            var barrel = ConvexHull(near.Concat(far));
            if (barrel.Length >= 3) context.DrawGeometry(barrelBrush, null, new PolylineGeometry(barrel, true));
            context.DrawGeometry(voidBrush, null, new PolylineGeometry(far, true));
        }
    }

    private sealed record LabelColumn(
        IReadOnlyList<(Placement Placement, FormattedText Text)> Entries, double ColumnWidth, double Opacity);

    private LabelColumn BuildLabels(IReadOnlyList<Placement> stack, double explode, Size size)
    {
        var empty = new LabelColumn(Array.Empty<(Placement, FormattedText)>(), 0, 0);
        // Below a quarter explode the sheets are still nearly coincident and the labels would collide.
        var opacity = Math.Clamp((explode - 0.25) / 0.2, 0, 1);
        if (!ShowLabels || opacity <= 0) return empty;

        var brush = new SolidColorBrush(Color.FromRgb(0xD4, 0xDC, 0xE8));
        var entries = new List<(Placement, FormattedText)>();
        double widest = 0;
        foreach (var placement in stack)
        {
            var text = new FormattedText(
                placement.Layer.Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                Typeface.Default, 11.5, brush);
            widest = Math.Max(widest, text.Width);
            entries.Add((placement, text));
        }

        var columnWidth = widest + 42;
        return columnWidth > size.Width * 0.42 ? empty : new LabelColumn(entries, columnWidth, opacity);
    }

    private static void DrawLabels(
        DrawingContext context, BoardScene scene, Camera camera, LabelColumn labels, Size size)
    {
        if (labels.Entries.Count == 0) return;

        var linePen = new Pen(new SolidColorBrush(Color.FromRgb(0x46, 0x53, 0x67)), 1);
        var columnX = size.Width - labels.ColumnWidth + 12;

        using var _ = context.PushOpacity(labels.Opacity);
        foreach (var (placement, text) in labels.Entries)
        {
            var anchor = camera.Project(
                scene.Bounds.MaxX + placement.Offset.X,
                scene.Bounds.Center.Y + placement.Offset.Y,
                placement.Z);
            var target = new Point(columnX, anchor.Y);
            if (target.X > anchor.X) context.DrawLine(linePen, anchor, target);
            context.DrawText(text, new Point(columnX + 8, anchor.Y - (text.Height / 2)));
        }
    }

    private static Point[] ConvexHull(IEnumerable<Point> source)
    {
        var points = source.OrderBy(point => point.X).ThenBy(point => point.Y).ToArray();
        if (points.Length < 3) return points;

        static double Cross(Point origin, Point a, Point b) =>
            ((a.X - origin.X) * (b.Y - origin.Y)) - ((a.Y - origin.Y) * (b.X - origin.X));

        var hull = new List<Point>(points.Length + 1);
        foreach (var point in points)
        {
            while (hull.Count >= 2 && Cross(hull[^2], hull[^1], point) <= 0) hull.RemoveAt(hull.Count - 1);
            hull.Add(point);
        }

        var lowerCount = hull.Count + 1;
        for (var i = points.Length - 2; i >= 0; i--)
        {
            var point = points[i];
            while (hull.Count >= lowerCount && Cross(hull[^2], hull[^1], point) <= 0) hull.RemoveAt(hull.Count - 1);
            hull.Add(point);
        }

        hull.RemoveAt(hull.Count - 1);
        return hull.ToArray();
    }

    private static Color Shade(Color color, double factor)
    {
        static byte Apply(byte channel, double factor) => (byte)Math.Clamp(channel * factor, 0, 255);
        return Color.FromArgb(color.A, Apply(color.R, factor), Apply(color.G, factor), Apply(color.B, factor));
    }

    /// <summary>An orthographic camera: screen basis vectors plus the view normal used for sorting and shading.</summary>
    private sealed class Camera
    {
        private readonly double _rightX;
        private readonly double _rightY;
        private readonly double _upX;
        private readonly double _upY;
        private readonly double _upZ;
        private readonly Vec2 _center;

        public Camera(double azimuthDegrees, double elevationDegrees, Vec2 center)
        {
            var azimuth = azimuthDegrees * Math.PI / 180;
            var elevation = elevationDegrees * Math.PI / 180;
            _center = center;

            _rightX = Math.Cos(azimuth);
            _rightY = Math.Sin(azimuth);
            _upX = -Math.Sin(azimuth) * Math.Sin(elevation);
            _upY = Math.Cos(azimuth) * Math.Sin(elevation);
            _upZ = Math.Cos(elevation);

            NormalX = Math.Sin(azimuth) * Math.Cos(elevation);
            NormalY = -Math.Cos(azimuth) * Math.Cos(elevation);
            SinElevation = Math.Sin(elevation);

            // A key light fixed just above and left of the camera keeps the board edge readable at any angle.
            var lightX = (-0.45 * _rightX) + (0.55 * _upX) + (0.7 * NormalX);
            var lightY = (-0.45 * _rightY) + (0.55 * _upY) + (0.7 * NormalY);
            var lightZ = (0.55 * _upZ) + (0.7 * SinElevation);
            var length = Math.Sqrt((lightX * lightX) + (lightY * lightY) + (lightZ * lightZ));
            if (length < 1e-9) length = 1;
            LightX = lightX / length;
            LightY = lightY / length;
        }

        public double Scale { get; set; } = 1;

        public Point Origin { get; set; }

        public double NormalX { get; }

        public double NormalY { get; }

        public double SinElevation { get; }

        public double LightX { get; }

        public double LightY { get; }

        public Vec2 ProjectUnscaled(double x, double y, double z) => new(
            (_rightX * (x - _center.X)) + (_rightY * (y - _center.Y)),
            -((_upX * (x - _center.X)) + (_upY * (y - _center.Y)) + (_upZ * z)));

        public Point Project(double x, double y, double z)
        {
            var flat = ProjectUnscaled(x, y, z);
            return new Point(Origin.X + (Scale * flat.X), Origin.Y + (Scale * flat.Y));
        }

        public double Depth(double x, double y, double z) => (NormalX * x) + (NormalY * y) + (SinElevation * z);

        public double RightX => _rightX;

        public double RightY => _rightY;

        /// <summary>The affine map from board coordinates on the plane at <paramref name="z"/> to the screen.</summary>
        public Matrix PlaneMatrix(double z, Vec2 offset = default)
        {
            var shiftX = offset.X - _center.X;
            var shiftY = offset.Y - _center.Y;
            return new Matrix(
                Scale * _rightX,
                -Scale * _upX,
                Scale * _rightY,
                -Scale * _upY,
                Origin.X + (Scale * ((_rightX * shiftX) + (_rightY * shiftY))),
                Origin.Y - (Scale * ((_upX * shiftX) + (_upY * shiftY))) - (Scale * _upZ * z));
        }
    }
}
