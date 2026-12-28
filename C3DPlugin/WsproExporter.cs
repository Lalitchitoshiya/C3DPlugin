#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;

namespace C3DPlugin
{
    /// <summary>
    /// Export orchestrator: reads Civil 3D pressure network and writes WSPro CSV + EPANET .inp.
    /// </summary>
    public static class WsproExporter
    {
        public static OperationResult ExportNetwork(Editor ed, string outputFolder)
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
                var records = NetworkReader.ReadNetwork(ed, tr, out int pipeCount, out int fittingCount, out var exportNodes);

                if (records.Count == 0)
                {
                    ed.WriteMessage("\nNo pipe data to export.");
                    tr.Commit();
                    return OperationResult.Fail("No pressure pipes were found to export. See the command line for details.");
                }

                var written = new List<string>();
                var errors = new List<string>();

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
                    EpanetWriter.Write(inpPath, records);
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
                summary.AddRange(errors);

                string text = string.Join("\n", summary);
                return errors.Count == 0 ? OperationResult.Ok(text) : OperationResult.Fail(text);
            }
        }
    }
}
