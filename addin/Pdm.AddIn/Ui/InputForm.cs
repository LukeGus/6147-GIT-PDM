using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace Frc6147.Pdm.AddIn.Ui
{
    internal sealed class InputForm
    {
        private readonly Window _window;
        private readonly StackPanel _fields = new StackPanel { Margin = new Thickness(16) };

        public InputForm(string title)
        {
            _window = new Window { Title = title, Width = 400, SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = _fields, ShowInTaskbar = false };
            new WindowInteropHelper(_window).Owner = Ask.Owner;
            if (Ask.Styles != null) _window.Resources.MergedDictionaries.Add(Ask.Styles);
            _window.SetResourceReference(Control.BackgroundProperty, "Surface");
        }

        private void Field(string name, Control control)
        {
            var label = new Label { Content = name, Target = control };
            label.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding(nameof(UIElement.Visibility)) { Source = control });
            label.SetResourceReference(Control.ForegroundProperty, "Text");
            _fields.Children.Add(label);
            _fields.Children.Add(control);
        }

        public ComboBox Choice(string name, IEnumerable<string> choices)
        {
            var box = new ComboBox { ItemsSource = choices, SelectedIndex = 0 };
            Field(name, box);
            return box;
        }

        public ComboBox Editable(string name, IEnumerable<string> choices, string value = "")
        {
            var box = new ComboBox { ItemsSource = choices, IsEditable = true, Text = value };
            Field(name, box);
            return box;
        }

        public void Note(string text)
        {
            var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _fields.Children.Add(note);
        }

        // A path box with a Browse button. Files dropped on the window land here too.
        public TextBox FilePick(string name, string filter)
        {
            var box = new TextBox();
            var browse = new Button { Content = "Browse", Margin = new Thickness(8, 0, 0, 0) };
            browse.SetResourceReference(FrameworkElement.StyleProperty, "BtnSecondary");
            browse.Click += (s, e) =>
            {
                var picker = new Microsoft.Win32.OpenFileDialog { Filter = filter, CheckFileExists = true };
                if (picker.ShowDialog(_window) == true) box.Text = picker.FileName;
            };
            var row = new DockPanel();
            DockPanel.SetDock(browse, Dock.Right);
            row.Children.Add(browse);
            row.Children.Add(box);
            var label = new Label { Content = name, Target = box };
            label.SetResourceReference(Control.ForegroundProperty, "Text");
            _fields.Children.Add(label);
            _fields.Children.Add(row);
            _window.AllowDrop = true;
            _window.Drop += (s, e) =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) box.Text = files[0];
            };
            return box;
        }

        public TextBox Text(string name, string value = "")
        {
            var box = new TextBox { Text = value };
            Field(name, box);
            return box;
        }

        public ListBox Multiple(string name, IEnumerable<string> values)
        {
            var list = new ListBox { ItemsSource = values, SelectionMode = SelectionMode.Multiple, MaxHeight = 230 };
            Field(name, list);
            return list;
        }

        public bool Show(string action, Func<string> validate = null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0) };
            var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
            cancel.SetResourceReference(FrameworkElement.StyleProperty, "BtnSecondary");
            var ok = new Button { Content = action, IsDefault = true };
            ok.SetResourceReference(FrameworkElement.StyleProperty, "BtnPrimary");
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
                Visibility = Visibility.Collapsed };
            error.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            if (validate != null) _fields.Children.Add(error);
            ok.Click += (s, e) =>
            {
                var issue = validate?.Invoke();
                if (string.IsNullOrEmpty(issue)) _window.DialogResult = true;
                else { error.Text = issue; error.Visibility = Visibility.Visible; }
            };
            row.Children.Add(cancel);
            row.Children.Add(ok);
            _fields.Children.Add(row);
            return _window.ShowDialog() == true;
        }
    }
}
