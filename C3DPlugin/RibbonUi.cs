using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Windows;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

// Needed because GenerateAssemblyInfo is off in the project file.
[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

namespace C3DPlugin
{
    /// <summary>
    /// Adds the "WS Pro" tab, with Import and Export buttons, to the Civil 3D ribbon.
    /// </summary>
    internal static class RibbonUi
    {
        private const string TabId = "C3DPLUGIN_WSPRO_TAB";
        private static bool _idleHooked;

        public static void Start()
        {
            AcadApp.SystemVariableChanged += OnSystemVariableChanged;
            CreateWhenIdle();
        }

        public static void Stop()
        {
            AcadApp.SystemVariableChanged -= OnSystemVariableChanged;
            UnhookIdle();
        }

        // Switching workspace rebuilds the ribbon and drops tabs added at runtime.
        private static void OnSystemVariableChanged(object sender,
            Autodesk.AutoCAD.ApplicationServices.SystemVariableChangedEventArgs e)
        {
            if (string.Equals(e.Name, "WSCURRENT", StringComparison.OrdinalIgnoreCase))
                CreateWhenIdle();
        }

        private static void CreateWhenIdle()
        {
            if (_idleHooked) return;
            _idleHooked = true;
            AcadApp.Idle += OnIdle;
        }

        private static void UnhookIdle()
        {
            if (!_idleHooked) return;
            _idleHooked = false;
            AcadApp.Idle -= OnIdle;
        }

        private static void OnIdle(object? sender, EventArgs e)
        {
            // The ribbon does not exist yet if the plugin loads during startup; keep waiting.
            var ribbon = ComponentManager.Ribbon;
            if (ribbon == null) return;

            UnhookIdle();
            try
            {
                if (ribbon.FindTab(TabId) == null)
                    ribbon.Tabs.Add(BuildTab());
            }
            catch (Exception ex)
            {
                AcadApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage(
                    $"\nWS Pro ribbon tab could not be created: {ex.Message}");
            }
        }

        private static RibbonTab BuildTab()
        {
            var source = new RibbonPanelSource { Title = "Pressure Network" };
            source.Items.Add(BuildButton(
                "Import\nCSV", MyCommands.ImportDialogCommand,
                "Select two CSV files from WS Pro: nodes, then pipes. Includes simulation results.",
                Colors.SeaGreen, pointsDown: true));
            source.Items.Add(BuildButton(
                "Import\nINP", MyCommands.ImportEpanetDialogCommand,
                "Select one EPANET .inp file. It has the network only, without simulation results.",
                Colors.DarkOrange, pointsDown: true));
            source.Items.Add(BuildButton(
                "Export\nCSV + INP", MyCommands.ExportDialogCommand,
                "Writes two files from this drawing's pressure network: a CSV for WS Pro and an .inp for EPANET.",
                Colors.DodgerBlue, pointsDown: false));

            var tab = new RibbonTab { Id = TabId, Title = "WS Pro" };
            tab.Panels.Add(new RibbonPanel { Source = source });
            return tab;
        }

        private static RibbonButton BuildButton(
            string text, string command, string description, Color color, bool pointsDown)
        {
            return new RibbonButton
            {
                Id = "C3DPLUGIN_" + command,
                Text = text,
                ShowText = true,
                ShowImage = true,
                Size = RibbonItemSize.Large,
                Orientation = Orientation.Vertical,
                LargeImage = DrawArrow(32, color, pointsDown),
                Image = DrawArrow(16, color, pointsDown),
                CommandHandler = new RunCommand(command),
                ToolTip = new RibbonToolTip
                {
                    Title = text.Replace('\n', ' '),
                    Content = description,
                    Command = command
                }
            };
        }

        /// <summary>Arrow above a tray: down for import, up for export.</summary>
        private static ImageSource DrawArrow(int size, Color color, bool pointsDown)
        {
            var arrow = Geometry.Parse(pointsDown
                ? "M13,3 H19 V13 H25 L16,23 L7,13 H13 Z"
                : "M13,23 H19 V13 H25 L16,3 L7,13 H13 Z");
            var tray = Geometry.Parse("M4,21 V28 H28 V21");
            var brush = new SolidColorBrush(color);

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
                dc.DrawGeometry(brush, null, arrow);
                dc.DrawGeometry(null, new Pen(Brushes.Gray, 3), tray);
                dc.Pop();
            }

            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        /// <summary>Runs a plugin command in the active drawing, cancelling any command in progress.</summary>
        private sealed class RunCommand(string command) : ICommand
        {
            public event EventHandler? CanExecuteChanged { add { } remove { } }

            public bool CanExecute(object? parameter) => true;

            public void Execute(object? parameter)
            {
                var doc = AcadApp.DocumentManager.MdiActiveDocument;
                if (doc == null)
                {
                    AcadApp.ShowAlertDialog("Open a drawing first.");
                    return;
                }
                doc.SendStringToExecute($"\u0003\u0003{command} ", true, false, true);
            }
        }
    }
}
