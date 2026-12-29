#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace C3DPlugin
{
    /// <summary>
    /// Generates EPANET .inp files from WsproCsvRecords.
    /// </summary>
    public static class EpanetWriter
    {
        private class Node
        {
            public string Id;
            public double X, Y, Elev, Head;
            public bool FixedHead;
        }

        /// <summary>
        /// Writes the .inp file and returns the number of reservoirs in it. EPANET cannot run
        /// a network that has none. Lengths and levels are in drawing units, so EPANET is told US units for feet.
        /// </summary>
        public static int Write(string outputPath, List<WsproCsvRecord> records, bool inFeet = false)
        {
            var nodes = new Dictionary<string, Node>();
            foreach (var r in records)
            {
                AddNode(nodes, r.UsId, r.UsX, r.UsY, r.ElevationUs, r.UsNodeType);
                AddNode(nodes, r.DsId, r.DsX, r.DsY, r.ElevationDs, r.DsNodeType);
            }
            var ordered = nodes.Values.OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
            var reservoirs = ordered.Where(n => n.FixedHead).ToList();

            // No byte order mark: EPANET reads it as part of the first line.
            using var w = new StreamWriter(outputPath, false, new System.Text.UTF8Encoding(false));

            w.WriteLine("[TITLE]");
            w.WriteLine("Exported from Civil 3D via WSPro Plugin");
            w.WriteLine();

            w.WriteLine("[JUNCTIONS]");
            w.WriteLine(";ID              \tElev          \tDemand");
            foreach (var n in ordered.Where(n => !n.FixedHead))
                w.WriteLine($" {n.Id,-16}\t{F(n.Elev),-14}\t0.0");
            w.WriteLine();

            w.WriteLine("[RESERVOIRS]");
            if (reservoirs.Count == 0)
                w.WriteLine("; None known. EPANET needs at least one reservoir or tank before it can run.");
            w.WriteLine(";ID              \tHead");
            foreach (var n in reservoirs)
                w.WriteLine($" {n.Id,-16}\t{F(n.Head)}");
            w.WriteLine();

            w.WriteLine("[PIPES]");
            w.WriteLine(";ID              \tNode1          \tNode2          \tLength        \tDiameter      \tRoughness     \tMinorLoss \tStatus");
            var pipeIds = UniquePipeIds(records);
            for (int i = 0; i < records.Count; i++)
            {
                var r = records[i];
                double rough = Parse(r.Roughness);
                if (rough <= 0) rough = 130; // default Hazen-Williams C

                w.WriteLine($" {pipeIds[i],-16}\t{CleanId(r.UsId),-15}\t{CleanId(r.DsId),-15}\t{F(Parse(r.Length)),-14}\t{F(Parse(r.Diameter) / (inFeet ? 25.4 : 1)),-14}\t{F(rough),-14}\t0         \t{Status(r.PipeStatus)}");
            }
            w.WriteLine();

            w.WriteLine("[COORDINATES]");
            w.WriteLine(";Node           \tX-Coord        \tY-Coord");
            foreach (var n in ordered)
                w.WriteLine($" {n.Id,-16}\t{F4(n.X),-15}\t{F4(n.Y)}");
            w.WriteLine();

            w.WriteLine("[VERTICES]");
            w.WriteLine(";Link           \tX-Coord        \tY-Coord");
            for (int i = 0; i < records.Count; i++)
                foreach (var p in records[i].Bends)
                    w.WriteLine($" {pipeIds[i],-16}\t{F4(p.X),-15}\t{F4(p.Y)}");
            w.WriteLine();

            w.WriteLine("[OPTIONS]");
            w.WriteLine($" Units             \t{(inFeet ? "GPM" : "LPS")}");
            w.WriteLine(" Headloss          \tH-W");
            w.WriteLine();

            w.WriteLine("[TIMES]");
            w.WriteLine(" Duration          \t0:00");
            w.WriteLine();

            w.WriteLine("[END]");
            return reservoirs.Count;
        }

        /// <summary>Parts of the network that no reservoir or tank feeds. EPANET cannot solve those.</summary>
        public static int CountPartsWithoutSource(List<WsproCsvRecord> records)
        {
            var parent = new Dictionary<string, string>();
            string Root(string id)
            {
                parent.TryAdd(id, id);
                while (parent[id] != id) id = parent[id] = parent[parent[id]];
                return id;
            }
            foreach (var r in records) parent[Root(CleanId(r.UsId))] = Root(CleanId(r.DsId));

            var fed = records.SelectMany(r => new[] { (Id: r.UsId, Type: r.UsNodeType), (Id: r.DsId, Type: r.DsNodeType) })
                .Where(n => IsFixedHead(n.Type)).Select(n => Root(CleanId(n.Id))).ToHashSet();
            return parent.Keys.ToList().Select(Root).Distinct().Count(root => !fed.Contains(root));
        }

        private static void AddNode(Dictionary<string, Node> nodes, string id, string x, string y, string elev, string type)
        {
            if (string.IsNullOrEmpty(id)) return;
            id = CleanId(id);
            if (!nodes.TryGetValue(id, out var node))
                nodes[id] = node = new Node { Id = id, X = Parse(x), Y = Parse(y), Elev = Parse(elev), Head = Parse(elev) };
            node.FixedHead |= IsFixedHead(type);
            if (NodeHead.TryRead(type, out double head)) node.Head = head;
        }

        /// <summary>
        /// Storage nodes are written as reservoirs too, because an EPANET tank needs levels and a
        /// diameter that the WS Pro nodes CSV does not provide.
        /// </summary>
        private static bool IsFixedHead(string type) =>
            type != null && new[] { "reservoir", "tank", "fixed" }
                .Any(t => type.Contains(t, StringComparison.OrdinalIgnoreCase));

        private static string Status(string wsproStatus)
        {
            string s = (wsproStatus ?? "").Trim();
            if (s.StartsWith("clos", StringComparison.OrdinalIgnoreCase)) return "Closed";
            if (s.Equals("CV", StringComparison.OrdinalIgnoreCase)) return "CV";
            return "Open";
        }

        /// <summary>
        /// WS Pro identifies a pipe by both nodes plus a one-character suffix; EPANET needs a single unique ID.
        /// </summary>
        private static List<string> UniquePipeIds(List<WsproCsvRecord> records)
        {
            var used = new HashSet<string>();
            var ids = new List<string>();
            foreach (var r in records)
            {
                string pipeId = CleanId(r.PipeId);
                string baseId = !string.IsNullOrEmpty(r.EpanetId) ? CleanId(r.EpanetId)
                    : pipeId.Length > 1 ? pipeId : $"{CleanId(r.UsId)}_{CleanId(r.DsId)}";
                string id = baseId;
                for (int n = 2; !used.Add(id); n++)
                    id = $"{baseId}_{n}";
                ids.Add(id);
            }
            return ids;
        }

        // EPANET splits on spaces and treats ; as a comment.
        private static string CleanId(string id) =>
            string.Join("_", (id ?? "").Split(new[] { ' ', '\t', ';', '"' }, StringSplitOptions.RemoveEmptyEntries));

        private static double Parse(string s)
        {
            double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out double v);
            return v;
        }

        private static string F(double v) => v.ToString("F2", CultureInfo.InvariantCulture);
        private static string F4(double v) => v.ToString("F4", CultureInfo.InvariantCulture);
    }
}
