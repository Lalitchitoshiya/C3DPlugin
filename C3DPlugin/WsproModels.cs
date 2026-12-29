using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace C3DPlugin
{
    public class WsproNode
    {
        public string Id { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
        public string Type { get; set; }
        public bool HasPosition { get; set; } = true;
        public bool HasElevation { get; set; } = true;
    }

    public class WsproPipe
    {
        public string Id { get; set; }
        public string FromNodeId { get; set; }
        public string ToNodeId { get; set; }
        public double DiameterMm { get; set; }
        public string Material { get; set; }
    }

    public static class WsproCsvReader
    {
        public static List<WsproNode> ReadNodes(string csvPath)
        {
            if (!File.Exists(csvPath))
                throw new FileNotFoundException("Nodes CSV not found.", csvPath);

            var nodes = new List<WsproNode>();
            using (var fs = new FileStream(csvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs))
            {
                if (reader.EndOfStream)
                    return nodes;

                var headerLine = ReadCsvRow(reader, csvPath);
                if (headerLine == null)
                    return nodes;

                var headers = SplitCsvLine(headerLine);

                // WSPro export headers seen: ASSET_ID,X,Y,Z_ELEV,TYPE
                int idxId = IndexOf(headers, "ASSET_ID", "NodeID", "ID", "NodeId", "node_id");
                int idxX = IndexOf(headers, "X", "Easting");
                int idxY = IndexOf(headers, "Y", "Northing");
                int idxZ = IndexOf(headers, "Z_ELEV", "Z", "Level", "Elevation");
                int idxType = IndexOf(headers, "Type", "NodeType");

                RequireColumns(
                    csvPath,
                    headers,
                    ("ASSET_ID/ID", idxId),
                    ("X", idxX),
                    ("Y", idxY),
                    ("Z_ELEV/Z", idxZ));

                while (!reader.EndOfStream)
                {
                    var line = ReadCsvRow(reader, csvPath);
                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    var cols = SplitCsvLine(line);
                    var node = new WsproNode
                    {
                        Id = GetString(cols, idxId),
                        HasPosition = TryGetDouble(cols, idxX, out double x) & TryGetDouble(cols, idxY, out double y),
                        HasElevation = TryGetDouble(cols, idxZ, out double z),
                        X = x,
                        Y = y,
                        Z = z,
                        Type = GetString(cols, idxType)
                    };

                    if (!string.IsNullOrEmpty(node.Id))
                        nodes.Add(node);
                }
            }

            return nodes;
        }

        public static List<WsproPipe> ReadPipes(string csvPath)
        {
            if (!File.Exists(csvPath))
                throw new FileNotFoundException("Pipes CSV not found.", csvPath);

            var pipes = new List<WsproPipe>();
            using (var fs = new FileStream(csvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs))
            {
                if (reader.EndOfStream)
                    return pipes;

                var headerLine = ReadCsvRow(reader, csvPath);
                if (headerLine == null)
                    return pipes;

                var headers = SplitCsvLine(headerLine);

                // WSPro export headers seen include: DIAMETER,MATERIAL,US_ID,DS_ID,PIPE_ID
                int idxId = IndexOf(headers, "PIPE_ID", "PipeID", "ID", "PipeId", "pipe_id");
                int idxFrom = IndexOf(headers, "US_ID", "From Node ID", "FromNode", "StartNode", "from_node");
                int idxTo = IndexOf(headers, "DS_ID", "To Node ID", "ToNode", "EndNode", "to_node");
                int idxDiameter = IndexOf(headers, "DIAMETER", "Diameter", "PipeDiameter", "diameter_mm");
                int idxMaterial = IndexOf(headers, "MATERIAL", "Material", "PipeMaterial");

                RequireColumns(
                    csvPath,
                    headers,
                    ("US_ID/FromNode", idxFrom),
                    ("DS_ID/ToNode", idxTo),
                    ("DIAMETER", idxDiameter));

                while (!reader.EndOfStream)
                {
                    var line = ReadCsvRow(reader, csvPath);
                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    var cols = SplitCsvLine(line);
                    var pipe = new WsproPipe
                    {
                        Id = GetString(cols, idxId),
                        FromNodeId = GetString(cols, idxFrom),
                        ToNodeId = GetString(cols, idxTo),
                        DiameterMm = GetDouble(cols, idxDiameter),
                        Material = GetString(cols, idxMaterial)
                    };

                    if (!string.IsNullOrEmpty(pipe.FromNodeId) && !string.IsNullOrEmpty(pipe.ToNodeId))
                        pipes.Add(pipe);
                }
            }

            return pipes;
        }

        /// <summary>
        /// Reads all 30 columns from a WSPro pipe CSV into WsproCsvRecord objects.
        /// Used by the importer to preserve simulation data for PropertySets.
        /// </summary>
        public static List<WsproCsvRecord> ReadFullRecords(string csvPath)
        {
            if (!File.Exists(csvPath))
                throw new FileNotFoundException("Pipes CSV not found.", csvPath);

            var records = new List<WsproCsvRecord>();
            using (var fs = new FileStream(csvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs))
            {
                if (reader.EndOfStream) return records;
                var headerLine = ReadCsvRow(reader, csvPath);
                if (headerLine == null) return records;

                var headers = SplitCsvLine(headerLine);

                int iUsIl = IndexOf(headers, "US_IL", "US Invert Level");
                int iDsIl = IndexOf(headers, "DS_IL", "DS Invert Level");
                int iDiam = IndexOf(headers, "DIAMETER", "Diameter");
                int iMat = IndexOf(headers, "MATERIAL", "Material");
                int iPresClass = IndexOf(headers, "PRES_CLASS", "Pressure Class");
                int iMaxPres = IndexOf(headers, "MAX_PRES", "Max Pressure");
                int iMaxVel = IndexOf(headers, "MAX_VEL", "Max Velocity");
                int iSurgeMax = IndexOf(headers, "SURGE_MAX", "Surge Max");
                int iSurgeMin = IndexOf(headers, "SURGE_MIN", "Surge Min");
                int iUsId = IndexOf(headers, "US_ID", "From Node ID", "FromNode", "StartNode", "from_node");
                int iDsId = IndexOf(headers, "DS_ID", "To Node ID", "ToNode", "EndNode", "to_node");
                int iElevUs = IndexOf(headers, "ELEVATION_US", "Elevation US");
                int iElevDs = IndexOf(headers, "ELEVATION_DS", "Elevation DS");
                int iRough = IndexOf(headers, "ROUGHNESS", "Roughness");
                int iLen = IndexOf(headers, "LENGTH", "Length");
                int iUsX = IndexOf(headers, "US_X", "US X");
                int iUsY = IndexOf(headers, "US_Y", "US Y");
                int iDsX = IndexOf(headers, "DS_X", "DS X");
                int iDsY = IndexOf(headers, "DS_Y", "DS Y");
                int iVerts = IndexOf(headers, "VERTICES", "Vertices");
                int iPipeId = IndexOf(headers, "PIPE_ID", "Suffix");
                int iSysType = IndexOf(headers, "SYSTEM_TYPE", "System Type");
                int iStatus = IndexOf(headers, "PIPE_STATUS", "Pipe Status");
                int iLining = IndexOf(headers, "LINING", "Lining");
                int iJoint = IndexOf(headers, "JOINT_TYPE", "Joint Type");
                int iYear = IndexOf(headers, "INSTALL_YEAR", "Install Year");
                int iVelFlag = IndexOf(headers, "VELOCITY_FLAG", "Velocity Flag");
                int iSurgeFlag = IndexOf(headers, "SURGE_FLAG", "Surge Flag");
                int iPnClass = IndexOf(headers, "CIVIL3D_PN_CLASS", "PN Class");
                int iNotes = IndexOf(headers, "NOTES", "Notes");

                while (!reader.EndOfStream)
                {
                    var line = ReadCsvRow(reader, csvPath);
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    var cols = SplitCsvLine(line);
                    var r = new WsproCsvRecord
                    {
                        UsIl = GetString(cols, iUsIl),
                        DsIl = GetString(cols, iDsIl),
                        Diameter = GetString(cols, iDiam),
                        Material = GetString(cols, iMat),
                        PresClass = GetString(cols, iPresClass),
                        MaxPres = GetString(cols, iMaxPres),
                        MaxVel = GetString(cols, iMaxVel),
                        SurgeMax = GetString(cols, iSurgeMax),
                        SurgeMin = GetString(cols, iSurgeMin),
                        UsId = GetString(cols, iUsId),
                        DsId = GetString(cols, iDsId),
                        ElevationUs = GetString(cols, iElevUs),
                        ElevationDs = GetString(cols, iElevDs),
                        Roughness = GetString(cols, iRough),
                        Length = GetString(cols, iLen),
                        UsX = GetString(cols, iUsX),
                        UsY = GetString(cols, iUsY),
                        DsX = GetString(cols, iDsX),
                        DsY = GetString(cols, iDsY),
                        Vertices = GetString(cols, iVerts),
                        PipeId = GetString(cols, iPipeId),
                        SystemType = GetString(cols, iSysType),
                        PipeStatus = GetString(cols, iStatus),
                        Lining = GetString(cols, iLining),
                        JointType = GetString(cols, iJoint),
                        InstallYear = GetString(cols, iYear),
                        VelocityFlag = GetString(cols, iVelFlag),
                        SurgeFlag = GetString(cols, iSurgeFlag),
                        Civil3dPnClass = GetString(cols, iPnClass),
                        Notes = GetString(cols, iNotes),
                    };

                    if (!string.IsNullOrEmpty(r.UsId) && !string.IsNullOrEmpty(r.DsId))
                        records.Add(r);
                }
            }

            return records;
        }

        /// <summary>Reads one CSV row, which spans several lines if a quoted field contains line breaks.</summary>
        private static string ReadCsvRow(StreamReader reader, string csvPath)
        {
            string row = reader.ReadLine() ?? "";
            string start = row;
            while (!TrySplitCsv(row, out _))
            {
                var more = reader.ReadLine();
                if (more == null)
                    throw new InvalidDataException(
                        $"CSV '{Path.GetFileName(csvPath)}' has a quote that is never closed, in the row starting: {start}");
                row += "\n" + more;
            }
            return row;
        }

        private static string[] SplitCsvLine(string line)
        {
            TrySplitCsv(line, out var fields);
            return fields;
        }

        /// <summary>
        /// Splits a CSV row, honouring quoted fields and doubled quotes. A quote only opens a field at its
        /// start, so text such as 6" pipe is kept as it is. Returns false if a quoted field is still open.
        /// </summary>
        private static bool TrySplitCsv(string row, out string[] fields)
        {
            var result = new List<string>();
            var field = new System.Text.StringBuilder();
            bool quoted = false;
            for (int i = 0; i < row.Length; i++)
            {
                char c = row[i];
                if (quoted)
                {
                    if (c != '"') field.Append(c);
                    else if (i + 1 < row.Length && row[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else if (c == ',')
                {
                    result.Add(field.ToString());
                    field.Clear();
                }
                else if (c == '"' && string.IsNullOrWhiteSpace(field.ToString()))
                {
                    field.Clear();
                    quoted = true;
                }
                else
                {
                    field.Append(c);
                }
            }
            result.Add(field.ToString());
            fields = result.ToArray();
            return !quoted;
        }

        private static int IndexOf(string[] headers, params string[] candidates)
        {
            for (int i = 0; i < headers.Length; i++)
            {
                var h = Normalize(headers[i]);
                foreach (var cand in candidates)
                {
                    if (h.Equals(Normalize(cand), StringComparison.OrdinalIgnoreCase))
                        return i;
                }
            }
            return -1;
        }

        private static string GetString(string[] cols, int index)
        {
            if (index < 0 || index >= cols.Length)
                return string.Empty;
            return Normalize(cols[index]);
        }

        private static double GetDouble(string[] cols, int index) =>
            TryGetDouble(cols, index, out double v) ? v : 0.0;

        private static bool TryGetDouble(string[] cols, int index, out double value)
        {
            if (double.TryParse(GetString(cols, index), NumberStyles.Any, CultureInfo.InvariantCulture, out value) &&
                double.IsFinite(value))
                return true;
            value = 0.0;
            return false;
        }

        private static void RequireColumns(string csvPath, string[] headers, params (string label, int index)[] required)
        {
            var missing = required.Where(r => r.index < 0).Select(r => r.label).ToList();
            if (missing.Count == 0)
                return;

            string headerDump = string.Join(", ", headers.Select(h => h.Trim()));
            throw new InvalidDataException(
                $"CSV '{Path.GetFileName(csvPath)}' is missing required column(s): {string.Join(", ", missing)}. " +
                $"Headers found: {headerDump}");
        }

        private static string Normalize(string s) => (s ?? string.Empty).Trim();
    }
}
