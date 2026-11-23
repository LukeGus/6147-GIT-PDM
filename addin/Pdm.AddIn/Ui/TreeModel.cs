using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.AddIn.Ui
{
    // One row in the vault tree: a folder or a file.
    internal sealed class Node : INotifyPropertyChanged
    {
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public bool IsFolder { get; set; }
        public int Depth { get; set; }
        public FileStatus Status { get; set; }
        public ObservableCollection<Node> Children { get; } = new ObservableCollection<Node>();
        public Thickness Indent => new Thickness(4 + Depth * 14, 0, 4, 0);

        // Folders roll up: the most important status inside them.
        public StatusKind Kind { get; set; }
        public int Attention { get; set; }

        // Folders show a folder icon unless something inside needs a look; files show their status icon.
        public System.Windows.Media.Geometry IconGeometry =>
            System.Windows.Media.Geometry.Parse(IconData.Paths[IsFolder && Kind == StatusKind.UpToDate ? (IsExpanded ? "folder-open" : "folder") : Theme.ForStatus(Kind).Icon]);

        public System.Windows.Media.Brush IconBrush =>
            Theme.Brush(IsFolder && Kind == StatusKind.UpToDate ? "Muted" : Theme.ForStatus(Kind).Token);

        public string ToolTipText => IsFolder
            ? (Attention == 0 ? Name : Name + ", " + Attention + (Attention == 1 ? " file needs" : " files need") + " a look")
            : Status?.Words ?? "";

        private bool _expanded;
        public bool IsExpanded
        {
            get => _expanded;
            set { if (_expanded == value) return; _expanded = value; Changed(nameof(IsExpanded)); Changed(nameof(IconGeometry)); }
        }

        private bool _selected;
        public bool IsSelected
        {
            get => _selected;
            set { if (_selected == value) return; _selected = value; Changed(nameof(IsSelected)); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void Changed(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));

        public IEnumerable<Node> All()
        {
            yield return this;
            foreach (var c in Children)
                foreach (var x in c.All())
                    yield return x;
        }
    }

    internal static class TreeBuilder
    {
        // Folders that roll up a status, in order of what needs a student's eye first.
        private static readonly StatusKind[] RollUp =
        {
            StatusKind.CheckedOutByMe, StatusKind.WaitingToCheckIn, StatusKind.New, StatusKind.Modified, StatusKind.OutOfDate,
        };

        public static List<Node> Build(VaultStatus st, IEnumerable<string> folders, ISet<string> expanded)
        {
            var root = new Node { IsFolder = true, Depth = -1 };
            var byPath = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase) { [""] = root };

            Node Folder(string path)
            {
                if (byPath.TryGetValue(path, out var n)) return n;
                var parent = Folder(VaultPaths.Folder(path));
                n = new Node
                {
                    Name = VaultPaths.FileName(path), Path = path, IsFolder = true, Depth = parent.Depth + 1,
                    IsExpanded = expanded.Contains(path),
                };
                parent.Children.Add(n);
                byPath[path] = n;
                return n;
            }

            foreach (var f in folders.Where(f => !f.StartsWith(".")).OrderBy(f => f, StringComparer.OrdinalIgnoreCase)) Folder(f);
            foreach (var s in st.Files.Values.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
            {
                var parent = Folder(VaultPaths.Folder(s.Path));
                parent.Children.Add(new Node { Name = s.Name, Path = s.Path, Depth = parent.Depth + 1, Status = s, Kind = s.Kind });
            }
            Sort(root);
            Roll(root);
            return root.Children.ToList();
        }

        private static void Sort(Node n)
        {
            var sorted = n.Children.OrderBy(c => c.IsFolder ? 0 : 1).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
            n.Children.Clear();
            foreach (var c in sorted) { n.Children.Add(c); Sort(c); }
        }

        private static void Roll(Node n)
        {
            if (!n.IsFolder) return;
            foreach (var c in n.Children) Roll(c);
            var kinds = n.Children.Select(c => c.Kind).ToList();
            n.Kind = RollUp.FirstOrDefault(k => kinds.Contains(k));
            if (!RollUp.Contains(n.Kind) || !kinds.Contains(n.Kind)) n.Kind = StatusKind.UpToDate;
            n.Attention = n.Children.Sum(c => c.IsFolder ? c.Attention : (RollUp.Contains(c.Kind) || c.Kind == StatusKind.CheckedOutByOther ? 1 : 0));
        }
    }
}
