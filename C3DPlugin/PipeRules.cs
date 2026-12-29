#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace C3DPlugin
{
    // Conversion rules shared by import and export.
    // No Autodesk types here, so these can be tested without Civil 3D.

    public readonly record struct XY(double X, double Y)
    {
        public double DistanceTo(XY o) => Math.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y));
    }

    /// <summary>The route of a pipe between its two nodes.</summary>
    public static class PipeRoute
    {
        private const double StraightTolerance = 0.01; // drawing units

        /// <summary>
        /// Reads the bends from a VERTICES value ("x y|x y|..."), in order from the US node to the DS node.
        /// The end points and points that lie on a straight line are left out.
        /// </summary>
        public static List<XY> ReadBends(string vertices, XY us, XY ds)
        {
            var points = new List<XY>();
            foreach (var pair in (vertices ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                var xy = pair.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (xy.Length < 2 || !TryNumber(xy[0], out double x) || !TryNumber(xy[1], out double y))
                    return new List<XY>(); // unreadable, so treat the pipe as straight
                points.Add(new XY(x, y));
            }
            if (points.Count == 0) return points;

            if (points[0].DistanceTo(ds) + points[^1].DistanceTo(us) < points[0].DistanceTo(us) + points[^1].DistanceTo(ds))
                points.Reverse();
            if (points[0].DistanceTo(us) <= PipeMatcher.PositionTolerance) points.RemoveAt(0);
            if (points.Count > 0 && points[^1].DistanceTo(ds) <= PipeMatcher.PositionTolerance) points.RemoveAt(points.Count - 1);

            var bends = new List<XY>();
            for (int i = 0; i < points.Count; i++)
            {
                var before = bends.Count > 0 ? bends[^1] : us;
                var after = i + 1 < points.Count ? points[i + 1] : ds;
                if (DistanceToSegment(points[i], before, after) > StraightTolerance)
                    bends.Add(points[i]);
            }
            return bends;
        }

        public static string Write(IEnumerable<XY> points) =>
            string.Join("|", points.Select(p => $"{WsproCsvRecord.FmtCoord(p.X)} {WsproCsvRecord.FmtCoord(p.Y)}"));

        /// <summary>
        /// Points along a curved pipe, end points excluded, at most 10 degrees apart.
        /// Bulge is tan(angle / 4), positive when the curve runs anticlockwise.
        /// </summary>
        public static List<XY> CurvePoints(XY start, XY end, double bulge)
        {
            var points = new List<XY>();
            double chord = start.DistanceTo(end);
            if (Math.Abs(bulge) < 1e-6 || chord < 1e-9 || !double.IsFinite(bulge)) return points;

            double sweep = 4 * Math.Atan(bulge);
            // Signed distance from the middle of the chord to the centre, along its left normal.
            double offset = chord / 2 / Math.Tan(sweep / 2);
            double nx = -(end.Y - start.Y) / chord, ny = (end.X - start.X) / chord;
            double cx = (start.X + end.X) / 2 + nx * offset, cy = (start.Y + end.Y) / 2 + ny * offset;

            int parts = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 18) - 1e-9));
            double dx = start.X - cx, dy = start.Y - cy;
            for (int i = 1; i < parts; i++)
            {
                double a = sweep * i / parts;
                points.Add(new XY(cx + dx * Math.Cos(a) - dy * Math.Sin(a), cy + dx * Math.Sin(a) + dy * Math.Cos(a)));
            }
            return points;
        }

        public static double DistanceToPath(XY p, IReadOnlyList<XY> path) =>
            Enumerable.Range(0, Math.Max(0, path.Count - 1)).Select(i => DistanceToSegment(p, path[i], path[i + 1]))
                .DefaultIfEmpty(double.MaxValue).Min();

        private static double DistanceToSegment(XY p, XY a, XY b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, len2 = dx * dx + dy * dy;
            double t = len2 == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0, 1);
            return p.DistanceTo(new XY(a.X + t * dx, a.Y + t * dy));
        }

        private static bool TryNumber(string s, out double v) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);
    }

    /// <summary>
    /// A WS Pro pipe with bends is drawn as several straight pipes, tagged "1/3", "2/3", "3/3".
    /// </summary>
    public static class PipeSegments
    {
        public static string Tag(int index, int count) => count > 1 ? $"{index + 1}/{count}" : "";

        public static bool TryParse(string tag, out int index, out int count)
        {
            index = count = 0;
            var parts = (tag ?? "").Split('/');
            if (parts.Length != 2 || !int.TryParse(parts[0], out index) || !int.TryParse(parts[1], out count)) return false;
            index--;
            return count > 1 && index >= 0 && index < count;
        }

        /// <summary>
        /// Groups drawn pipes into WS Pro pipes. A set is joined only if every segment is present exactly
        /// once; if some were deleted or copied, each remaining one counts as a pipe of its own.
        /// </summary>
        public static List<int[]> Group(IReadOnlyList<(string Pipe, string Tag)> drawn)
        {
            var groups = new List<int[]>();
            var bySet = new Dictionary<string, List<(int Drawn, int Index)>>();
            var setOf = new string[drawn.Count];
            for (int i = 0; i < drawn.Count; i++)
            {
                if (!TryParse(drawn[i].Tag, out int index, out int count)) continue;
                setOf[i] = $"{drawn[i].Pipe}|{count}";
                if (!bySet.TryGetValue(setOf[i], out var set)) bySet[setOf[i]] = set = new();
                set.Add((i, index));
            }

            var done = new HashSet<string>();
            for (int i = 0; i < drawn.Count; i++)
            {
                if (setOf[i] == null) { groups.Add(new[] { i }); continue; }
                var set = bySet[setOf[i]];
                TryParse(drawn[i].Tag, out _, out int count);
                bool complete = set.Count == count && set.Select(s => s.Index).Distinct().Count() == count;
                if (!complete) groups.Add(new[] { i });
                else if (done.Add(setOf[i])) groups.Add(set.OrderBy(s => s.Index).Select(s => s.Drawn).ToArray());
            }
            return groups;
        }
    }

    public static class DiameterRule
    {
        /// <summary>
        /// Nominal diameter in mm. Civil 3D can give the nominal size in mm, inches or drawing units, so the
        /// measured inner diameter decides which. Falls back to the inner diameter if none fits.
        /// </summary>
        public static double ToMm(double nominal, double inner, double drawingUnitMm = 1000)
        {
            double innerMm = inner < 10 ? inner * drawingUnitMm : inner;
            if (nominal <= 0) return innerMm;
            if (innerMm <= 0) return nominal < 10 ? nominal * drawingUnitMm : nominal;

            double best = new[] { 1.0, 25.4, drawingUnitMm }.Select(f => nominal * f).OrderBy(mm => Math.Abs(mm - innerMm)).First();
            return Math.Abs(best - innerMm) <= 0.25 * innerMm ? best : innerMm;
        }
    }

    public static class NominalSizes
    {
        private static readonly Regex Size = new(@"(\d+(?:\.\d+)?)\s*(mm|inch(?:es)?|in\b|"")",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// Sizes in mm from Civil 3D's nominal size text, one per connection:
        /// "250 mm x 250 mm x 150 mm" for a tee. Empty if the text has no sizes with units.
        /// </summary>
        public static List<double> ReadMm(string text) =>
            Size.Matches(text ?? "").Select(m =>
                double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) *
                (m.Groups[2].Value.Equals("mm", StringComparison.OrdinalIgnoreCase) ? 1.0 : 25.4)).ToList();

        /// <summary>
        /// Largest relative difference when each wanted size is paired with a size of the part, or
        /// MaxValue if the part has a different number of connections.
        /// </summary>
        public static double Difference(IEnumerable<double> partMm, IEnumerable<double> wantedMm)
        {
            var part = partMm.OrderByDescending(d => d).ToList();
            var wanted = wantedMm.OrderByDescending(d => d).ToList();
            if (part.Count != wanted.Count || part.Count == 0 || wanted[^1] <= 0) return double.MaxValue;
            return part.Zip(wanted, (p, w) => Math.Abs(p - w) / w).Max();
        }
    }

    public static class FittingPorts
    {
        /// <summary>
        /// Orders in which to join pipes to the ports of a fitting, best first. A tee has its straight run on
        /// the first two ports and its branch on the third, so the two most opposite pipes come first.
        /// </summary>
        public static List<int[]> Orders(IReadOnlyList<(double X, double Y, double Z)> directions)
        {
            var all = Enumerable.Range(0, directions.Count).ToArray();
            if (all.Length < 3) return new List<int[]> { all };

            var (a, b) = all.SelectMany(i => all.Where(j => j > i).Select(j => (i, j)))
                .OrderBy(p => Cosine(directions[p.i], directions[p.j])).First();
            var rest = all.Where(i => i != a && i != b).ToArray();
            var orders = new List<int[]> { new[] { a, b }.Concat(rest).ToArray() };
            // Some crosses number their ports around the fitting instead.
            if (rest.Length == 2) orders.Add(new[] { a, rest[0], b, rest[1] });
            return orders;
        }

        private static double Cosine((double X, double Y, double Z) p, (double X, double Y, double Z) q)
        {
            double lengths = Math.Sqrt((p.X * p.X + p.Y * p.Y + p.Z * p.Z) * (q.X * q.X + q.Y * q.Y + q.Z * q.Z));
            return lengths > 0 ? (p.X * q.X + p.Y * q.Y + p.Z * q.Z) / lengths : 1;
        }
    }

    public static class MaterialCodes
    {
        private static readonly (string Code, Regex Pattern)[] Known =
        {
            ("DI", Words(@"ductile|\bdi\b")),
            ("PVC", Words(@"pvc")),
            ("PE", Words(@"hdpe|mdpe|polyethylene|\bpe\s?\d*\b")),
            ("Steel", Words(@"steel|\bst\b")),
            ("Concrete", Words(@"concrete")),
            ("CI", Words(@"cast iron|\bci\b")),
        };

        private static Regex Words(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>WS Pro code for a material name or part description; null if it names no known material.</summary>
        public static string Find(string text)
        {
            string t = (text ?? "").Replace('_', ' ');
            return Known.Where(k => k.Pattern.IsMatch(t)).Select(k => k.Code).FirstOrDefault();
        }
    }
}
