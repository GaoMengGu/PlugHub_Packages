using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PlugHub.ShenzhenParameters
{
    internal sealed class ClassificationForm : Form
    {
        private readonly StandardNode[] _nodes;
        private readonly TextBox _search = new TextBox { Dock = DockStyle.Fill, AccessibleName = "搜索分类" };
        private readonly TreeView _tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, AccessibleName = "标准分类树" };
        private readonly Button _apply = new Button { Text = "应用到构件", AutoSize = true, Enabled = false };
        private readonly Label _details = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };

        internal ClassificationForm(IEnumerable<StandardNode> nodes, string modelType, StandardNode? selected,
            IReadOnlyCollection<StandardNode> candidates)
        {
            _nodes = nodes.ToArray();
            Text = "修正分类 · " + modelType;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(580, 530);
            MinimumSize = new Size(410, 380);
            AutoScaleMode = AutoScaleMode.Dpi;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            Controls.Add(layout);
            layout.Controls.Add(new Label { Text = "按分类名称、同义词或编码搜索", AutoSize = true }, 0, 0);
            layout.Controls.Add(_search, 0, 1);
            layout.Controls.Add(_tree, 0, 2);
            layout.Controls.Add(_details, 0, 3);
            var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            footer.Controls.Add(_apply);
            footer.Controls.Add(cancel);
            layout.Controls.Add(footer, 0, 4);
            CancelButton = cancel;
            AcceptButton = _apply;
            _search.TextChanged += (_, __) => Render();
            _tree.AfterSelect += (_, __) => UpdateSelection();
            _apply.Click += (_, __) =>
            {
                Selection = _tree.SelectedNode?.Tag as StandardNode;
                if (Selection != null)
                    DialogResult = DialogResult.OK;
            };

            if (selected == null && candidates.Count == 0)
            {
                var terms = modelType.Split(new[] { ' ', '-', '_', '/', '×', '（', '(' }, StringSplitOptions.RemoveEmptyEntries)
                    .Where(term => term.Length >= 2).ToArray();
                _search.Text = terms.FirstOrDefault(term => _nodes.Any(node => node.Name.Contains(term))) ?? "";
            }
            Render(selected ?? candidates.FirstOrDefault(), candidates);
        }

        internal StandardNode? Selection { get; private set; }

        private void Render(StandardNode? selected = null, IReadOnlyCollection<StandardNode>? candidates = null)
        {
            string query = _search.Text.Trim();
            var lookup = _nodes.ToLookup(node => node.Parent ?? "");
            var matches = new HashSet<string>(_nodes.Where(node => query.Length == 0 || node.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                node.Code?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                node.Aliases?.Any(alias => alias != null && alias.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) == true)
                .Select(node => node.Name), StringComparer.Ordinal);

            TreeNode? selectedTree = null;
            _tree.BeginUpdate();
            _tree.Nodes.Clear();
            foreach (var node in lookup[""])
            {
                var branch = Build(node);
                if (branch != null)
                    _tree.Nodes.Add(branch);
            }
            _tree.EndUpdate();
            if (selectedTree != null)
            {
                _tree.SelectedNode = selectedTree;
                selectedTree.EnsureVisible();
            }
            _details.Text = matches.Count == 0 ? "没有符合搜索条件的分类。" : $"符合搜索条件的分类 {matches.Count} 个。";
            UpdateSelection();

            TreeNode? Build(StandardNode node)
            {
                var children = lookup[node.Name].Select(Build).OfType<TreeNode>().ToArray();
                if (!matches.Contains(node.Name) && children.Length == 0)
                    return null;
                var branch = new TreeNode(node.Name + (candidates?.Contains(node) == true ? " · 候选" : "")) { Tag = node };
                branch.Nodes.AddRange(children);
                if (query.Length > 0)
                    branch.Expand();
                if (node == selected)
                    selectedTree = branch;
                return branch;
            }
        }

        private void UpdateSelection()
        {
            _apply.Enabled = _tree.SelectedNode?.Tag is StandardNode;
            if (_tree.SelectedNode?.Tag is StandardNode node)
                _details.Text = node.Identifier + " · " + (string.IsNullOrWhiteSpace(node.Code) ? "缺少分类编码" : node.Code) +
                    $" · {node.Attrs.Length} 项属性";
        }
    }
}
