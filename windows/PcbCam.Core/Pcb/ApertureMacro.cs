using System.Globalization;

namespace PcbCam.Core.Pcb;

/// <summary>
/// An <c>%AM%</c> aperture macro: a parameterised list of primitives that a later <c>%AD%</c> instantiates.
/// EasyEDA emits these for rounded-rectangle pads and for the icon glyphs on its drill-drawing layer,
/// so circle (1), outline (4), vector line (20), centre line (21) and polygon (5) all need to work.
/// </summary>
public sealed class ApertureMacro
{
    private readonly List<string> _body;

    public ApertureMacro(string name, IEnumerable<string> body)
    {
        Name = name;
        _body = body.ToList();
    }

    public string Name { get; }

    public IReadOnlyList<Contour> Build(IReadOnlyList<double> arguments)
    {
        // $1..$n come from the %AD% call; primitives may also assign further variables as they go.
        var variables = new Dictionary<int, double>();
        for (var i = 0; i < arguments.Count; i++) variables[i + 1] = arguments[i];

        var contours = new List<Contour>();
        foreach (var statement in _body)
        {
            var trimmed = statement.Trim();
            if (trimmed.Length == 0) continue;

            if (trimmed[0] == '$')
            {
                var split = trimmed.IndexOf('=');
                if (split <= 1) continue;
                if (int.TryParse(trimmed.AsSpan(1, split - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
                    variables[index] = MacroExpression.Evaluate(trimmed[(split + 1)..], variables);
                continue;
            }

            var fields = trimmed.Split(',');
            if (!int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)) continue;
            if (code == 0) continue; // Comment primitive.

            double Field(int index) => index < fields.Length
                ? MacroExpression.Evaluate(fields[index], variables)
                : 0;

            var contour = code switch
            {
                1 => BuildCircle(Field),
                4 => BuildOutline(fields, Field),
                5 => BuildPolygon(Field),
                20 => BuildVectorLine(Field),
                21 => BuildCenterLine(Field),
                _ => null, // Moiré (6) and thermal (7) are not emitted by the supported exporters.
            };
            if (contour is null) continue;

            // Exposure 0 clears: wind it against the solid primitives so the non-zero fill cuts it out.
            contours.Add(contour.Oriented(counterClockwise: Field(1) != 0));
        }
        return contours;
    }

    private static Contour BuildCircle(Func<int, double> field)
    {
        var circle = Curves.Circle(new Vec2(field(3), field(4)), field(2));
        return Curves.Rotate(circle, field(5));
    }

    private static Contour? BuildOutline(string[] fields, Func<int, double> field)
    {
        var vertices = (int)Math.Round(field(2));
        if (vertices < 3) return null;

        var points = new List<Vec2>(vertices);
        for (var i = 0; i <= vertices; i++)
        {
            var x = 3 + (i * 2);
            if (x + 1 >= fields.Length) break;
            points.Add(new Vec2(field(x), field(x + 1)));
        }
        if (points.Count < 3) return null;

        // The spec repeats the first vertex as the last one; drop it so the contour is not degenerate.
        if ((points[^1] - points[0]).Length < 1e-9) points.RemoveAt(points.Count - 1);
        var rotation = 3 + ((vertices + 1) * 2);
        return Curves.Rotate(new Contour(points), rotation < fields.Length ? field(rotation) : 0);
    }

    private static Contour BuildPolygon(Func<int, double> field) =>
        Curves.RegularPolygon(new Vec2(field(4), field(5)), field(3), (int)Math.Round(field(2)), field(6));

    private static Contour BuildVectorLine(Func<int, double> field)
    {
        var width = field(2);
        var start = new Vec2(field(3), field(4));
        var end = new Vec2(field(5), field(6));
        var direction = end - start;
        var length = direction.Length;
        if (length < 1e-12 || width <= 0) return Curves.Circle(start, Math.Max(width, 1e-6));

        var normal = new Vec2(-direction.Y / length * (width / 2), direction.X / length * (width / 2));
        var rectangle = new Contour(new[] { start + normal, end + normal, end - normal, start - normal });
        return Curves.Rotate(rectangle, field(7));
    }

    private static Contour BuildCenterLine(Func<int, double> field)
    {
        var rectangle = Curves.Rectangle(new Vec2(field(4), field(5)), field(2), field(3));
        return Curves.Rotate(rectangle, field(6));
    }
}

/// <summary>
/// Evaluates the arithmetic Gerber allows inside macro bodies: literals, <c>$n</c> variables,
/// <c>+ - x / </c> and parentheses. EasyEDA leans on it for terms like <c>0-$2</c>.
/// </summary>
internal static class MacroExpression
{
    public static double Evaluate(string text, IReadOnlyDictionary<int, double> variables)
    {
        var position = 0;
        var value = ParseSum(text, ref position, variables);
        return double.IsNaN(value) ? 0 : value;
    }

    private static double ParseSum(string text, ref int position, IReadOnlyDictionary<int, double> variables)
    {
        var value = ParseProduct(text, ref position, variables);
        while (position < text.Length)
        {
            var op = text[position];
            if (op != '+' && op != '-') break;
            position++;
            var right = ParseProduct(text, ref position, variables);
            value = op == '+' ? value + right : value - right;
        }
        return value;
    }

    private static double ParseProduct(string text, ref int position, IReadOnlyDictionary<int, double> variables)
    {
        var value = ParseTerm(text, ref position, variables);
        while (position < text.Length)
        {
            var op = text[position];
            if (op != 'x' && op != 'X' && op != '/') break;
            position++;
            var right = ParseTerm(text, ref position, variables);
            value = op == '/' ? (Math.Abs(right) < 1e-12 ? 0 : value / right) : value * right;
        }
        return value;
    }

    private static double ParseTerm(string text, ref int position, IReadOnlyDictionary<int, double> variables)
    {
        while (position < text.Length && char.IsWhiteSpace(text[position])) position++;
        if (position >= text.Length) return 0;

        var current = text[position];
        if (current == '-')
        {
            position++;
            return -ParseTerm(text, ref position, variables);
        }
        if (current == '+')
        {
            position++;
            return ParseTerm(text, ref position, variables);
        }
        if (current == '(')
        {
            position++;
            var inner = ParseSum(text, ref position, variables);
            if (position < text.Length && text[position] == ')') position++;
            return inner;
        }
        if (current == '$')
        {
            position++;
            var start = position;
            while (position < text.Length && char.IsDigit(text[position])) position++;
            if (start == position) return 0;
            var index = int.Parse(text.AsSpan(start, position - start), NumberStyles.Integer, CultureInfo.InvariantCulture);
            return variables.TryGetValue(index, out var value) ? value : 0;
        }

        var numberStart = position;
        while (position < text.Length && (char.IsDigit(text[position]) || text[position] == '.')) position++;
        if (numberStart == position)
        {
            position++; // Skip anything unexpected rather than looping forever.
            return 0;
        }
        return double.Parse(text.AsSpan(numberStart, position - numberStart), NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
