using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace PlugHub.ShenzhenParameters
{
    public sealed partial class ClassificationWindow : Window
    {
        private readonly StandardNode[] _nodes;
        private readonly IReadOnlyCollection<StandardNode> _candidates;
        private readonly string? _ancestor;

        internal ClassificationWindow(IEnumerable<StandardNode> nodes, string modelType, StandardNode? selected,
            IReadOnlyCollection<StandardNode> candidates, string? ancestor)
        {
            _nodes = nodes.ToArray();
            _candidates = candidates;
            _ancestor = ancestor;
            InitializeComponent();
            WindowTheme.Apply(this);
            Title = "修正分类 · " + modelType;
            Render(selected ?? candidates.FirstOrDefault());
        }

        internal StandardNode? Selection { get; private set; }

        private void SearchChanged(object sender, TextChangedEventArgs e)
        {
            if (IsLoaded)
                Render();
        }

        private void Render(StandardNode? selected = null)
        {
            string query = SearchBox.Text.Trim();
            var lookup = _nodes.ToLookup(node => node.Parent ?? "");
            ClassificationTree.Items.Clear();
            foreach (var node in _ancestor == null ? lookup[""] : _nodes.Where(node => node.Name == _ancestor))
            {
                var branch = Build(node);
                if (branch != null)
                    ClassificationTree.Items.Add(branch);
            }
            UpdateSelection();

            bool ContainsQuery(string? value) => value?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

            TreeViewItem? Build(StandardNode node)
            {
                var children = lookup[node.Name].Select(Build).OfType<TreeViewItem>().ToArray();
                bool matches = (node.IsIfcLabel || node.Attrs.Length > 0) &&
                    (query.Length == 0 || ContainsQuery(node.Name) ||
                    node.Aliases?.Any(ContainsQuery) == true);
                if (!matches && children.Length == 0)
                    return null;
                var branch = new TreeViewItem
                {
                    Header = node.Name + (_candidates.Contains(node) ? " · 候选" : ""),
                    Tag = matches ? node : null,
                    IsExpanded = query.Length > 0 || children.Any(child => child.IsSelected || child.IsExpanded),
                    IsSelected = matches && node == selected
                };
                foreach (var child in children)
                    branch.Items.Add(child);
                return branch;
            }
        }

        private void SelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e) => UpdateSelection();

        private void UpdateSelection()
        {
            var node = (ClassificationTree.SelectedItem as TreeViewItem)?.Tag as StandardNode;
            ApplyButton.IsEnabled = node != null;
            Details.Text = node != null ? $"{node.Attrs.Length} 项属性" +
                (node.IsIfcLabel ? " · 可写入标识" : node.IdentifierRequired ? " · 标识仍需选择具体标签" : "") :
                ClassificationTree.Items.Count == 0 ? "没有符合搜索条件的规则分类。" : "";
        }

        private void Apply(object sender, RoutedEventArgs e)
        {
            Selection = (ClassificationTree.SelectedItem as TreeViewItem)?.Tag as StandardNode;
            if (Selection != null)
                DialogResult = true;
        }
    }
}
