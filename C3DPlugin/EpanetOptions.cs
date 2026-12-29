#nullable disable
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.AutoCAD.EditorInput;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace C3DPlugin
{
    /// <summary>Asks for what Civil 3D needs but an EPANET file does not contain, and applies it to the network.</summary>
    internal static class EpanetOptions
    {
        private const string AnyMaterial = "Any (choose by size only)";
        private static readonly string[] Materials = { AnyMaterial, "DI", "PVC", "PE", "Steel", "Concrete", "CI" };

        /// <summary>Returns false if the user cancels.</summary>
        public static bool TryAsk(Editor ed, NetworkFile file, List<string> missingSizes, bool useDialogs)
        {
            string material = AnyMaterial;
            double depth = 0;
            bool nearest = false;
            string unit = NetworkReader.DrawingInFeet ? "feet" : "metres";

            bool answered = useDialogs
                ? AskInWindow(file, missingSizes, unit, ref material, ref depth, ref nearest)
                : AskOnCommandLine(ed, missingSizes, unit, ref material, ref depth, ref nearest);
            if (!answered) return false;

            file.Apply(material == AnyMaterial ? "" : material, depth, nearest);
            return true;
        }

        private static string MissingText(List<string> sizes) =>
            $"The parts list does not have these sizes: {string.Join(", ", sizes)}.";

        private static bool AskOnCommandLine(Editor ed, List<string> missingSizes, string unit,
            ref string material, ref double depth, ref bool nearest)
        {
            var materialOptions = new PromptKeywordOptions("\nPipe material") { AllowNone = true };
            materialOptions.Keywords.Add("Any");
            foreach (string name in Materials.Skip(1)) materialOptions.Keywords.Add(name);
            materialOptions.Keywords.Default = "Any";
            var materialResult = ed.GetKeywords(materialOptions);
            if (materialResult.Status != PromptStatus.OK) return false;
            if (materialResult.StringResult != "Any") material = materialResult.StringResult;

            var depthResult = ed.GetDouble(new PromptDoubleOptions($"\nDepth of the pipe centre below the EPANET elevation, in {unit}")
            {
                DefaultValue = 0, UseDefaultValue = true, AllowNegative = false
            });
            if (depthResult.Status != PromptStatus.OK) return false;
            depth = depthResult.Value;

            if (missingSizes.Count == 0) return true;
            ed.WriteMessage("\n" + MissingText(missingSizes));
            var nearestOptions = new PromptKeywordOptions("\nDraw them with the nearest size (No skips them)") { AllowNone = true };
            nearestOptions.Keywords.Add("Yes");
            nearestOptions.Keywords.Add("No");
            nearestOptions.Keywords.Default = "Yes";
            var nearestResult = ed.GetKeywords(nearestOptions);
            if (nearestResult.Status != PromptStatus.OK) return false;
            nearest = nearestResult.StringResult == "Yes";
            return true;
        }

        private static bool AskInWindow(NetworkFile file, List<string> missingSizes, string unit,
            ref string material, ref double depth, ref bool nearest)
        {
            var window = new Window
            {
                Title = "Import EPANET file", Width = 460, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
            };
            var panel = new StackPanel { Margin = new Thickness(16) };
            TextBlock AddText(string text, double top = 0)
            {
                var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 4) };
                panel.Children.Add(block);
                return block;
            }

            AddText($"{file.NetworkName}: {file.Nodes.Count} nodes, {file.Pipes.Count} pipes").FontWeight = FontWeights.Bold;
            foreach (string note in file.Notes) AddText("- " + note + ".");

            AddText("Pipe material (EPANET files do not include it):", 12);
            var materialBox = new ComboBox { ItemsSource = Materials, SelectedIndex = 0 };
            panel.Children.Add(materialBox);

            AddText($"Depth of the pipe centre below the EPANET elevation, in {unit}. Use this if the elevations are ground level:", 12);
            var depthBox = new TextBox { Text = "0", Width = 100, HorizontalAlignment = HorizontalAlignment.Left };
            panel.Children.Add(depthBox);

            var nearestBox = new CheckBox { Content = "Draw them with the nearest size. If not ticked, they are skipped.", IsChecked = true };
            if (missingSizes.Count > 0)
            {
                AddText(MissingText(missingSizes), 12);
                panel.Children.Add(nearestBox);
            }

            var ok = new Button { Content = "Import", IsDefault = true, Width = 80, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80 };
            double typedDepth = 0;
            ok.Click += (_, _) =>
            {
                string text = depthBox.Text.Trim();
                if ((double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out typedDepth) ||
                     double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out typedDepth)) &&
                    double.IsFinite(typedDepth) && typedDepth >= 0)
                    window.DialogResult = true;
                else
                {
                    MessageBox.Show(window, "Enter the depth as a number, 0 or more.", window.Title);
                    depthBox.Focus();
                }
            };
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0)
            };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            window.Content = panel;

            if (AcadApp.ShowModalWindow(window) != true) return false;
            material = (string)materialBox.SelectedItem;
            depth = typedDepth;
            nearest = missingSizes.Count > 0 && nearestBox.IsChecked == true;
            return true;
        }
    }
}
