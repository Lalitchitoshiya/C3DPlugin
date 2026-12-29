#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;

namespace C3DPlugin
{
    /// <summary>
    /// Export orchestrator: reads Civil 3D pressure network and writes WSPro CSV + EPANET .inp.
    /// </summary>
    public static class WsproExporter
    {
        public static OperationResult ExportNetwork(Editor ed, string outputFolder, ObjectId networkId)
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                ed.WriteMessage("\nNo active document.");
                return OperationResult.Fail("No active document.");
            }

            if (!Directory.Exists(outputFolder))
            {
                try { Directory.CreateDirectory(outputFolder); }
                catch (Exception ex)
                {
                    ed.WriteMessage($"\nFailed to create output folder: {ex.Message}");
                    return OperationResult.Fail($"Failed to create output folder: {ex.Message}");
                }
            }

            using (var tr = doc.TransactionManager.StartTransaction())
            {
                var records = NetworkReader.ReadNetwork(ed, tr, networkId, out int fittingCount, out _, out _, out int unreadable);
                int pipeCount = records.Count;

                if (records.Count == 0)
                {
                    ed.WriteMessage("\nNo pipe data to export.");
                    tr.Commit();
                    return OperationResult.Fail("No pressure pipes were found to export. See the command line for details.");
                }

                var written = new List<string>();
                var errors = new List<string>();
                var warnings = new List<string>();
                if (unreadable > 0)
                    warnings.Add($"Pipes that could not be read and are missing from the files: {unreadable}");
                int redrawn = records.Count(r => PipeLengthRule.WasRedrawn(r.DrawnLengthAtImport, r.DrawnLength));
                if (redrawn > 0)
                    warnings.Add($"Pipes redrawn since import, exported with their new drawn length: {redrawn}");

                if (NetworkReader.DrawingInFeet)
                    warnings.Add("This drawing is in feet, so lengths, levels and coordinates in the CSV are in feet. Diameters are in mm.");

                // Write WSPro CSV
                string csvPath = Path.Combine(outputFolder, "WSPro_Export.csv");
                try
                {
                    CsvWriter.Write(csvPath, records);
                    ed.WriteMessage($"\nWSPro CSV written: {csvPath}");
                    written.Add(csvPath);
                    ed.WriteMessage($"\n  {records.Count} pipes, 30 columns");
                }
                catch (Exception ex)
                {
                    ed.WriteMessage($"\nFailed to write CSV: {ex.Message}");
                    errors.Add($"Failed to write CSV: {ex.Message}");
                }

                // Write EPANET .inp
                string inpPath = Path.Combine(outputFolder, "WSPro_Export.inp");
                try
                {
                    int reservoirs = EpanetWriter.Write(inpPath, records, NetworkReader.DrawingInFeet);
                    if (reservoirs == 0)
                        warnings.Add("The EPANET file has no reservoir, so EPANET cannot run it until you add one. " +
                                     "Reservoirs come from the TYPE column of the WS Pro nodes CSV.");
                    int unfed = EpanetWriter.CountPartsWithoutSource(records);
                    if (reservoirs > 0 && unfed > 0)
                        warnings.Add($"Parts of the network with no reservoir or tank: {unfed}. EPANET may not run the file " +
                                     "until they are joined up, for example by adding the pumps and valves.");
                    ed.WriteMessage($"\nEPANET .inp written: {inpPath}");
                    written.Add(inpPath);
                }
                catch (Exception ex)
                {
                    ed.WriteMessage($"\nFailed to write EPANET: {ex.Message}");
                    errors.Add($"Failed to write EPANET: {ex.Message}");
                }

                ed.WriteMessage($"\nExport complete: {pipeCount} pipes, {fittingCount} fittings.");

                tr.Commit();

                var summary = new List<string> { $"Pipes: {pipeCount}", $"Fittings: {fittingCount}" };
                if (written.Count > 0)
                {
                    summary.Add("\nFiles written:");
                    summary.AddRange(written);
                }
                if (warnings.Count > 0)
                {
                    summary.Add("\nPlease note:");
                    summary.AddRange(warnings);
                    foreach (var warning in warnings)
                        ed.WriteMessage("\n" + warning);
                }
                summary.AddRange(errors);

                string text = string.Join("\n", summary);
                return errors.Count == 0 ? OperationResult.Ok(text) : OperationResult.Fail(text);
            }
        }
    }
}
