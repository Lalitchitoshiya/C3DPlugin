#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace C3DPlugin
{
    /// <summary>A network read from a file, in drawing units, ready to be drawn.</summary>
    public class NetworkFile
    {
        public string Source = "CSV";                 // how the summary refers to the file
        public string NetworkName = "WSPro_Import";
        public List<WsproNode> Nodes = new();
        public List<WsproPipe> Pipes = new();
        public List<WsproCsvRecord> Records;          // Records[i] belongs to Pipes[i]; null if not available
        public List<string> Notes = new();            // added to the summary
        public bool KeepStoredData;                   // the file has no results, so leave those already on the pipes
        public bool UseNearestSize;                   // draw a missing size with the nearest one instead of skipping it

        private const string SeparateMark = " (separate)";

        /// <summary>
        /// Files can have two nodes in one place, such as both sides of a pump. They are marked, because loose
        /// pipe ends that meet are otherwise taken as one node.
        /// </summary>
        public void MarkSharedPositions()
        {
            foreach (var place in Nodes.Where(n => n.HasPosition).GroupBy(n => (Math.Round(n.X, 2), Math.Round(n.Y, 2)))
                         .Where(g => g.Select(n => n.Id).Distinct().Count() > 1))
                foreach (var node in place)
                    if (!IsSeparate(node.Type)) node.Type += SeparateMark;
        }

        public static bool IsSeparate(string nodeType) => (nodeType ?? "").EndsWith(SeparateMark, StringComparison.Ordinal);

        /// <summary>Applies what the user chose: a material for every pipe, and how deep the pipes lie below the nodes.</summary>
        public void Apply(string material, double depth, bool useNearestSize)
        {
            UseNearestSize = useNearestSize;
            foreach (var pipe in Pipes) pipe.Material = material;
            if (depth == 0) return;
            foreach (var node in Nodes) node.Z -= depth;
        }
    }

    /// <summary>Reads the network from an EPANET .inp file. No Autodesk types, so it can be tested without Civil 3D.</summary>
    public static class EpanetReader
    {
        public const double MetresPerFoot = 0.3048;
        private static readonly string[] UsFlowUnits = { "CFS", "GPM", "MGD", "IMGD", "AFD" };

        public static NetworkFile Read(string path, bool drawingInFeet)
        {
            var sections = ReadSections(path);
            List<string[]> Rows(string name) => sections.TryGetValue(name, out var rows) ? rows : new List<string[]>();

            var file = new NetworkFile { Source = "file", NetworkName = SafeName(Path.GetFileNameWithoutExtension(path)), KeepStoredData = true };

            // The flow unit decides every other unit in the file. EPANET assumes GPM if it is missing.
            string Option(string name, string fallback) =>
                Rows("OPTI").LastOrDefault(r => r.Length > 1 && r[0].Equals(name, StringComparison.OrdinalIgnoreCase))?[1].ToUpperInvariant() ?? fallback;
            bool usUnits = UsFlowUnits.Contains(Option("UNITS", "GPM"));
            double metre = drawingInFeet ? 1 / MetresPerFoot : 1;
            double lengthScale = usUnits ? MetresPerFoot * metre : metre;
            double diameterScale = usUnits ? 25.4 : 1;
            string drawingUnit = drawingInFeet ? "feet" : "metres";
            if (usUnits != drawingInFeet)
                file.Notes.Add($"Lengths and levels converted from {(usUnits ? "feet" : "metres")} to {drawingUnit}");

            var coordinates = new Dictionary<string, XY>();
            foreach (var r in Rows("COOR"))
                if (r.Length > 2 && TryNumber(r[1], out double x) && TryNumber(r[2], out double y))
                    coordinates[r[0]] = new XY(x, y);
            var vertices = new Dictionary<string, List<XY>>();
            foreach (var r in Rows("VERT"))
                if (r.Length > 2 && TryNumber(r[1], out double x) && TryNumber(r[2], out double y))
                {
                    if (!vertices.TryGetValue(r[0], out var list)) vertices[r[0]] = list = new List<XY>();
                    list.Add(new XY(x, y));
                }

            var pipeRows = Rows("PIPE").Where(r => r.Length > 4).ToList();
            double coordinateScale = CoordinateScale(pipeRows, coordinates, vertices, usUnits, lengthScale, metre, file.Notes);
            XY Scaled(XY p) => new(p.X * coordinateScale, p.Y * coordinateScale);

            // Nodes
            var nodes = new Dictionary<string, WsproNode>();
            void AddNode(string id, string elevation, string type)
            {
                bool hasElevation = TryNumber(elevation, out double z);
                bool hasPosition = coordinates.TryGetValue(id, out var at);
                if (hasPosition) at = Scaled(at);
                nodes[id] = new WsproNode
                {
                    Id = id, X = at.X, Y = at.Y, Z = z * lengthScale, Type = type,
                    HasPosition = hasPosition, HasElevation = hasElevation
                };
            }
            string At(string[] row, int i) => i < row.Length ? row[i] : "";
            string Head(double value) => (value * lengthScale).ToString("0.##", CultureInfo.InvariantCulture);

            foreach (var r in Rows("JUNC")) AddNode(r[0], r.Length > 1 ? r[1] : "0", "Junction");
            foreach (var r in Rows("TANK"))
            {
                if (r.Length < 2) continue; // EPANET allows a reservoir here, but not without a level
                TryNumber(r[1], out double bottom);
                TryNumber(At(r, 2), out double level);
                AddNode(r[0], r[1], NodeHead.Describe(r.Length == 2 ? "Reservoir" : "Tank", Head(bottom + level)));
            }
            foreach (var r in Rows("RESE"))
            {
                TryNumber(At(r, 1), out double head);
                AddNode(r[0], At(r, 1), NodeHead.Describe("Reservoir", Head(head)));
            }

            // A reservoir has a water level, not a ground level, so its pipes stay level with the next node.
            int levelled = 0;
            foreach (var reservoir in nodes.Values.Where(n => n.Type.StartsWith("Reservoir")).ToList())
            {
                var next = pipeRows.Where(r => r[1] == reservoir.Id || r[2] == reservoir.Id)
                    .Select(r => nodes.GetValueOrDefault(r[1] == reservoir.Id ? r[2] : r[1]))
                    .FirstOrDefault(n => n != null && n.HasElevation && !n.Type.StartsWith("Reservoir"));
                if (next == null) continue;
                reservoir.Z = next.Z;
                reservoir.HasElevation = true;
                levelled++;
            }
            if (levelled > 0)
                file.Notes.Add($"Reservoirs drawn at the level of the next node, because EPANET only stores their water level: {levelled}");

            // Pipes
            var status = new Dictionary<string, string>();
            foreach (var r in Rows("STAT"))
                if (r.Length > 1) status[r[0]] = r[1];

            file.Records = new List<WsproCsvRecord>();
            var suffixes = new Dictionary<(string, string), int>();
            foreach (var r in pipeRows)
            {
                TryNumber(r[3], out double length);
                TryNumber(r[4], out double diameter);
                // Minor loss may be left out, with the status in its place.
                string pipeStatus = At(r, 7) != "" ? At(r, 7) : TryNumber(At(r, 6), out _) ? "" : At(r, 6);
                if (status.TryGetValue(r[0], out var set) && !pipeStatus.Equals("CV", StringComparison.OrdinalIgnoreCase)) pipeStatus = set;

                int suffix = suffixes[(r[1], r[2])] = suffixes.GetValueOrDefault((r[1], r[2])) + 1;
                string suffixText = suffix.ToString(CultureInfo.InvariantCulture);
                double diameterMm = diameter * diameterScale;
                file.Pipes.Add(new WsproPipe { Id = suffixText, FromNodeId = r[1], ToNodeId = r[2], DiameterMm = diameterMm, Material = "" });
                file.Records.Add(new WsproCsvRecord
                {
                    EpanetId = r[0], PipeId = suffixText, UsId = r[1], DsId = r[2],
                    Diameter = diameterMm.ToString("0.##", CultureInfo.InvariantCulture),
                    Roughness = At(r, 5),
                    Length = length > 0 ? (length * lengthScale).ToString("0.###", CultureInfo.InvariantCulture) : "",
                    PipeStatus = pipeStatus.Equals("CV", StringComparison.OrdinalIgnoreCase) ? "CV"
                        : pipeStatus.StartsWith("clos", StringComparison.OrdinalIgnoreCase) ? "closed" : "open",
                    Vertices = vertices.TryGetValue(r[0], out var bends) ? PipeRoute.Write(bends.Select(Scaled)) : ""
                });
            }
            file.Nodes = nodes.Values.ToList();

            string headloss = Option("HEADLOSS", "H-W");
            if (headloss != "H-W")
                file.Notes.Add($"The file uses {headloss} roughness. Export writes H-W, so change the roughness before running an exported file");
            bool leftOut = false;
            foreach (var (section, name) in new[] { ("PUMP", "Pumps"), ("VALV", "Valves") })
            {
                leftOut |= Rows(section).Count > 0;
                var ids = Rows(section).Select(r => r[0]).ToList();
                if (ids.Count > 0)
                    file.Notes.Add($"{name} not drawn: {ids.Count} ({string.Join(", ", ids.Take(5))}{(ids.Count > 5 ? ", ..." : "")})");
            }
            if (leftOut)
                file.Notes.Add("Demands, pumps and valves will not be in a file exported from this drawing, so keep the original for analysis");
            return file;
        }

        /// <summary>
        /// EPANET does not say what its coordinates measure, so the pipe lengths decide: they are to scale in feet
        /// or metres, or the map is only a sketch, which is enlarged until its pipes are about the right length.
        /// </summary>
        private static double CoordinateScale(List<string[]> pipes, Dictionary<string, XY> coordinates,
            Dictionary<string, List<XY>> vertices, bool usUnits, double lengthScale, double metre, List<string> notes)
        {
            var ratios = new List<double>();
            foreach (var r in pipes)
            {
                if (!coordinates.TryGetValue(r[1], out var from) || !coordinates.TryGetValue(r[2], out var to)) continue;
                var route = new List<XY> { from };
                if (vertices.TryGetValue(r[0], out var bends)) route.AddRange(bends);
                route.Add(to);
                double drawn = route.Zip(route.Skip(1), (a, b) => a.DistanceTo(b)).Sum();
                if (drawn > 0 && TryNumber(r[3], out double length) && length > 0) ratios.Add(length / drawn);
            }
            if (ratios.Count == 0) return lengthScale;

            ratios.Sort();
            double ratio = ratios[ratios.Count / 2];
            bool Near(double target, double tolerance) => ratio > target / tolerance && ratio < target * tolerance;

            if (Near(1, 1.25)) return lengthScale;
            if (usUnits && Near(1 / MetresPerFoot, 1.1)) return metre;                  // coordinates in metres
            if (!usUnits && Near(MetresPerFoot, 1.1)) return MetresPerFoot * metre;     // coordinates in feet

            // Two significant figures, so that a small edit to the file does not move everything.
            double digit = Math.Pow(10, Math.Floor(Math.Log10(ratio)) - 1);
            double scale = Math.Round(ratio / digit) * digit * lengthScale;
            notes.Add($"The map in this file is a sketch, not to scale. It was enlarged {scale.ToString(scale < 10 ? "0.##" : "0", CultureInfo.InvariantCulture)} times " +
                      "so that pipes are about the right length. Positions are not real; the true lengths are stored on the pipes");
            return scale;
        }

        private static Dictionary<string, List<string[]>> ReadSections(string path)
        {
            var sections = new Dictionary<string, List<string[]>>(StringComparer.OrdinalIgnoreCase);
            List<string[]> current = null;
            foreach (string line in ReadText(path).Split('\n'))
            {
                var words = Words(line);
                if (words.Length == 0) continue;
                if (words[0].StartsWith('['))
                {
                    // EPANET itself only looks at the first letters.
                    string name = words[0].Trim('[', ']');
                    if (name.StartsWith("END", StringComparison.OrdinalIgnoreCase)) break;
                    name = name.Length > 4 ? name[..4] : name;
                    if (!sections.TryGetValue(name, out current)) sections[name] = current = new List<string[]>();
                }
                else current?.Add(words);
            }
            if (!sections.ContainsKey("PIPE") || !sections.ContainsKey("JUNC"))
                throw new InvalidDataException($"'{Path.GetFileName(path)}' is not an EPANET network file: it has no [JUNCTIONS] or no [PIPES] section.");
            return sections;
        }

        private static string ReadText(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            var bytes = copy.ToArray();
            try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
        }

        /// <summary>Splits a line on blanks, leaving out the comment. Quotes keep an ID with spaces together.</summary>
        private static string[] Words(string line)
        {
            var words = new List<string>();
            var word = new StringBuilder();
            bool quoted = false;
            foreach (char c in line)
            {
                if (c == ';' && !quoted) break;
                if (c == '"') quoted = !quoted;
                else if (char.IsWhiteSpace(c) && !quoted) Finish();
                else word.Append(c);
            }
            Finish();
            return words.ToArray();

            void Finish()
            {
                if (word.Length > 0) words.Add(word.ToString());
                word.Clear();
            }
        }

        private static string SafeName(string name)
        {
            string safe = new string((name ?? "").Select(c => char.IsLetterOrDigit(c) || " _-.".Contains(c) ? c : '_').ToArray()).Trim();
            return safe == "" ? "EPANET_Import" : safe;
        }

        private static bool TryNumber(string s, out double v) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);
    }

    /// <summary>Keeps the water level of a reservoir or tank with its type, such as "Reservoir (head 67.06)".</summary>
    public static class NodeHead
    {
        public static string Describe(string type, string head) => $"{type} (head {head})";

        public static bool TryRead(string type, out double head)
        {
            head = 0;
            int at = (type ?? "").IndexOf("(head ", StringComparison.Ordinal);
            return at >= 0 && double.TryParse(type[(at + 6)..].Split(')')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out head);
        }
    }
}
