using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.AddIn.Ui
{
    internal static class CardForm
    {
        internal sealed class EditValue
        {
            public string Configuration, Name, Value;
            public bool IsNumber;
        }

        public static List<EditValue> Edit(string path, VaultRules rules, CadInfo info, string designer, bool readOnly = false)
        {
            var window = new Window { Title = "Data card | " + VaultPaths.FileName(path), Width = 460, Height = 570,
                ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            new WindowInteropHelper(window).Owner = Ask.Owner;
            if (Ask.Styles != null) window.Resources.MergedDictionaries.Add(Ask.Styles);
            window.SetResourceReference(Control.BackgroundProperty, "Surface");
            var body = new DockPanel { Margin = new Thickness(16) };
            var save = new Button { Content = "Save card", IsDefault = true };
            save.SetResourceReference(FrameworkElement.StyleProperty, "BtnPrimary");
            var cancel = new Button { Content = readOnly ? "Close" : "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
            cancel.SetResourceReference(FrameworkElement.StyleProperty, "BtnSecondary");
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(cancel);
            if (!readOnly) buttons.Children.Add(save);
            DockPanel.SetDock(buttons, Dock.Bottom);
            body.Children.Add(buttons);
            var tabs = new TabControl();
            body.Children.Add(tabs);
            window.Content = body;
            var readers = new List<Func<EditValue>>();
            var checks = new List<Func<string>>();
            var fills = DataCard.Fill(rules, path, info.Properties, designer);
            void Tab(string config, Dictionary<string,string> properties)
            {
                var fields = new StackPanel { Margin = new Thickness(8) };
                var tab = new TabItem { Header = config == "" ? "File" : config,
                    Content = new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
                tabs.Items.Add(tab);
                foreach (var field in rules.Properties.Where(p => p.AppliesTo.Contains(VaultPaths.Kind(path)) &&
                    p.Level == (config == "" ? "file" : "configuration")))
                {
                    properties.TryGetValue(field.Name, out var original);
                    var value = original ?? "";
                    if (!readOnly && config == "" && fills.TryGetValue(field.Name, out var fill)) value = fill;
                    var label = new TextBlock { Text = field.Name + (field.RequiredAtCheckIn ? " (required)" :
                        field.RequiredAtRelease ? " (required for release)" :
                        field.RequiredForReleaseProcess != null ? " (required to release " + field.RequiredForReleaseProcess + ")" : ""),
                        Margin = new Thickness(0, 6, 0, 2) };
                    label.SetResourceReference(FrameworkElement.StyleProperty, "TextLabel");
                    fields.Children.Add(label);
                    Control input;
                    Func<string> read;
                    if (field.Type == "list")
                    {
                        if (!rules.Lists.TryGetValue(field.List, out var choices))
                            throw new Frc6147.Pdm.Core.PdmException("Missing choices for " + field.Name + ".");
                        var combo = new ComboBox { ItemsSource = new[] { "" }.Concat(choices).Append(value).Distinct().ToList(), SelectedItem = value };
                        input = combo;
                        read = () => combo.SelectedItem as string ?? "";
                    }
                    else
                    {
                        var text = new TextBox { Text = value };
                        input = text;
                        read = () => text.Text.Trim();
                    }
                    input.IsEnabled = !readOnly && field.FilledBy == "user";
                    fields.Children.Add(input);
                    checks.Add(() =>
                    {
                        var answer = read();
                        if (field.RequiredAtCheckIn && string.IsNullOrWhiteSpace(answer)) return "Fill in " + field.Name + ".";
                        if (field.Type == "number" && answer.Length > 0 && !decimal.TryParse(answer, out _))
                            return "Enter a number for " + field.Name + ".";
                        return null;
                    });
                    readers.Add(() => read() == (original ?? "") ? null :
                        new EditValue { Configuration = config, Name = field.Name, Value = read(), IsNumber = field.Type == "number" });
                }
            }
            Tab("", info.Properties);
            foreach (var configuration in info.Configurations) Tab(configuration.Name, configuration.Properties);
            save.Click += (s, e) =>
            {
                var issue = checks.Select(check => check()).FirstOrDefault(text => text != null);
                if (issue == null) window.DialogResult = true;
                else MessageBox.Show(window, issue, "Data card");
            };
            return window.ShowDialog() == true ? readers.Select(read => read()).Where(edit => edit != null).ToList() : null;
        }
    }
}
