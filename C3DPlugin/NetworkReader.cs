#nullable disable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.Civil.ApplicationServices;

namespace C3DPlugin
{
    /// <summary>
    /// Reads a Civil 3D pressure pipe network and produces WsproCsvRecord[].
    /// Uses reflection for Civil 3D API compatibility (same pattern as WsproImporter).
    /// </summary>
    public static class NetworkReader
    {
        private const double NodeTolerance = 0.01; // spatial clustering tolerance

        /// <summary>True for a drawing in feet; Civil 3D drawings are otherwise in metres.</summary>
        public static bool DrawingInFeet =>
            CivilApplication.ActiveDocument?.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits ==
            Autodesk.Civil.Settings.DrawingUnitType.Feet;

        private static double DrawingUnitMm => DrawingInFeet ? 304.8 : 1000;

        public class ExportNode
        {
            public string Id;
            public double X, Y, Z;
        }

        /// <summary>
        /// Reads one network. Entry i of <paramref name="pipeEntityIds"/> holds the drawn pipes behind record i;
        /// there are several when the WS Pro pipe has bends.
        /// </summary>
        public static List<WsproCsvRecord> ReadNetwork(Editor ed, Transaction tr, ObjectId networkId, out int fittingCount,
            out List<ExportNode> exportNodes, out List<List<ObjectId>> pipeEntityIds, out int unreadable)
        {
            pipeEntityIds = new List<List<ObjectId>>();
            exportNodes = new List<ExportNode>();
            fittingCount = 0;
            unreadable = 0;

            if (networkId.IsNull)
            {
                ed.WriteMessage("\nNo pressure pipe network found in drawing.");
                return new List<WsproCsvRecord>();
            }

            var netObj = tr.GetObject(networkId, OpenMode.ForRead);
            if (netObj == null)
            {
                ed.WriteMessage("\nFailed to open pressure network.");
                return new List<WsproCsvRecord>();
            }

            ed.WriteMessage($"\nReading network: {GetNetworkName(netObj)}");

            var drawnPipes = ReadPipes(netObj, tr, ed, out unreadable);
            if (unreadable > 0)
                ed.WriteMessage($"\n{unreadable} pipes could not be read.");

            var drawnRecords = drawnPipes.Select(pipe =>
            {
                var r = new WsproCsvRecord { PipeStatus = "open" };
                PropertySetManager.ReadValues(pipe.EntityId, tr, r);
                return r;
            }).ToList();

            // Join the straight pieces of a pipe with bends back into one pipe.
            var rawPipes = new List<RawPipe>();
            var records = new List<WsproCsvRecord>();
            var storedEnds = new List<(string Us, string Ds)>();
            foreach (var group in PipeSegments.Group(drawnRecords
                         .Select(r => ($"{r.StoredUsId}|{r.StoredDsId}|{r.PipeId}", r.Segment)).ToList()))
            {
                var first = drawnPipes[group[0]];
                var last = drawnPipes[group[^1]];
                var record = drawnRecords[group[0]];
                for (int i = 0; i < group.Length; i++)
                {
                    var piece = drawnPipes[group[i]];
                    record.Bends.AddRange(piece.CurvePoints);
                    if (i == group.Length - 1) break;

                    var joint = piece.EndPoint;
                    try
                    {
                        if (!piece.EndFittingId.IsNull &&
                            PropertyExtractor.TryGetPosition(tr.GetObject(piece.EndFittingId, OpenMode.ForRead), out var pos))
                            joint = pos;
                    }
                    catch { }
                    record.Bends.Add(new XY(joint.X, joint.Y));
                }

                // A leftover piece of a broken set only knows the node at its outer end, and the
                // stored length was for the whole pipe.
                string us = record.StoredUsId, ds = record.StoredDsId;
                if (group.Length == 1 && PipeSegments.TryParse(record.Segment, out int index, out int count))
                {
                    if (index > 0) us = "";
                    if (index < count - 1) ds = "";
                    record.StoredLength = "";
                }

                record.DrawnLength = group.Sum(g => drawnPipes[g].Length);
                records.Add(record);
                storedEnds.Add((us, ds));
                pipeEntityIds.Add(group.Select(g => drawnPipes[g].EntityId).ToList());
                rawPipes.Add(new RawPipe
                {
                    StartPoint = first.StartPoint, StartFittingId = first.StartFittingId,
                    EndPoint = last.EndPoint, EndFittingId = last.EndFittingId,
                    DiameterMm = first.DiameterMm, Material = first.Material, Length = record.DrawnLength
                });
            }

            // Nodes: one per fitting, plus one per loose pipe end.
            var nodes = new List<ExportNode>();
            var claims = new List<NodeClaim>();
            var fittingNodes = new Dictionary<ObjectId, int>();
            var orphanNodes = new Dictionary<int, (Point3d At, string SeparateId)>();

            int AddNode(Point3d p)
            {
                nodes.Add(new ExportNode { X = p.X, Y = p.Y, Z = p.Z });
                claims.Add(new NodeClaim { X = p.X, Y = p.Y });
                return nodes.Count - 1;
            }

            foreach (var fitId in rawPipes.SelectMany(p => new[] { p.StartFittingId, p.EndFittingId })
                                          .Where(id => !id.IsNull).Distinct())
            {
                try
                {
                    var fitObj = tr.GetObject(fitId, OpenMode.ForRead);
                    if (fitObj != null && PropertyExtractor.TryGetPosition(fitObj, out var pos))
                        fittingNodes[fitId] = AddNode(pos);
                }
                catch { }
            }

            // Includes the fittings at bends, which are not nodes.
            fittingCount = drawnPipes.SelectMany(p => new[] { p.StartFittingId, p.EndFittingId }).Where(id => !id.IsNull).Distinct().Count();
            ed.WriteMessage($"\nFound {rawPipes.Count} pipes, {fittingCount} connected fittings.");

            int NodeAt(ObjectId fittingId, Point3d pipeEnd, string separateId)
            {
                if (!fittingId.IsNull && fittingNodes.TryGetValue(fittingId, out int node))
                    return node;
                foreach (var kvp in orphanNodes)
                {
                    var other = kvp.Value.SeparateId;
                    if (Distance2D(pipeEnd, kvp.Value.At) < NodeTolerance &&
                        (separateId == "" || other == "" || separateId == other))
                        return kvp.Key;
                }
                int added = AddNode(pipeEnd);
                orphanNodes[added] = (pipeEnd, separateId);
                return added;
            }

            var ends = new List<(int Us, int Ds)>();
            for (int i = 0; i < rawPipes.Count; i++)
            {
                var pipe = rawPipes[i];
                var end = (Us: NodeAt(pipe.StartFittingId, pipe.StartPoint, NetworkFile.IsSeparate(records[i].UsNodeType) ? storedEnds[i].Us : ""),
                           Ds: NodeAt(pipe.EndFittingId, pipe.EndPoint, NetworkFile.IsSeparate(records[i].DsNodeType) ? storedEnds[i].Ds : ""));
                ends.Add(end);
                claims[end.Us].StoredIds.Add(storedEnds[i].Us);
                claims[end.Ds].StoredIds.Add(storedEnds[i].Ds);
            }

            var nodeIds = NodeIdAssigner.Assign(claims);
            for (int i = 0; i < nodes.Count; i++)
                nodes[i].Id = nodeIds[i];

            // Places that share an ID are one node, so they must share its position too.
            exportNodes = nodes.GroupBy(n => n.Id).Select(g => g.First()).ToList();
            var nodeById = exportNodes.ToDictionary(n => n.Id);

            var suffixes = new HashSet<string>();
            double unitsPerMm = 1 / DrawingUnitMm;
            for (int i = 0; i < records.Count; i++)
            {
                var pipe = rawPipes[i];
                var record = records[i];
                var us = nodeById[nodeIds[ends[i].Us]];
                var ds = nodeById[nodeIds[ends[i].Ds]];

                record.UsId = us.Id;
                record.DsId = ds.Id;
                record.UsX = WsproCsvRecord.FmtCoord(us.X);
                record.UsY = WsproCsvRecord.FmtCoord(us.Y);
                record.DsX = WsproCsvRecord.FmtCoord(ds.X);
                record.DsY = WsproCsvRecord.FmtCoord(ds.Y);
                record.ElevationUs = WsproCsvRecord.Fmt(us.Z);
                record.ElevationDs = WsproCsvRecord.Fmt(ds.Z);
                record.Diameter = WsproCsvRecord.Fmt(pipe.DiameterMm, 0);
                record.Length = PipeLengthRule.Choose(record.StoredLength, record.DrawnLengthAtImport, pipe.Length);
                record.Material = pipe.Material;
                record.Vertices = PipeRoute.Write(record.Bends.Prepend(new XY(us.X, us.Y)).Append(new XY(ds.X, ds.Y)));
                record.UsIl = WsproCsvRecord.Fmt(us.Z - pipe.DiameterMm / 2 * unitsPerMm);
                record.DsIl = WsproCsvRecord.Fmt(ds.Z - pipe.DiameterMm / 2 * unitsPerMm);

                // WS Pro identifies a pipe by From node + To node + this suffix, so "1" is right
                // unless another pipe joins the same two nodes.
                string suffix = string.IsNullOrEmpty(record.PipeId) ? "1" : record.PipeId;
                for (int n = 2; !suffixes.Add($"{us.Id}|{ds.Id}|{suffix}"); n++)
                    suffix = n.ToString(CultureInfo.InvariantCulture);
                record.PipeId = suffix;
            }

            ed.WriteMessage($"\nGenerated {exportNodes.Count} nodes ({fittingNodes.Count} fittings, {orphanNodes.Count} loose pipe ends).");

            return records;
        }

        // ── Internal pipe data ──

        private class RawPipe
        {
            public ObjectId EntityId;
            public Point3d StartPoint;
            public Point3d EndPoint;
            public ObjectId StartFittingId;
            public ObjectId EndFittingId;
            public double DiameterMm;
            public double Length;
            public string Material;
            public List<XY> CurvePoints = new();
        }

        // ── Read pipes from network ──

        private static List<RawPipe> ReadPipes(DBObject network, Transaction tr, Editor ed, out int unreadable)
        {
            unreadable = 0;
            double unitMm = DrawingUnitMm;
            var pipes = new List<RawPipe>();

            // Try multiple known property/method names for pipe IDs
            var pipeIds = GetObjectIdCollection(network, "PipeIds", "GetPipeIds")
                       ?? GetObjectIdCollection(network, "PressurePipeIds", "GetPressurePipeIds")
                       ?? GetObjectIdCollection(network, "LinePipeIds", "GetLinePipeIds");

            if (pipeIds == null)
            {
                ed.WriteMessage("\nCould not find PipeIds on network. Probing all properties...");

                // Dump all properties/methods on the network for diagnostics
                DumpNetworkMembers(network, ed);

                pipeIds = ProbeForObjectIds(network, tr, "Pipe");
                if (pipeIds == null)
                    pipeIds = ProbeForObjectIds(network, tr, "Line");
            }

            if (pipeIds == null || pipeIds.Count == 0)
            {
                ed.WriteMessage("\nNo pipes found in network after probing.");
                return pipes;
            }

            ed.WriteMessage($"\nFound {pipeIds.Count} pipe IDs.");

            foreach (ObjectId pipeId in pipeIds)
            {
                if (pipeId.IsNull) continue;

                try
                {
                    var pipeObj = tr.GetObject(pipeId, OpenMode.ForRead);
                    if (pipeObj == null) { unreadable++; continue; }

                    if (!PropertyExtractor.TryGetStartPoint(pipeObj, out var startPt) ||
                        !PropertyExtractor.TryGetEndPoint(pipeObj, out var endPt))
                    {
                        unreadable++;
                        continue;
                    }

                    PropertyExtractor.TryGetDiameter(pipeObj, tr, out double dia);
                    PropertyExtractor.TryGetDouble(pipeObj, "NominalDiameter", out double nominal);
                    string material = PropertyExtractor.GetMaterialCode(pipeObj, tr);

                    double finalLen = GetDrawnLength(pipeObj, tr, startPt, endPt);

                    GetFittingIds(pipeObj, out var startFitId, out var endFitId);

                    pipes.Add(new RawPipe
                    {
                        EntityId = pipeId,
                        StartPoint = startPt,
                        EndPoint = endPt,
                        StartFittingId = startFitId,
                        EndFittingId = endFitId,
                        DiameterMm = DiameterRule.ToMm(nominal, dia, unitMm),
                        CurvePoints = GetCurvePoints(pipeObj, startPt, endPt),
                        Length = finalLen,
                        Material = material
                    });
                }
                catch { unreadable++; }
            }

            return pipes;
        }

        /// <summary>
        /// Drawn length between the nodes. Civil 3D trims a pipe where it meets a fitting, and even
        /// Length2DCenterToCenter stops at the trimmed ends, so the part inside the fittings is added.
        /// </summary>
        public static double GetDrawnLength(DBObject pipe, Transaction tr, Point3d start, Point3d end)
        {
            double length = PropertyExtractor.TryGetDouble(pipe, "Length2DCenterToCenter", out double trimmed) && trimmed > 0
                ? trimmed
                : PropertyExtractor.TryGetLength(pipe, out double len) ? len : start.DistanceTo(end);

            GetFittingIds(pipe, out var startFitting, out var endFitting);
            return length + InsideFitting(startFitting, start) + InsideFitting(endFitting, end);

            double InsideFitting(ObjectId fittingId, Point3d pipeEnd)
            {
                try
                {
                    return !fittingId.IsNull && PropertyExtractor.TryGetPosition(tr.GetObject(fittingId, OpenMode.ForRead), out var center)
                        ? Distance2D(pipeEnd, center) : 0;
                }
                catch { return 0; }
            }
        }

        private static void GetFittingIds(DBObject pipe, out ObjectId start, out ObjectId end)
        {
            start = Read("StartFittingId", "StartPartId");
            end = Read("EndFittingId", "EndPartId");

            ObjectId Read(params string[] names)
            {
                foreach (string name in names)
                {
                    try
                    {
                        if (pipe.GetType().GetProperty(name)?.GetValue(pipe, null) is ObjectId id && !id.IsNull) return id;
                    }
                    catch { }
                }
                return ObjectId.Null;
            }
        }

        private static double Distance2D(Point3d a, Point3d b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        // ── Reflection helpers for reading network object ID collections ──

        private static List<ObjectId> GetObjectIdCollection(DBObject network, string propertyName, string methodName)
        {
            var netType = network.GetType();

            // Try property first (e.g., PipeIds)
            try
            {
                var prop = netType.GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public);
                if (prop != null)
                {
                    var val = prop.GetValue(network, null);
                    return ExtractObjectIds(val);
                }
            }
            catch { }

            // Try method (e.g., GetPipeIds())
            try
            {
                var method = netType.GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                if (method != null)
                {
                    var val = method.Invoke(network, null);
                    return ExtractObjectIds(val);
                }
            }
            catch { }

            return null;
        }

        private static List<ObjectId> ExtractObjectIds(object value)
        {
            if (value == null) return null;

            var ids = new List<ObjectId>();

            if (value is ObjectIdCollection oidCol)
            {
                foreach (ObjectId id in oidCol)
                    ids.Add(id);
                return ids;
            }

            if (value is IEnumerable enumerable)
            {
                foreach (var item in enumerable)
                {
                    if (item is ObjectId oid)
                        ids.Add(oid);
                }

                if (ids.Count > 0) return ids;
            }

            return ids.Count > 0 ? ids : null;
        }

        private static List<ObjectId> ProbeForObjectIds(DBObject network, Transaction tr, string keyword)
        {
            var netType = network.GetType();

            // Try all properties/methods whose name contains the keyword
            foreach (var prop in netType.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(p => p.Name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0 &&
                            p.GetIndexParameters().Length == 0)
                .OrderByDescending(p => p.Name.IndexOf("Id", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0))
            {
                try
                {
                    var val = prop.GetValue(network, null);
                    var ids = ExtractObjectIds(val);
                    if (ids != null && ids.Count > 0)
                        return ids;
                }
                catch { }
            }

            foreach (var method in netType.GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .Where(m => m.Name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0 &&
                            m.GetParameters().Length == 0 &&
                            m.ReturnType != typeof(void)))
            {
                try
                {
                    var val = method.Invoke(network, null);
                    var ids = ExtractObjectIds(val);
                    if (ids != null && ids.Count > 0)
                        return ids;
                }
                catch { }
            }

            return null;
        }

        // ── Helpers ──

        /// <summary>All pressure networks in the active drawing.</summary>
        public static List<(ObjectId Id, string Name, int PipeCount)> GetNetworks(Transaction tr)
        {
            var networks = new List<(ObjectId, string, int)>();
            var civilDoc = CivilApplication.ActiveDocument;
            var docExt = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, "AeccPressurePipesMgd", StringComparison.OrdinalIgnoreCase))
                ?.GetType("Autodesk.Civil.ApplicationServices.CivilDocumentPressurePipesExtension", throwOnError: false);
            var getIds = docExt?.GetMethod("GetPressurePipeNetworkIds", BindingFlags.Public | BindingFlags.Static);
            if (civilDoc == null || getIds == null) return networks;

            object result;
            try { result = getIds.Invoke(null, new object[] { civilDoc }); }
            catch { return networks; }

            foreach (var id in ExtractObjectIds(result) ?? new List<ObjectId>())
            {
                if (id.IsNull) continue;
                var network = tr.GetObject(id, OpenMode.ForRead);
                networks.Add((id, GetNetworkName(network), GetObjectIdCollection(network, "PipeIds", "GetPipeIds")?.Count ?? 0));
            }
            return networks;
        }

        private static List<XY> GetCurvePoints(DBObject pipe, Point3d start, Point3d end)
        {
            try
            {
                if (pipe is not Autodesk.Civil.DatabaseServices.PressurePipe { IsCurve: true } curve)
                    return new List<XY>();

                double bulge = curve.Bulge;
                // Where Civil 3D gives the true centre of the arc, it settles which side the curve is on.
                var c = curve.CenterPointLocation;
                double radius = Distance2D(c, start);
                if (Math.Abs(bulge) < 1 && Math.Abs(radius - curve.HorizontalRadius) < 0.01 * radius &&
                    Math.Abs(radius - Distance2D(c, end)) < 0.01 * radius)
                {
                    double side = (end.X - start.X) * (c.Y - start.Y) - (end.Y - start.Y) * (c.X - start.X);
                    bulge = Math.CopySign(bulge, side);
                }
                return PipeRoute.CurvePoints(new XY(start.X, start.Y), new XY(end.X, end.Y), bulge);
            }
            catch { return new List<XY>(); }
        }

        private static void DumpNetworkMembers(DBObject network, Editor ed)
        {
            var type = network.GetType();
            ed.WriteMessage($"\n  Network type: {type.FullName}");

            // Properties that return ObjectIdCollection or IEnumerable
            var props = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(p => p.GetIndexParameters().Length == 0)
                .OrderBy(p => p.Name)
                .ToList();

            ed.WriteMessage($"\n  Properties ({props.Count}):");
            foreach (var p in props.Take(30))
            {
                string val = "";
                try
                {
                    var v = p.GetValue(network, null);
                    if (v is ObjectIdCollection col)
                        val = $"ObjectIdCollection(count={col.Count})";
                    else if (v is IEnumerable enumerable && v is not string)
                    {
                        int count = 0;
                        foreach (var _ in enumerable) count++;
                        val = $"Enumerable(count={count})";
                    }
                    else
                        val = v?.ToString() ?? "<null>";
                }
                catch { val = "<error>"; }
                ed.WriteMessage($"\n    {p.Name} ({p.PropertyType.Name}) = {val}");
            }

            // Methods that take 0 args and return something
            var methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .Where(m => !m.IsSpecialName && m.GetParameters().Length == 0 && m.ReturnType != typeof(void))
                .OrderBy(m => m.Name)
                .ToList();

            ed.WriteMessage($"\n  Methods ({methods.Count}):");
            foreach (var m in methods.Where(m =>
                m.Name.IndexOf("Pipe", StringComparison.OrdinalIgnoreCase) >= 0 ||
                m.Name.IndexOf("Fitting", StringComparison.OrdinalIgnoreCase) >= 0 ||
                m.Name.IndexOf("Get", StringComparison.OrdinalIgnoreCase) >= 0 ||
                m.Name.IndexOf("Id", StringComparison.OrdinalIgnoreCase) >= 0).Take(20))
            {
                ed.WriteMessage($"\n    {m.Name}() -> {m.ReturnType.Name}");
            }
        }

        private static string GetNetworkName(DBObject network)
        {
            if (PropertyExtractor.TryGetString(network, "Name", out var name) && !string.IsNullOrEmpty(name))
                return name;
            return network.GetType().Name;
        }
    }
}
