#nullable disable
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace C3DPlugin
{
    /// <summary>Asks which pressure network to use when the drawing has more than one.</summary>
    internal static class NetworkPicker
    {
        /// <summary>
        /// Returns false if the user cancels. A null ID means there is no network yet, or that the
        /// user chose to create a new one.
        /// </summary>
        public static bool TryPick(Document doc, string question, bool offerNew, bool useDialogs, out ObjectId networkId)
        {
            networkId = ObjectId.Null;

            var choices = new List<(ObjectId Id, string Text)>();
            using (var tr = doc.TransactionManager.StartTransaction())
            {
                foreach (var n in NetworkReader.GetNetworks(tr))
                    choices.Add((n.Id, $"{n.Name} ({n.PipeCount} pipes)"));
                tr.Commit();
            }

            if (choices.Count == 0) return true;
            if (choices.Count == 1) { networkId = choices[0].Id; return true; }
            if (offerNew) choices.Add((ObjectId.Null, "Create a new network"));

            int index = useDialogs
                ? AskInWindow(question, choices.Select(c => c.Text).ToList())
                : AskOnCommandLine(doc.Editor, question, choices.Select(c => c.Text).ToList());
            if (index < 0) return false;
            networkId = choices[index].Id;
            return true;
        }

        private static int AskOnCommandLine(Editor ed, string question, List<string> choices)
        {
            for (int i = 0; i < choices.Count; i++)
                ed.WriteMessage($"\n  {i + 1}. {choices[i]}");
            var res = ed.GetInteger(new PromptIntegerOptions($"\n{question} Enter a number: ")
            {
                LowerLimit = 1, UpperLimit = choices.Count, AllowNone = false
            });
            return res.Status == PromptStatus.OK ? res.Value - 1 : -1;
        }

        private static int AskInWindow(string question, List<string> choices)
        {
            var window = new Window
            {
                Title = "WS Pro", Width = 420, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
            };
            var list = new ListBox { ItemsSource = choices, SelectedIndex = 0, MaxHeight = 240, Margin = new Thickness(0, 8, 0, 12) };
            var ok = new Button { Content = "OK", IsDefault = true, Width = 80, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80 };
            ok.Click += (_, _) => window.DialogResult = true;
            list.MouseDoubleClick += (_, _) => window.DialogResult = true;

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(list);
            panel.Children.Add(buttons);
            window.Content = panel;

            return AcadApp.ShowModalWindow(window) == true ? list.SelectedIndex : -1;
        }
    }
}
