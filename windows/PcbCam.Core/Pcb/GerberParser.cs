using System.Globalization;

namespace PcbCam.Core.Pcb;

/// <summary>One parsed Gerber file, flattened to millimetre outlines and round-brush strokes.</summary>
public sealed class GerberLayer
{
    public GerberLayer(string fileName, List<Contour> fills, List<Stroke> strokes, List<string> warnings)
    {
        FileName = fileName;
        Fills = fills;
        Strokes = strokes;
        Warnings = warnings;
        Bounds = Measure(fills, strokes);
    }

    public string FileName { get; }

    public IReadOnlyList<Contour> Fills { get; }

    public IReadOnlyList<Stroke> Strokes { get; }

    public IReadOnlyList<string> Warnings { get; }

    public Bounds2 Bounds { get; }

    public bool IsEmpty => Fills.Count == 0 && Strokes.Count == 0;

    private static Bounds2 Measure(List<Contour> fills, List<Stroke> strokes)
    {
        var bounds = Bounds2.Empty;
        foreach (var contour in fills)
            foreach (var point in contour.Points)
                bounds = bounds.Include(point);
        foreach (var stroke in strokes)
        {
            var strokeBounds = Bounds2.Empty;
            foreach (var point in stroke.Points) strokeBounds = strokeBounds.Include(point);
            bounds = bounds.Union(strokeBounds.Inflate(stroke.Width / 2));
        }
        return bounds;
    }
}

/// <summary>
/// A reader for the RS-274X subset that PCB houses and EasyEDA Pro actually emit: <c>%FS%</c>/<c>%MO%</c>,
/// circle/rectangle/obround/polygon apertures, aperture macros, linear and circular interpolation,
/// <c>G36</c> regions and dark/clear polarity. Anything outside that subset is recorded as a warning
/// rather than throwing, so an unusual export still previews.
/// </summary>
public static class GerberParser
{
    public static GerberLayer Parse(string fileName, string text)
    {
        var reader = new Reader(fileName);
        reader.Run(text);
        return reader.Build();
    }

    private sealed class Aperture
    {
        public IReadOnlyList<Contour> Shape { get; init; } = Array.Empty<Contour>();

        public double BrushWidth { get; init; }
    }

    private sealed class Reader
    {
        private readonly string _fileName;
        private readonly List<Contour> _fills = new();
        private readonly List<Stroke> _strokes = new();
        private readonly List<string> _warnings = new();
        private readonly Dictionary<int, Aperture> _apertures = new();
        private readonly Dictionary<string, ApertureMacro> _macros = new(StringComparer.Ordinal);

        private int _integerDigits = 4;
        private int _decimalDigits = 6;
        private bool _trailingZerosOmitted;
        private bool _incremental;
        private double _unitScale = 1.0;
        private bool _clearPolarity;

        private Vec2 _position;
        private int _interpolation = 1;
        private bool _multiQuadrant = true;
        private Aperture? _aperture;
        private bool _regionMode;
        private List<Vec2>? _contour;
        private List<Vec2>? _path;
        private bool _finished;

        public Reader(string fileName) => _fileName = fileName;

        public GerberLayer Build()
        {
            FlushPath();
            FlushContour();
            return new GerberLayer(_fileName, _fills, _strokes, _warnings);
        }

        public void Run(string text)
        {
            var index = 0;
            while (index < text.Length && !_finished)
            {
                var current = text[index];
                if (char.IsWhiteSpace(current))
                {
                    index++;
                    continue;
                }

                if (current == '%')
                {
                    var end = text.IndexOf('%', index + 1);
                    if (end < 0) end = text.Length;
                    HandleExtended(text[(index + 1)..end]);
                    index = end + 1;
                    continue;
                }

                var blockEnd = text.IndexOf('*', index);
                if (blockEnd < 0) blockEnd = text.Length;
                HandleBlock(text[index..blockEnd]);
                index = blockEnd + 1;
            }
        }

        private void HandleExtended(string content)
        {
            var statements = content
                .Split('*', StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Trim())
                .Where(part => part.Length > 0)
                .ToList();
            if (statements.Count == 0) return;

            var head = statements[0];
            if (head.Length < 2) return;

            switch (head[..2])
            {
                case "FS": ReadFormat(head); break;
                case "MO": _unitScale = head.Contains("IN", StringComparison.Ordinal) ? 25.4 : 1.0; break;
                case "AD": ReadApertureDefinition(head); break;
                case "AM": ReadMacro(head, statements.Skip(1)); break;
                case "LP": _clearPolarity = head.Length > 2 && char.ToUpperInvariant(head[2]) == 'C'; break;
                case "AS" or "IP" or "IR" or "MI" or "OF" or "SF" or "IN" or "LN":
                case "TF" or "TA" or "TO" or "TD":
                    break;
                case "LM" or "LR" or "LS":
                    Warn($"aperture transform {head[..2]} is ignored in the preview");
                    break;
                case "SR":
                    Warn("step-and-repeat blocks are drawn once in the preview");
                    break;
            }
        }

        private void ReadFormat(string head)
        {
            _trailingZerosOmitted = head.Contains('T', StringComparison.Ordinal)
                && !head.Contains('L', StringComparison.Ordinal);
            _incremental = head.Contains('I', StringComparison.Ordinal)
                && !head.Contains('A', StringComparison.Ordinal);

            var x = head.IndexOf('X');
            if (x >= 0 && x + 2 < head.Length
                && char.IsDigit(head[x + 1]) && char.IsDigit(head[x + 2]))
            {
                _integerDigits = head[x + 1] - '0';
                _decimalDigits = head[x + 2] - '0';
            }
        }

        private void ReadMacro(string head, IEnumerable<string> body)
        {
            var name = head[2..].Trim();
            if (name.Length == 0) return;
            _macros[name] = new ApertureMacro(name, body);
        }

        private void ReadApertureDefinition(string head)
        {
            var index = 2;
            if (index >= head.Length || char.ToUpperInvariant(head[index]) != 'D') return;
            index++;

            var digitStart = index;
            while (index < head.Length && char.IsDigit(head[index])) index++;
            if (digitStart == index) return;
            var code = int.Parse(head.AsSpan(digitStart, index - digitStart), CultureInfo.InvariantCulture);

            var comma = head.IndexOf(',', index);
            var template = (comma < 0 ? head[index..] : head[index..comma]).Trim();
            var parameters = comma < 0
                ? Array.Empty<double>()
                : head[(comma + 1)..]
                    .Split('X', StringSplitOptions.RemoveEmptyEntries)
                    .Select(part => double.TryParse(part.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0)
                    .ToArray();

            var aperture = BuildAperture(template, parameters);
            if (aperture is null)
            {
                Warn($"aperture template '{template}' is not supported");
                return;
            }
            _apertures[code] = aperture;
        }

        private Aperture? BuildAperture(string template, IReadOnlyList<double> parameters)
        {
            double Parameter(int index) => index < parameters.Count ? parameters[index] * _unitScale : 0;

            var shapes = new List<Contour>();
            double brush;

            switch (template)
            {
                case "C":
                {
                    var diameter = Parameter(0);
                    shapes.Add(Curves.Circle(default, diameter));
                    AddHole(shapes, Parameter(1));
                    brush = diameter;
                    break;
                }
                case "R":
                {
                    double width = Parameter(0), height = Parameter(1);
                    shapes.Add(Curves.Rectangle(default, width, height));
                    AddHole(shapes, Parameter(2));
                    brush = Math.Min(width, height);
                    break;
                }
                case "O":
                {
                    double width = Parameter(0), height = Parameter(1);
                    shapes.Add(Curves.Obround(default, width, height));
                    AddHole(shapes, Parameter(2));
                    brush = Math.Min(width, height);
                    break;
                }
                case "P":
                {
                    var diameter = Parameter(0);
                    // Vertex count and rotation are plain numbers, so they must not be unit-scaled.
                    var vertices = (int)Math.Round(parameters.Count > 1 ? parameters[1] : 3);
                    var rotation = parameters.Count > 2 ? parameters[2] : 0;
                    shapes.Add(Curves.RegularPolygon(default, diameter, vertices, rotation));
                    AddHole(shapes, Parameter(3));
                    brush = diameter;
                    break;
                }
                default:
                {
                    if (!_macros.TryGetValue(template, out var macro)) return null;
                    // Macro parameters are already expressed in the file's unit, so scale the result instead.
                    var built = macro.Build(parameters);
                    foreach (var contour in built)
                        shapes.Add(Math.Abs(_unitScale - 1) < 1e-12
                            ? contour
                            : new Contour(contour.Points.Select(point => point * _unitScale).ToArray()));
                    brush = MacroBrushWidth(shapes);
                    break;
                }
            }

            return new Aperture { Shape = shapes, BrushWidth = brush };
        }

        private static void AddHole(List<Contour> shapes, double diameter)
        {
            if (diameter > 0) shapes.Add(Curves.Circle(default, diameter).Oriented(counterClockwise: false));
        }

        private static double MacroBrushWidth(IReadOnlyList<Contour> shapes)
        {
            var bounds = Bounds2.Empty;
            foreach (var contour in shapes)
                foreach (var point in contour.Points)
                    bounds = bounds.Include(point);
            return bounds.IsEmpty ? 0 : Math.Min(bounds.Width, bounds.Height);
        }

        private void HandleBlock(string block)
        {
            if (block.Length == 0) return;

            int? operation = null;
            double? x = null, y = null, i = null, j = null;
            var position = 0;

            while (position < block.Length)
            {
                var letter = block[position];
                if (!char.IsLetter(letter))
                {
                    position++;
                    continue;
                }
                position++;

                var start = position;
                while (position < block.Length && (char.IsDigit(block[position])
                    || block[position] == '-' || block[position] == '+' || block[position] == '.'))
                    position++;
                var value = block[start..position];

                switch (char.ToUpperInvariant(letter))
                {
                    case 'G':
                        if (!int.TryParse(value, CultureInfo.InvariantCulture, out var code)) break;
                        if (code == 4) return; // G04 comment: the rest of the block is free text.
                        ApplyGCode(code);
                        break;
                    case 'D':
                        if (!int.TryParse(value, CultureInfo.InvariantCulture, out var dCode)) break;
                        if (dCode >= 10) SelectAperture(dCode);
                        else operation = dCode;
                        break;
                    case 'M':
                        if (int.TryParse(value, CultureInfo.InvariantCulture, out var mCode) && mCode is 0 or 2)
                            _finished = true;
                        break;
                    case 'X': x = ReadCoordinate(value); break;
                    case 'Y': y = ReadCoordinate(value); break;
                    case 'I': i = ReadCoordinate(value); break;
                    case 'J': j = ReadCoordinate(value); break;
                }
            }

            if (operation is null) return;

            var target = _incremental
                ? new Vec2(_position.X + (x ?? 0), _position.Y + (y ?? 0))
                : new Vec2(x ?? _position.X, y ?? _position.Y);
            Operate(operation.Value, target, i, j);
        }

        private void ApplyGCode(int code)
        {
            switch (code)
            {
                case 1: case 2: case 3: _interpolation = code; break;
                case 36: FlushPath(); _regionMode = true; _contour = null; break;
                case 37: FlushContour(); _regionMode = false; break;
                case 74: _multiQuadrant = false; break;
                case 75: _multiQuadrant = true; break;
                case 70: _unitScale = 25.4; break;
                case 71: _unitScale = 1.0; break;
            }
        }

        private void SelectAperture(int code)
        {
            FlushPath();
            if (_apertures.TryGetValue(code, out var aperture)) _aperture = aperture;
            else Warn($"aperture D{code} was used before it was defined");
        }

        private double ReadCoordinate(string raw)
        {
            if (raw.Length == 0) return 0;
            if (raw.Contains('.', StringComparison.Ordinal))
                return double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture) * _unitScale;

            var negative = raw[0] == '-';
            var digits = raw.TrimStart('+', '-');
            if (digits.Length == 0) return 0;
            if (_trailingZerosOmitted) digits = digits.PadRight(_integerDigits + _decimalDigits, '0');

            var value = double.Parse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture)
                / Math.Pow(10, _decimalDigits) * _unitScale;
            return negative ? -value : value;
        }

        private void Operate(int operation, Vec2 target, double? i, double? j)
        {
            switch (operation)
            {
                case 1:
                    if (_regionMode) AppendTo(_contour ??= new List<Vec2> { _position }, target, i, j);
                    else AppendTo(_path ??= new List<Vec2> { _position }, target, i, j);
                    break;
                case 2:
                    if (_regionMode)
                    {
                        FlushContour();
                        _contour = new List<Vec2> { target };
                    }
                    else
                    {
                        FlushPath();
                    }
                    break;
                case 3:
                    FlushPath();
                    Flash(target);
                    break;
            }
            _position = target;
        }

        private void AppendTo(List<Vec2> points, Vec2 target, double? i, double? j)
        {
            if (_interpolation == 1)
            {
                points.Add(target);
                return;
            }

            var counterClockwise = _interpolation == 3;
            var center = ResolveArcCenter(target, i ?? 0, j ?? 0, counterClockwise);
            var radius = ((_position - center).Length + (target - center).Length) / 2;
            if (radius <= 1e-9)
            {
                points.Add(target);
                return;
            }

            var startAngle = Math.Atan2(_position.Y - center.Y, _position.X - center.X);
            var endAngle = Math.Atan2(target.Y - center.Y, target.X - center.X);
            var sweep = endAngle - startAngle;

            if (_multiQuadrant && (target - _position).Length < 1e-9)
            {
                sweep = counterClockwise ? Math.Tau : -Math.Tau;
            }
            else if (counterClockwise)
            {
                while (sweep <= 1e-12) sweep += Math.Tau;
            }
            else
            {
                while (sweep >= -1e-12) sweep -= Math.Tau;
            }

            Curves.AppendArc(points, center, radius, startAngle, sweep);
            points[^1] = target;
        }

        private Vec2 ResolveArcCenter(Vec2 target, double i, double j, bool counterClockwise)
        {
            if (_multiQuadrant) return new Vec2(_position.X + i, _position.Y + j);

            // Single-quadrant arcs give unsigned offsets: pick the centre whose sweep stays within a quadrant.
            var best = new Vec2(_position.X + i, _position.Y + j);
            var bestError = double.PositiveInfinity;
            foreach (var signX in new[] { 1, -1 })
            {
                foreach (var signY in new[] { 1, -1 })
                {
                    var candidate = new Vec2(_position.X + (i * signX), _position.Y + (j * signY));
                    var startRadius = (_position - candidate).Length;
                    var endRadius = (target - candidate).Length;
                    var sweep = Math.Atan2(target.Y - candidate.Y, target.X - candidate.X)
                        - Math.Atan2(_position.Y - candidate.Y, _position.X - candidate.X);
                    if (counterClockwise) { while (sweep < -1e-12) sweep += Math.Tau; }
                    else { while (sweep > 1e-12) sweep -= Math.Tau; }

                    if (Math.Abs(sweep) > (Math.PI / 2) + 1e-6) continue;
                    var error = Math.Abs(startRadius - endRadius);
                    if (error < bestError)
                    {
                        bestError = error;
                        best = candidate;
                    }
                }
            }
            return best;
        }

        private void Flash(Vec2 target)
        {
            if (_aperture is null)
            {
                Warn("a flash was skipped because no aperture was selected");
                return;
            }
            foreach (var shape in _aperture.Shape)
            {
                var moved = Curves.Translate(shape, target);
                // A clear flash has to cut, so force it opposite to the solid winding the fill rule expects.
                _fills.Add(_clearPolarity ? moved.Oriented(counterClockwise: false) : moved);
            }
        }

        private void FlushPath()
        {
            var path = _path;
            _path = null;
            if (path is null || path.Count < 1) return;

            var width = _aperture?.BrushWidth ?? 0;
            if (width <= 0) width = 0.01;
            if (_clearPolarity)
            {
                Warn("a clear-polarity draw was skipped in the preview");
                return;
            }
            if (path.Count == 1) path.Add(path[0]);
            _strokes.Add(new Stroke(path, width));
        }

        private void FlushContour()
        {
            var contour = _contour;
            _contour = null;
            if (contour is null || contour.Count < 3) return;

            if ((contour[^1] - contour[0]).Length < 1e-9) contour.RemoveAt(contour.Count - 1);
            if (contour.Count < 3) return;

            var built = new Contour(contour);
            // Dark regions keep the winding the exporter chose so its cut-in holes still read as holes.
            _fills.Add(_clearPolarity ? built.Oriented(counterClockwise: false) : built);
        }

        private void Warn(string message)
        {
            if (_warnings.Count < 12 && !_warnings.Contains(message)) _warnings.Add(message);
        }
    }
}
