using System.Globalization;

namespace PcbCam.Core.Pcb;

public readonly record struct DrillHit(Vec2 Position, double Diameter);

public readonly record struct DrillSlot(Vec2 Start, Vec2 End, double Diameter);

/// <summary>One parsed Excellon drill file, in millimetres.</summary>
public sealed class DrillLayer
{
    public DrillLayer(string fileName, List<DrillHit> holes, List<DrillSlot> slots, List<string> warnings)
    {
        FileName = fileName;
        Holes = holes;
        Slots = slots;
        Warnings = warnings;

        var bounds = Bounds2.Empty;
        foreach (var hole in holes)
        {
            var radius = hole.Diameter / 2;
            bounds = bounds
                .Include(new Vec2(hole.Position.X - radius, hole.Position.Y - radius))
                .Include(new Vec2(hole.Position.X + radius, hole.Position.Y + radius));
        }
        foreach (var slot in slots)
        {
            var radius = slot.Diameter / 2;
            bounds = bounds
                .Include(new Vec2(Math.Min(slot.Start.X, slot.End.X) - radius, Math.Min(slot.Start.Y, slot.End.Y) - radius))
                .Include(new Vec2(Math.Max(slot.Start.X, slot.End.X) + radius, Math.Max(slot.Start.Y, slot.End.Y) + radius));
        }
        Bounds = bounds;

        ToolDiameters = holes.Select(hole => hole.Diameter)
            .Concat(slots.Select(slot => slot.Diameter))
            .Select(diameter => Math.Round(diameter, 3))
            .Distinct()
            .OrderBy(diameter => diameter)
            .ToList();
    }

    public string FileName { get; }

    public IReadOnlyList<DrillHit> Holes { get; }

    public IReadOnlyList<DrillSlot> Slots { get; }

    public IReadOnlyList<double> ToolDiameters { get; }

    public IReadOnlyList<string> Warnings { get; }

    public Bounds2 Bounds { get; }

    public bool IsEmpty => Holes.Count == 0 && Slots.Count == 0;
}

/// <summary>Reads the Excellon dialect EasyEDA Pro exports, including <c>G85</c> routed slots.</summary>
public static class ExcellonParser
{
    public static bool LooksLikeExcellon(string text)
    {
        var probe = text.Length > 4096 ? text[..4096] : text;
        return probe.Contains("M48", StringComparison.Ordinal)
            || probe.Contains("T01C", StringComparison.Ordinal)
            || probe.Contains(";TYPE=", StringComparison.Ordinal);
    }

    public static DrillLayer Parse(string fileName, string text)
    {
        var holes = new List<DrillHit>();
        var slots = new List<DrillSlot>();
        var warnings = new List<string>();
        var tools = new Dictionary<int, double>();

        var unitScale = 1.0;
        var integerDigits = 4;
        var decimalDigits = 4;
        var leadingZerosKept = true;
        var inHeader = false;
        double currentDiameter = 0;
        var position = new Vec2();

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim().TrimEnd('\r');
            if (line.Length == 0 || line[0] == ';') continue;

            if (line.StartsWith("M48", StringComparison.Ordinal)) { inHeader = true; continue; }
            if (line == "%") { inHeader = false; continue; }
            if (line.StartsWith("M95", StringComparison.Ordinal)) { inHeader = false; continue; }
            if (line.StartsWith("M30", StringComparison.Ordinal) || line.StartsWith("M00", StringComparison.Ordinal)) break;

            if (line.StartsWith("INCH", StringComparison.Ordinal))
            {
                unitScale = 25.4;
                ReadZeroMode(line, ref leadingZerosKept);
                ReadFormat(line, ref integerDigits, ref decimalDigits, 2, 4);
                continue;
            }
            if (line.StartsWith("METRIC", StringComparison.Ordinal))
            {
                unitScale = 1.0;
                ReadZeroMode(line, ref leadingZerosKept);
                ReadFormat(line, ref integerDigits, ref decimalDigits, 4, 3);
                continue;
            }
            if (line.StartsWith("M71", StringComparison.Ordinal)) { unitScale = 1.0; continue; }
            if (line.StartsWith("M72", StringComparison.Ordinal)) { unitScale = 25.4; continue; }

            if (line[0] == 'T')
            {
                var number = ReadInteger(line, 1, out var afterNumber);
                if (number is null) continue;

                var diameterIndex = line.IndexOf('C', afterNumber);
                if (inHeader || diameterIndex >= 0)
                {
                    if (diameterIndex >= 0
                        && TryReadDecimal(line, diameterIndex + 1, out var diameter, out _))
                    {
                        tools[number.Value] = diameter * unitScale;
                    }
                    if (inHeader) continue;
                }

                currentDiameter = tools.TryGetValue(number.Value, out var known) ? known : currentDiameter;
                if (currentDiameter <= 0 && !inHeader)
                    warnings.Add($"tool T{number.Value:00} has no diameter; using a nominal size");
                continue;
            }

            if (inHeader) continue;
            if (line[0] is 'G' or 'M' or 'F' or 'S' or 'R')
            {
                // Mode and speed lines carry no geometry unless a coordinate follows, e.g. "G00X1.0Y2.0".
                if (line.IndexOf('X') < 0 && line.IndexOf('Y') < 0) continue;
            }

            var slotSplit = line.IndexOf("G85", StringComparison.Ordinal);
            if (slotSplit >= 0)
            {
                var start = ReadPoint(line[..slotSplit], position, unitScale, integerDigits, decimalDigits, leadingZerosKept);
                var end = ReadPoint(line[(slotSplit + 3)..], start, unitScale, integerDigits, decimalDigits, leadingZerosKept);
                position = end;
                var diameter = currentDiameter > 0 ? currentDiameter : 0.3;
                // EasyEDA writes plain drills as zero-length G85 pairs, so only a real span is a slot.
                if ((end - start).Length < 0.01) holes.Add(new DrillHit(start, diameter));
                else slots.Add(new DrillSlot(start, end, diameter));
                continue;
            }

            if (line.IndexOf('X') < 0 && line.IndexOf('Y') < 0) continue;
            position = ReadPoint(line, position, unitScale, integerDigits, decimalDigits, leadingZerosKept);
            holes.Add(new DrillHit(position, currentDiameter > 0 ? currentDiameter : 0.3));
        }

        return new DrillLayer(fileName, holes, slots, warnings);
    }

    private static void ReadZeroMode(string line, ref bool leadingZerosKept)
    {
        if (line.Contains("LZ", StringComparison.Ordinal)) leadingZerosKept = true;
        else if (line.Contains("TZ", StringComparison.Ordinal)) leadingZerosKept = false;
    }

    private static void ReadFormat(string line, ref int integerDigits, ref int decimalDigits, int defaultInteger, int defaultDecimal)
    {
        integerDigits = defaultInteger;
        decimalDigits = defaultDecimal;

        // "METRIC,LZ,0000.00000" states the digit layout directly.
        foreach (var field in line.Split(','))
        {
            var dot = field.IndexOf('.');
            if (dot <= 0 || field.Length <= dot + 1) continue;
            if (!field.All(character => character is '0' or '.')) continue;
            integerDigits = dot;
            decimalDigits = field.Length - dot - 1;
            return;
        }
    }

    private static Vec2 ReadPoint(
        string text, Vec2 fallback, double unitScale, int integerDigits, int decimalDigits, bool leadingZerosKept)
    {
        var x = fallback.X;
        var y = fallback.Y;
        var xIndex = text.IndexOf('X');
        var yIndex = text.IndexOf('Y');
        if (xIndex >= 0 && TryReadCoordinate(text, xIndex + 1, unitScale, integerDigits, decimalDigits, leadingZerosKept, out var parsedX))
            x = parsedX;
        if (yIndex >= 0 && TryReadCoordinate(text, yIndex + 1, unitScale, integerDigits, decimalDigits, leadingZerosKept, out var parsedY))
            y = parsedY;
        return new Vec2(x, y);
    }

    private static bool TryReadCoordinate(
        string text, int start, double unitScale, int integerDigits, int decimalDigits, bool leadingZerosKept, out double value)
    {
        value = 0;
        if (!TryReadDecimal(text, start, out var parsed, out var raw)) return false;

        if (raw.Contains('.', StringComparison.Ordinal))
        {
            value = parsed * unitScale;
            return true;
        }

        var negative = raw.StartsWith('-');
        var digits = raw.TrimStart('+', '-');
        if (digits.Length == 0) return false;
        digits = leadingZerosKept
            ? digits.PadRight(integerDigits + decimalDigits, '0')
            : digits.PadLeft(integerDigits + decimalDigits, '0');

        value = double.Parse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture)
            / Math.Pow(10, decimalDigits) * unitScale;
        if (negative) value = -value;
        return true;
    }

    private static bool TryReadDecimal(string text, int start, out double value, out string raw)
    {
        var index = start;
        while (index < text.Length && (char.IsDigit(text[index])
            || text[index] == '.' || text[index] == '-' || text[index] == '+'))
            index++;

        raw = text[start..index];
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static int? ReadInteger(string text, int start, out int end)
    {
        end = start;
        while (end < text.Length && char.IsDigit(text[end])) end++;
        if (end == start) return null;
        return int.Parse(text.AsSpan(start, end - start), CultureInfo.InvariantCulture);
    }
}
