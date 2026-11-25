using System;
using System.Collections.Generic;
using System.Globalization;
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
            public bool IsMass;
        }

        private sealed class ProcessLabel : System.Windows.Data.IValueConverter
        {
            public object Convert(object value, Type type, object parameter, CultureInfo culture) =>
                Equals(value, "COTS") ? "Purchased" : value;
            public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) =>
                throw new NotSupportedException();
        }

        private static DataTemplate ProcessTemplate()
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding { Converter = new ProcessLabel() });
            return new DataTemplate { VisualTree = text };
        }

        public static List<EditValue> Edit(string path, VaultRules rules, CadInfo info, string designer, bool readOnly = false, IList<MaterialProfile> materials = null)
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
            var supplierFields = new List<FrameworkElement>();
            var processReaders = new List<Func<string>>();
            void UpdateSuppliers()
            {
                var purchased = processReaders.Any(read => read() == "COTS" || read() == "Purchased") ||
                    (info.Properties.TryGetValue("Process", out var fallback) && (fallback == "COTS" || fallback == "Purchased"));
                foreach (var field in supplierFields) field.Visibility = purchased ? Visibility.Visible : Visibility.Collapsed;
            }
            void Tab(string config, Dictionary<string,string> properties, CadConfiguration cad = null)
            {
                var fields = new StackPanel { Margin = new Thickness(8) };
                var tab = new TabItem { Header = config == "" ? "File" : config,
                    Content = new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
                tabs.Items.Add(tab);
                if (cad != null)
                {
                    string Kg(double mass) => mass.ToString("0.####", CultureInfo.CurrentCulture) + " kg";
                    var mass = cad.Mass.HasValue ? Kg(cad.Mass.Value) + (cad.MeasuredMass ? " (measured)" : " (SOLIDWORKS)") : "Unavailable";
                    fields.Children.Add(new TextBlock { Text = "Mass: " + mass, TextWrapping = TextWrapping.Wrap });
                    if (cad.VolumeCm3.HasValue)
                    {
                        fields.Children.Add(new TextBlock { Text = "Model volume (cm3)", Margin = new Thickness(0, 6, 0, 0) });
                        fields.Children.Add(new TextBox { Text = cad.VolumeCm3.Value.ToString("0.######", CultureInfo.CurrentCulture),
                            IsReadOnly = true, Margin = new Thickness(0, 3, 0, 4) });
                    }
                    if (!readOnly)
                    {
                        fields.Children.Add(new TextBlock { Text = "Measured mass (kg). Leave blank to use SOLIDWORKS." });
                        var old = cad.MeasuredMass ? cad.Mass?.ToString("R", CultureInfo.CurrentCulture) ?? "" : "";
                        var inputMass = new TextBox { Text = old };
                        fields.Children.Add(inputMass);
                        checks.Add(() => string.IsNullOrWhiteSpace(inputMass.Text) ||
                            (double.TryParse(inputMass.Text, out var value) && MaterialCatalog.Positive(value))
                            ? null : "Enter a positive measured mass in kg.");
                        readers.Add(() => inputMass.Text.Trim() == old ? null : new EditValue
                        {
                            Configuration = config, Name = "Mass", IsMass = true,
                            Value = string.IsNullOrWhiteSpace(inputMass.Text) ? null :
                                double.Parse(inputMass.Text, CultureInfo.CurrentCulture).ToString("R", CultureInfo.InvariantCulture)
                        });
                    }
                }
                foreach (var field in rules.Properties.Where(p => p.AppliesTo.Contains(VaultPaths.Kind(path)) &&
                    p.Level == (config == "" ? "file" : "configuration")))
                {
                    properties.TryGetValue(field.Name, out var original);
                    var value = original ?? "";
                    if (field.Name == "Material" && string.IsNullOrWhiteSpace(value)) value = cad?.Material ?? "";
                    var labelName = field.Name == "Description" ? "Name" : field.Name == "Vendor" ? "Supplier" :
                        field.Name == "Vendor PN" ? "Supplier part number" : field.Name;
                    if (!readOnly && config == "" && fills.TryGetValue(field.Name, out var fill)) value = fill;
                    var canEdit = !readOnly && field.FilledBy == "user";
                    var label = new TextBlock { Text = labelName + (field.RequiredAtCheckIn ? " (required)" :
                        field.RequiredAtRelease ? " (required for release)" :
                        field.RequiredForReleaseProcess != null ? " (required for purchased parts)" : ""),
                        Margin = new Thickness(0, 6, 0, 2) };
                    label.SetResourceReference(FrameworkElement.StyleProperty, "TextLabel");
                    fields.Children.Add(label);
                    Control input;
                    Func<string> read;
                    if (field.Type == "list")
                    {
                        if (!rules.Lists.TryGetValue(field.List, out var choices))
                            throw new Frc6147.Pdm.Core.PdmException("Missing choices for " + field.Name + ".");
                        if (field.Name == "Material" && materials?.Count > 0) choices = materials.Select(m => m.Name).ToList();
                        var combo = new ComboBox { ItemsSource = new[] { "" }.Concat(choices).Append(value).Distinct().ToList(), SelectedItem = value };
                        if (field.Name == "Process")
                        {
                            combo.ItemTemplate = ProcessTemplate();
                            processReaders.Add(() => combo.SelectedItem as string ?? "");
                            combo.SelectionChanged += (sender, args) => UpdateSuppliers();
                        }
                        input = combo;
                        read = () => combo.SelectedItem as string ?? "";
                    }
                    else
                    {
                        var text = new TextBox { Text = value, IsReadOnly = !canEdit };
                        if (field.Name == "Notes")
                        {
                            text.AcceptsReturn = true;
                            text.TextWrapping = TextWrapping.Wrap;
                            text.MinHeight = 56;
                        }
                        input = text;
                        read = () => text.Text.Trim();
                    }
                    if (input is ComboBox) input.IsEnabled = canEdit;
                    fields.Children.Add(input);
                    if (field.Name == "Vendor" || field.Name == "Vendor PN") { supplierFields.Add(label); supplierFields.Add(input); }
                    checks.Add(() =>
                    {
                        var answer = read();
                        if (field.RequiredAtCheckIn && canEdit && string.IsNullOrWhiteSpace(answer) && answer != value)
                            return "Fill in " + field.Name + ".";
                        if (field.Type == "number" && answer.Length > 0 && !decimal.TryParse(answer, out _))
                            return "Enter a number for " + field.Name + ".";
                        return null;
                    });
                    var unchanged = field.Name == "Material" ? value : original ?? "";
                    readers.Add(() => read() == unchanged ? null :
                        new EditValue { Configuration = config, Name = field.Name, Value = read(), IsNumber = field.Type == "number" });
                }
            }
            Tab("", info.Properties);
            foreach (var configuration in info.Configurations) Tab(configuration.Name, configuration.Properties, configuration);
            UpdateSuppliers();
            if (info.Configurations.Count == 1) tabs.SelectedIndex = 1;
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
