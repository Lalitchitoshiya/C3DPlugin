
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(C3DPlugin.MyCommands))]
[assembly: ExtensionApplication(typeof(C3DPlugin.PluginExtension))]

namespace C3DPlugin
{
    public class MyCommands
    {
        [CommandMethod("MyGroup", "MyCommand", "MyCommandLocal", CommandFlags.Modal)]
        public void MyCommand() // This method can have any name
        {
            // Put your command code here
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Autodesk.AutoCAD.EditorInput.Editor ed;
            if (doc != null)
            {
                ed = doc.Editor;
                ed.WriteMessage("Hello, this is your first command.");

            }
        }

        // Modal Command with pickfirst selection
        [CommandMethod("MyGroup", "MyPickFirst", "MyPickFirstLocal", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void MyPickFirst() // This method can have any name
        {
            PromptSelectionResult result = AcadApp.DocumentManager.MdiActiveDocument.Editor.GetSelection();
            if (result.Status == PromptStatus.OK)
            {
                // There are selected entities
                // Put your command using pickfirst set code here
            }
            else
            {
                // There are no selected entities
                // Put your command code here
            }
        }

        // Application Session Command with localized name
        [CommandMethod("MyGroup", "MySessionCmd", "MySessionCmdLocal", CommandFlags.Modal | CommandFlags.Session)]
        public void MySessionCmd() // This method can have any name
        {
            // Put your command code here
        }

        // LispFunction is similar to CommandMethod but it creates a lisp 
        // callable function. Many return types are supported not just string
        // or integer.
        [LispFunction("MyLispFunction", "MyLispFunctionLocal")]
        public int MyLispFunction(ResultBuffer args) // This method can have any name
        {
            // Put your command code here

            // Return a value to the AutoCAD Lisp Interpreter
            return 1;
        }

        // Typed commands follow FILEDIA so scripts can answer on the command line.
        [CommandMethod("WSPro", "WSPRO_IMPORT_PRESSURE", CommandFlags.Modal)]
        public void WsproImportPressure() => RunImport(DialogsEnabled);

        [CommandMethod("WSPro", "WSPRO_EXPORT_PRESSURE", CommandFlags.Modal)]
        public void WsproExportPressure() => RunExport(DialogsEnabled);

        [CommandMethod("WSPro", "WSPRO_IMPORT_EPANET", CommandFlags.Modal)]
        public void WsproImportEpanet() => RunEpanetImport(DialogsEnabled);

        // Ribbon buttons always use dialogs, whatever FILEDIA is set to.
        [CommandMethod("WSPro", ImportDialogCommand, CommandFlags.Modal)]
        public void WsproImportPressureDialog() => RunImport(useDialogs: true);

        [CommandMethod("WSPro", ImportEpanetDialogCommand, CommandFlags.Modal)]
        public void WsproImportEpanetDialog() => RunEpanetImport(useDialogs: true);

        [CommandMethod("WSPro", ExportDialogCommand, CommandFlags.Modal)]
        public void WsproExportPressureDialog() => RunExport(useDialogs: true);

        internal const string ImportDialogCommand = "WSPRO_IMPORT_PRESSURE_DLG";
        internal const string ImportEpanetDialogCommand = "WSPRO_IMPORT_EPANET_DLG";
        internal const string ExportDialogCommand = "WSPRO_EXPORT_PRESSURE_DLG";

        private static void RunImport(bool useDialogs)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;

            Editor ed = doc.Editor;

            string? nodesCsv = PickFile(ed, "Import step 1 of 2: select the WS Pro NODES CSV", CsvFilter, useDialogs);
            if (nodesCsv == null)
                return;

            string? pipesCsv = PickFile(ed, "Import step 2 of 2: select the WS Pro PIPES CSV", CsvFilter, useDialogs);
            if (pipesCsv == null)
                return;

            if (!NetworkPicker.TryPick(doc, "Which pressure network should be updated?", offerNew: true, useDialogs, out ObjectId networkId))
                return;

            ShowResult("Import", WsproImporter.ImportNetwork(ed, nodesCsv, pipesCsv, networkId), useDialogs);
        }

        private static void RunEpanetImport(bool useDialogs)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;

            Editor ed = doc.Editor;

            string? path = PickFile(ed, "Select the EPANET .inp file", EpanetFilter, useDialogs);
            if (path == null)
                return;

            NetworkFile file;
            try
            {
                file = EpanetReader.Read(path, NetworkReader.DrawingInFeet);
                if (file.Pipes.Count == 0)
                    throw new System.IO.InvalidDataException("The file has no pipes.");
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\nThe EPANET file could not be read: {ex.Message}");
                ShowResult("Import", OperationResult.Fail($"The EPANET file could not be read: {ex.Message}"), useDialogs);
                return;
            }

            if (!NetworkPicker.TryPick(doc, "Which pressure network should be updated?", offerNew: true, useDialogs, out ObjectId networkId))
                return;

            if (!EpanetOptions.TryAsk(ed, file, WsproImporter.FindMissingSizes(ed, file, networkId), useDialogs))
                return;

            ShowResult("Import", WsproImporter.ImportNetwork(ed, file, networkId), useDialogs);
        }

        [CommandMethod("WSPro", "WSPRO_DIAG_PRESSURE", CommandFlags.Modal)]
        public void WsproDiagPressure()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;

            Editor ed = doc.Editor;
            WsproImporter.DiagnosePressureApi(ed);
        }

        private static void RunExport(bool useDialogs)
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;

            Editor ed = doc.Editor;

            if (!NetworkPicker.TryPick(doc, "Which pressure network should be exported?", offerNew: false, useDialogs, out ObjectId networkId))
                return;

            string? outputFolder = PickOutputFolder(doc, ed, useDialogs);
            if (outputFolder == null)
                return;

            ShowResult("Export", WsproExporter.ExportNetwork(ed, outputFolder, networkId), useDialogs);
        }

        // FILEDIA = 0 means file dialogs are off (scripts), so stay on the command line.
        private static bool DialogsEnabled =>
            Convert.ToInt32(AcadApp.GetSystemVariable("FILEDIA")) != 0;

        private const string CsvFilter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*";
        private const string EpanetFilter = "EPANET files (*.inp)|*.inp|All files (*.*)|*.*";

        private static string? PickFile(Editor ed, string title, string filter, bool useDialogs)
        {
            if (useDialogs)
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter };
                return dialog.ShowDialog() == true ? dialog.FileName : null;
            }

            var options = new PromptOpenFileOptions("\n" + title)
            {
                DialogCaption = title,
                Filter = filter
            };
            var res = ed.GetFileNameForOpen(options);
            return res.Status == PromptStatus.OK ? res.StringResult : null;
        }

        private static string? PickOutputFolder(Document doc, Editor ed, bool useDialogs)
        {
            // An unsaved drawing has no folder.
            string? drawingFolder = System.IO.Path.GetDirectoryName(doc.Name);

            if (useDialogs)
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Export: select the output folder" };
                if (!string.IsNullOrEmpty(drawingFolder))
                    dialog.InitialDirectory = drawingFolder;
                return dialog.ShowDialog() == true ? dialog.FolderName : null;
            }

            var options = new PromptStringOptions(
                "\nEnter output folder path (or press Enter for drawing folder): ") { AllowSpaces = true };
            var res = ed.GetString(options);
            if (res.Status != PromptStatus.OK && res.Status != PromptStatus.None)
                return null;
            if (!string.IsNullOrWhiteSpace(res.StringResult))
                return res.StringResult;
            return string.IsNullOrEmpty(drawingFolder) ? System.IO.Path.GetTempPath() : drawingFolder;
        }

        private static void ShowResult(string operation, OperationResult result, bool useDialogs)
        {
            if (!useDialogs)
                return; // Details are already on the command line.

            string heading = result.Success ? $"{operation} finished." : $"{operation} did not complete.";
            AcadApp.ShowAlertDialog($"{heading}\n\n{result.Message}");
        }

        [CommandMethod("WSPro", "WSPRO_DIAG_PARTS", CommandFlags.Modal)]
        public void WsproDiagParts()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;

            Editor ed = doc.Editor;
            WsproImporter.DiagnosePartsList(ed);
        }
    }
}
