using System;
using System.Globalization;

#nullable disable
namespace Playkitu.Client
{
    // One bounded line per host-confirmed action. Shared with the offline viewer.
    // Coordinates are in the named area's stable coordinate system, in game units.
    public sealed class RecordingEvent
    {
        public const string Prefix = "[playkitu-event-v1] ";
        public const int MaximumEvents = 8192;
        public int Milliseconds { get; private set; }
        public string Category { get; private set; }
        public string Title { get; private set; }
        public string Area { get; private set; }
        public float X { get; private set; }
        public float Y { get; private set; }
        public float Z { get; private set; }
        public string Detail { get; private set; }
        // Matching +id and -id mark the endpoints of a span, e.g. an encounter.
        public string Span { get; private set; }
        public bool Highlight { get; private set; }

        static bool Valid(string value, int max, bool optional = false)
        {
            if (value == null || value.Length > max || (!optional && string.IsNullOrWhiteSpace(value))) return false;
            foreach (var c in value) if (char.IsControl(c) || c == '|' || c == '\u2028' || c == '\u2029') return false;
            return true;
        }
        static bool Position(float n) => Math.Abs(n) <= 10000000;
        static bool Coordinate(string value, out float n) => float.TryParse(value, NumberStyles.AllowLeadingSign |
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n) && Position(n);

        public static string Format(int ms, string category, string title, string area, float x, float y, float z,
            string detail = "", string span = "", bool highlight = false)
        {
            if (ms < 0 || ms > 86400000 || !Valid(category, 24) || !Valid(title, 100) || !Valid(area, 100)
                || !Valid(detail, 320, true) || !Valid(span, 32, true)
                || (span.Length != 0 && (span.Length < 2 || (span[0] != '+' && span[0] != '-')))
                || !Position(x) || !Position(y) || !Position(z)) return null;
            return Prefix + FormattableString.Invariant($"{ms}|{category}|{title}|{area}|{x:0.0}|{y:0.0}|{z:0.0}|{detail}|{span}|{(highlight ? 1 : 0)}");
        }

        public static RecordingEvent Parse(string line)
        {
            if (line == null || line.Length > 700 || !line.StartsWith(Prefix, StringComparison.Ordinal)) return null;
            var fields = line.Substring(Prefix.Length).Split('|');
            if (fields.Length != 10 || !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ms)
                || !Coordinate(fields[4], out var x) || !Coordinate(fields[5], out var y) || !Coordinate(fields[6], out var z)
                || Format(ms, fields[1], fields[2], fields[3], x, y, z, fields[7], fields[8], fields[9] == "1") != line)
                return null;
            return new RecordingEvent { Milliseconds = ms, Category = fields[1], Title = fields[2], Area = fields[3],
                X = x, Y = y, Z = z, Detail = fields[7], Span = fields[8], Highlight = fields[9] == "1" };
        }
    }
}
