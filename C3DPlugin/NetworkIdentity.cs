#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace C3DPlugin
{
    // Rules for keeping WS Pro identities across a round trip.
    // No Autodesk types here, so these can be tested without Civil 3D.

    /// <summary>One pipe as seen by <see cref="PipeMatcher"/>. Unknown coordinates are NaN.</summary>
    public class PipeKey
    {
        public string UsId = "", DsId = "", PipeId = "";
        public double UsX = double.NaN, UsY = double.NaN, DsX = double.NaN, DsY = double.NaN;
    }

    public readonly record struct PipeMatch(int DrawnIndex, bool Reversed)
    {
        public static readonly PipeMatch None = new(-1, false);
        public bool Found => DrawnIndex >= 0;
    }

    /// <summary>Finds which drawn pipe each CSV row describes. Each drawn pipe is used at most once.</summary>
    public static class PipeMatcher
    {
        /// <summary>How far (drawing units) a pipe end may be from its CSV node and still be the same pipe.</summary>
        public const double PositionTolerance = 0.05;

        public static PipeMatch[] Match(IReadOnlyList<PipeKey> csv, IReadOnlyList<PipeKey> drawn)
        {
            var result = Enumerable.Repeat(PipeMatch.None, csv.Count).ToArray();
            var used = new bool[drawn.Count];

            // Strongest evidence first, each pass over the whole file, so that a weak
            // match can never take a pipe that another row identifies exactly.
            Pass((c, d) => SameNodes(c, d) && c.PipeId == d.PipeId, false);
            Pass(SameNodes, false);
            Pass((c, d) => SameNodes(Reverse(c), d), true);

            // Drawings imported by older versions stored the pipe ID but not the node IDs.
            // One-character IDs are WS Pro link suffixes, which do not identify a pipe.
            var csvIds = UniqueIds(csv);
            var drawnIds = UniqueIds(drawn);
            bool samePipeId(PipeKey c, PipeKey d) =>
                d.UsId == "" && c.PipeId == d.PipeId && csvIds.Contains(c.PipeId) && drawnIds.Contains(d.PipeId);
            Pass((c, d) => samePipeId(c, d) && !(Distance(Reverse(c), d) < Distance(c, d)), false);
            Pass(samePipeId, true);

            // Pipes drawn in Civil 3D carry no WS Pro IDs, so match them by position.
            Pass((c, d) => Distance(c, d) <= PositionTolerance, false);
            Pass((c, d) => Distance(Reverse(c), d) <= PositionTolerance, true);
            return result;

            void Pass(Func<PipeKey, PipeKey, bool> same, bool reversed)
            {
                for (int i = 0; i < csv.Count; i++)
                {
                    if (result[i].Found) continue;

                    int best = -1;
                    double bestDistance = double.MaxValue;
                    for (int j = 0; j < drawn.Count; j++)
                    {
                        if (used[j] || !same(csv[i], drawn[j])) continue;
                        double distance = Distance(reversed ? Reverse(csv[i]) : csv[i], drawn[j]);
                        if (double.IsNaN(distance)) distance = double.MaxValue;
                        if (best < 0 || distance < bestDistance)
                        {
                            best = j;
                            bestDistance = distance;
                        }
                    }

                    if (best < 0) continue;
                    used[best] = true;
                    result[i] = new PipeMatch(best, reversed);
                }
            }
        }

        /// <summary>The larger of the two end-to-end offsets; NaN if any coordinate is unknown.</summary>
        public static double Distance(PipeKey a, PipeKey b) =>
            Math.Max(Hypot(a.UsX - b.UsX, a.UsY - b.UsY), Hypot(a.DsX - b.DsX, a.DsY - b.DsY));

        public static PipeKey Reverse(PipeKey p) => new()
        {
            UsId = p.DsId, DsId = p.UsId, PipeId = p.PipeId,
            UsX = p.DsX, UsY = p.DsY, DsX = p.UsX, DsY = p.UsY
        };

        private static bool SameNodes(PipeKey a, PipeKey b) =>
            a.UsId != "" && a.DsId != "" && a.UsId == b.UsId && a.DsId == b.DsId;

        private static HashSet<string> UniqueIds(IEnumerable<PipeKey> pipes) =>
            pipes.Where(p => p.PipeId.Length > 1).GroupBy(p => p.PipeId)
                 .Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet();

        private static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);
    }

    /// <summary>A network node, with the WS Pro IDs that its pipes remember for it.</summary>
    public class NodeClaim
    {
        public double X, Y;
        public List<string> StoredIds = new();
    }

    public static class NodeIdAssigner
    {
        /// <summary>
        /// Two places holding the same stored ID are one WS Pro node if they are this close
        /// (a pipe end trimmed back from its fitting). Further apart, the ID was copied with a pipe.
        /// </summary>
        public const double SameNodeDistance = 2.0;

        /// <summary>Gives every node its original WS Pro ID, or a new unused number if it has none.</summary>
        public static string[] Assign(IReadOnlyList<NodeClaim> nodes)
        {
            var ids = new string[nodes.Count];
            var owners = new Dictionary<string, NodeClaim>();

            var claims = nodes
                .SelectMany((n, i) => n.StoredIds.Where(id => !string.IsNullOrWhiteSpace(id))
                    .GroupBy(id => id).Select(g => (Node: i, Id: g.Key, Votes: g.Count())))
                .OrderByDescending(c => c.Votes).ThenBy(c => c.Node);

            foreach (var c in claims)
            {
                if (ids[c.Node] != null) continue;
                if (owners.TryGetValue(c.Id, out var owner))
                {
                    double dx = owner.X - nodes[c.Node].X, dy = owner.Y - nodes[c.Node].Y;
                    if (Math.Sqrt(dx * dx + dy * dy) > SameNodeDistance) continue;
                }
                else
                {
                    owners[c.Id] = nodes[c.Node];
                }
                ids[c.Node] = c.Id;
            }

            var taken = nodes.SelectMany(n => n.StoredIds).ToHashSet();
            int next = 1;
            for (int i = 0; i < ids.Length; i++)
            {
                if (ids[i] != null) continue;
                while (taken.Contains(next.ToString(CultureInfo.InvariantCulture))) next++;
                ids[i] = (next++).ToString(CultureInfo.InvariantCulture);
            }
            return ids;
        }
    }

    /// <summary>
    /// WS Pro lengths can differ from the drawn length (schematic layouts, surveyed lengths), so the
    /// WS Pro length is kept until the pipe is redrawn.
    /// </summary>
    public static class PipeLengthRule
    {
        /// <summary>Length to export, given what was stored at import and what is drawn now.</summary>
        public static string Choose(string stored, string drawnAtImport, double drawnNow)
        {
            if (!TryParse(stored, out double value) || value <= 0 || WasRedrawn(drawnAtImport, drawnNow))
                return WsproCsvRecord.Fmt(drawnNow);
            return stored;
        }

        public static bool WasRedrawn(string drawnAtImport, double drawnNow) =>
            TryParse(drawnAtImport, out double before) &&
            Math.Abs(drawnNow - before) > Math.Max(0.01, before * 0.01);

        /// <summary>
        /// Drawn length to remember when a pipe is updated. If the pipe was redrawn but the CSV still has
        /// the old length, the CSV predates the change, so the pipe must stay marked as redrawn.
        /// </summary>
        public static string Remember(string csvLength, string storedLength, string drawnAtImport, double drawnNow)
        {
            bool stale = WasRedrawn(drawnAtImport, drawnNow) &&
                         TryParse(csvLength, out double csv) && TryParse(storedLength, out double old) &&
                         Math.Abs(csv - old) < 1e-6;
            return stale ? drawnAtImport : Format(drawnNow);
        }

        public static string Format(double drawn) => drawn.ToString("0.######", CultureInfo.InvariantCulture);

        private static bool TryParse(string s, out double value) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
