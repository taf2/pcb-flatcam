namespace PcbCam.Core.Pcb;

/// <summary>A point or offset on a board plane, always in millimetres.</summary>
public readonly record struct Vec2(double X, double Y)
{
    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);

    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);

    public static Vec2 operator *(Vec2 a, double scale) => new(a.X * scale, a.Y * scale);

    public double Length => Math.Sqrt((X * X) + (Y * Y));
}

/// <summary>An axis-aligned extent in millimetres. <see cref="Empty"/> grows through <see cref="Include"/>.</summary>
public readonly record struct Bounds2(double MinX, double MinY, double MaxX, double MaxY)
{
    public static readonly Bounds2 Empty = new(
        double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);

    public bool IsEmpty => MaxX < MinX || MaxY < MinY;

    public double Width => IsEmpty ? 0 : MaxX - MinX;

    public double Height => IsEmpty ? 0 : MaxY - MinY;

    public Vec2 Center => IsEmpty ? default : new((MinX + MaxX) / 2, (MinY + MaxY) / 2);

    public Bounds2 Include(Vec2 point) => new(
        Math.Min(MinX, point.X), Math.Min(MinY, point.Y),
        Math.Max(MaxX, point.X), Math.Max(MaxY, point.Y));

    public Bounds2 Union(Bounds2 other)
    {
        if (other.IsEmpty) return this;
        if (IsEmpty) return other;
        return new(
            Math.Min(MinX, other.MinX), Math.Min(MinY, other.MinY),
            Math.Max(MaxX, other.MaxX), Math.Max(MaxY, other.MaxY));
    }

    public Bounds2 Inflate(double amount) => IsEmpty
        ? this
        : new(MinX - amount, MinY - amount, MaxX + amount, MaxY + amount);
}

/// <summary>
/// A closed outline. Winding matters: the renderer fills with the non-zero rule, so a contour wound
/// against its parent punches a hole (solder-mask openings, macro clear primitives, drilled pads).
/// </summary>
public sealed class Contour
{
    public Contour(IReadOnlyList<Vec2> points) => Points = points;

    public IReadOnlyList<Vec2> Points { get; }

    public double SignedArea
    {
        get
        {
            double sum = 0;
            for (int i = 0, j = Points.Count - 1; i < Points.Count; j = i++)
                sum += (Points[j].X * Points[i].Y) - (Points[i].X * Points[j].Y);
            return sum / 2;
        }
    }

    public Contour Reversed() => new(Points.Reverse().ToArray());

    /// <summary>Returns this contour wound counter-clockwise (solid) or clockwise (hole).</summary>
    public Contour Oriented(bool counterClockwise) =>
        (SignedArea < 0) == counterClockwise ? Reversed() : this;
}

/// <summary>An open path swept by a round brush: Gerber draws and Excellon slots both land here.</summary>
public sealed class Stroke
{
    public Stroke(IReadOnlyList<Vec2> points, double width)
    {
        Points = points;
        Width = width;
    }

    public IReadOnlyList<Vec2> Points { get; }

    public double Width { get; }
}

/// <summary>Flattens circles and arcs into polylines fine enough that the curve error stays invisible.</summary>
public static class Curves
{
    private const double ToleranceMm = 0.004;

    public static int SegmentsForSweep(double radius, double sweep)
    {
        if (radius <= ToleranceMm) return 4;
        var maxStep = 2 * Math.Acos(Math.Max(-1, 1 - (ToleranceMm / radius)));
        if (double.IsNaN(maxStep) || maxStep <= 0) return 8;
        return Math.Clamp((int)Math.Ceiling(Math.Abs(sweep) / maxStep), 2, 720);
    }

    public static void AppendArc(List<Vec2> into, Vec2 center, double radius, double startAngle, double sweep)
    {
        var steps = SegmentsForSweep(radius, sweep);
        for (var i = 1; i <= steps; i++)
        {
            var angle = startAngle + (sweep * i / steps);
            into.Add(new Vec2(center.X + (radius * Math.Cos(angle)), center.Y + (radius * Math.Sin(angle))));
        }
    }

    public static Contour Circle(Vec2 center, double diameter)
    {
        var radius = diameter / 2;
        var steps = SegmentsForSweep(radius, Math.Tau);
        var points = new List<Vec2>(steps);
        for (var i = 0; i < steps; i++)
        {
            var angle = Math.Tau * i / steps;
            points.Add(new Vec2(center.X + (radius * Math.Cos(angle)), center.Y + (radius * Math.Sin(angle))));
        }
        return new Contour(points);
    }

    public static Contour Rectangle(Vec2 center, double width, double height)
    {
        var halfWidth = width / 2;
        var halfHeight = height / 2;
        return new Contour(new[]
        {
            new Vec2(center.X - halfWidth, center.Y - halfHeight),
            new Vec2(center.X + halfWidth, center.Y - halfHeight),
            new Vec2(center.X + halfWidth, center.Y + halfHeight),
            new Vec2(center.X - halfWidth, center.Y + halfHeight),
        });
    }

    /// <summary>A rectangle capped by semicircles on its shorter axis.</summary>
    public static Contour Obround(Vec2 center, double width, double height)
    {
        if (Math.Abs(width - height) < 1e-9) return Circle(center, width);

        var points = new List<Vec2>();
        if (width > height)
        {
            var radius = height / 2;
            var offset = (width - height) / 2;
            var right = new Vec2(center.X + offset, center.Y);
            var left = new Vec2(center.X - offset, center.Y);
            points.Add(new Vec2(right.X, right.Y - radius));
            AppendArc(points, right, radius, -Math.PI / 2, Math.PI);
            points.Add(new Vec2(left.X, left.Y + radius));
            AppendArc(points, left, radius, Math.PI / 2, Math.PI);
        }
        else
        {
            var radius = width / 2;
            var offset = (height - width) / 2;
            var top = new Vec2(center.X, center.Y + offset);
            var bottom = new Vec2(center.X, center.Y - offset);
            points.Add(new Vec2(top.X + radius, top.Y));
            AppendArc(points, top, radius, 0, Math.PI);
            points.Add(new Vec2(bottom.X - radius, bottom.Y));
            AppendArc(points, bottom, radius, Math.PI, Math.PI);
        }
        return new Contour(points);
    }

    public static Contour RegularPolygon(Vec2 center, double diameter, int vertices, double rotationDegrees)
    {
        var radius = diameter / 2;
        var start = rotationDegrees * Math.PI / 180;
        var count = Math.Max(3, vertices);
        var points = new List<Vec2>(count);
        for (var i = 0; i < count; i++)
        {
            var angle = start + (Math.Tau * i / count);
            points.Add(new Vec2(center.X + (radius * Math.Cos(angle)), center.Y + (radius * Math.Sin(angle))));
        }
        return new Contour(points);
    }

    public static Contour Rotate(Contour contour, double degrees)
    {
        if (Math.Abs(degrees) < 1e-9) return contour;
        var radians = degrees * Math.PI / 180;
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        return new Contour(contour.Points
            .Select(p => new Vec2((p.X * cos) - (p.Y * sin), (p.X * sin) + (p.Y * cos)))
            .ToArray());
    }

    public static Contour Translate(Contour contour, Vec2 offset) =>
        new(contour.Points.Select(p => p + offset).ToArray());
}
