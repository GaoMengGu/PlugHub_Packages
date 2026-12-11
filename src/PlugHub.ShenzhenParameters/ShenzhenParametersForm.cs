using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PlugHub.ShenzhenParameters
{
    internal sealed class ShenzhenParametersForm : Form
    {
        private readonly ShenzhenStandard _standard;
        private readonly RevitParameters _parameters;
        private readonly List<ModelItem> _model;
        private readonly TreeView _tree = new TreeView { CheckBoxes = true, Dock = DockStyle.Fill, HideSelection = false, ShowNodeToolTips = true };
        private readonly DataGridView _grid = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, RowHeadersVisible = false, BackgroundColor = Color.White,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false
        };
        private readonly Label _summary = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
        private readonly Label _status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
        private readonly ProgressBar _progress = new ProgressBar { Dock = DockStyle.Fill };
        private readonly ComboBox _major = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 136, AccessibleName = "专业" };
        private readonly Button _correct = new Button { Text = "修正分类…", AutoSize = true };
        private readonly Button _fill = new Button { Text = "批量填写", AutoSize = true };
        private readonly Button _assign = new Button { Text = "智能赋参", AutoSize = true, BackColor = Color.FromArgb(37, 88, 185), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        private readonly Dictionary<ModelItem, TreeNode> _leaves = new Dictionary<ModelItem, TreeNode>();
        private bool _updatingChecks;
        private bool _busy;
        private bool _ready;

        internal ShenzhenParametersForm(ShenzhenStandard standard, RevitParameters parameters, List<ModelItem> model, bool selected)
        {
            _standard = standard;
            _parameters = parameters;
            _model = model;
            Text = "深圳智能赋参";
            Font = new Font("Microsoft YaHei UI", 9F);
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(1130, 680);
            MinimumSize = new Size(880, 530);
            MinimizeBox = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            KeyPreview = true;
            KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape && !_busy) Close(); };
            FormClosing += (_, e) => e.Cancel = _busy;

            var frame = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            Controls.Add(frame);
            frame.Controls.Add(new Label
            {
                Text = standard.Name, ForeColor = SystemColors.GrayText, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft
            }, 0, 0);

            var split = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 6 };
            frame.Controls.Add(split, 0, 1);
            split.Panel1.Controls.Add(_tree);
            split.Panel1.Controls.Add(new Label
            {
                Dock = DockStyle.Top, Height = 25, TextAlign = ContentAlignment.MiddleLeft,
                Text = "构件模型树   ·   勾选写入范围"
            });
            var preview = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            preview.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
            preview.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            split.Panel2.Controls.Add(preview);
            var tools = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _summary.TextAlign = ContentAlignment.MiddleLeft;
            tools.Controls.Add(_summary, 0, 0);
            tools.Controls.Add(_correct, 1, 0);
            preview.Controls.Add(tools, 0, 0);
            preview.Controls.Add(_grid, 0, 1);
            foreach (var column in new[]
            {
                (Title: "属性名", Weight: 123), (Title: "值类型", Weight: 84), (Title: "单位", Weight: 44),
                (Title: "映射 Revit 参数", Weight: 107), (Title: "值", Weight: 100),
                (Title: "检查要求", Weight: 105), (Title: "状态", Weight: 116)
            })
                _grid.Columns[_grid.Columns.Add(column.Title, column.Title)].FillWeight = column.Weight;
            _grid.AccessibleName = "标准属性预览";
            _tree.AccessibleName = "构件模型树";
            _status.TextAlign = ContentAlignment.MiddleLeft;
            frame.Controls.Add(_status, 0, 2);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1 };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 1; i < 5; i++)
                footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _progress.Margin = new Padding(0, 13, 14, 13);
            footer.Controls.Add(_progress, 0, 0);
            footer.Controls.Add(new Label { Text = "专业", AutoSize = true, Anchor = AnchorStyles.Left }, 1, 0);
            _major.Anchor = AnchorStyles.Left;
            _major.Items.AddRange(ShenzhenStandard.Majors);
            _major.SelectedIndex = 0;
            footer.Controls.Add(_major, 2, 0);
            footer.Controls.Add(_fill, 3, 0);
            footer.Controls.Add(_assign, 4, 0);
            frame.Controls.Add(footer, 0, 3);

            BuildTree(selected);
            _tree.AfterSelect += (_, __) => ShowPreview();
            _tree.AfterCheck += (_, e) =>
            {
                if (_updatingChecks)
                    return;
                _updatingChecks = true;
                foreach (var node in Descendants(e.Node))
                    node.Checked = e.Node.Checked;
                for (var parent = e.Node.Parent; parent != null; parent = parent.Parent)
                    parent.Checked = parent.Nodes.Cast<TreeNode>().All(node => node.Checked);
                _updatingChecks = false;
                UpdateButtons();
            };
            _major.SelectedIndexChanged += async (_, __) => await MatchAsync();
            _correct.Click += (_, __) => CorrectMatch();
            _assign.Click += (_, __) => RunAssignment();
            _fill.Click += (_, __) => FillMissing();
            UpdateButtons();
            Shown += async (_, __) =>
            {
                split.SplitterDistance = Math.Min(340, split.Width / 3);
                _tree.SelectedNode = _leaves.Values.First().Parent;
                await MatchAsync();
            };
        }

        private void BuildTree(bool selected)
        {
            _tree.BeginUpdate();
            foreach (var category in _model.GroupBy(item => item.Category).OrderBy(group => group.Key))
            {
                var categoryNode = AddTreeNode(_tree.Nodes, category.Key, selected);
                foreach (var family in category.GroupBy(item => item.Family).OrderBy(group => group.Key))
                {
                    var familyNode = AddTreeNode(categoryNode.Nodes, family.Key, selected);
                    foreach (var type in family.GroupBy(item => item.Type).OrderBy(group => group.Key))
                    {
                        var typeNode = AddTreeNode(familyNode.Nodes, type.Key, selected);
                        foreach (var item in type.OrderBy(row => row.Key))
                        {
                            var leaf = AddTreeNode(typeNode.Nodes, "构件 " + item.Key, selected);
                            leaf.Tag = item;
                            _leaves.Add(item, leaf);
                        }
                    }
                }
            }
            _tree.EndUpdate();
        }

        private static TreeNode AddTreeNode(TreeNodeCollection nodes, string title, bool selected)
        {
            var node = nodes.Add(title);
            node.Name = title;
            node.Checked = selected;
            return node;
        }

        private static IEnumerable<TreeNode> Descendants(TreeNode node)
        {
            foreach (TreeNode child in node.Nodes)
            {
                yield return child;
                foreach (var descendant in Descendants(child))
                    yield return descendant;
            }
        }

        private List<ModelItem> CheckedItems() => _model.Where(item => _leaves[item].Checked).ToList();

        private async Task MatchAsync()
        {
            SetBusy(true, "正在匹配分类…");
            _ready = false;
            try
            {
                var nodes = NodesForMajor();
                bool hvac = _major.Text == ShenzhenStandard.Majors[0];
                var names = _model.Select(item => (item.Family, item.Type, item.Identifier,
                    Ancestor: hvac ? item.HvacAncestor : null, item.MatchContext)).ToArray();
                var matches = await Task.Run(() =>
                {
                    var matcher = new StandardMatcher(nodes);
                    var byType = new Dictionary<(string, string, string, string?), (StandardNode[], StandardNode[])>();
                    var results = new (StandardNode[] Matches, StandardNode[] Suggestions)[names.Length];
                    for (int index = 0; index < names.Length; index++)
                    {
                        var row = names[index];
                        var key = (row.Family, row.Type, row.Identifier, row.Ancestor);
                        if (!byType.TryGetValue(key, out var result))
                        {
                            var candidates = matcher.Match(row.Family, row.Type, row.Identifier, row.Ancestor,
                                row.Ancestor == null ? Array.Empty<string>() : row.MatchContext);
                            var suggestions = candidates.Length == 0
                                ? matcher.Suggest(row.Family, row.Type, row.Identifier, row.Ancestor)
                                : candidates;
                            byType.Add(key, result = (candidates, suggestions));
                        }
                        results[index] = result;
                    }
                    return results;
                });

                for (int index = 0; index < _model.Count; index++)
                {
                    var item = _model[index];
                    item.Candidates = matches[index].Matches;
                    item.Suggestions = matches[index].Suggestions;
                    if (item.ManualMatch?.Major != _major.Text)
                        item.ManualMatch = null;
                    _parameters.Inspect(item);
                    if ((index + 1) % 50 == 0)
                    {
                        SetProgress(index + 1, _model.Count);
                        await Task.Yield();
                    }
                }
                SetProgress(_model.Count, _model.Count);
                _ready = true;
                RefreshPreview();
            }
            catch (Exception ex)
            {
                ShowError(ex);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private StandardNode[] NodesForMajor() =>
            _standard.Nodes.Where(node => node.Major == _major.Text).ToArray();

        private void CorrectMatch()
        {
            if (!(_tree.SelectedNode?.Tag is ModelItem item))
                return;
            using var dialog = new ClassificationForm(NodesForMajor().Where(node => node.Identifier == item.Identifier),
                item.Type, item.Match, item.Suggestions);
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;
            try
            {
                item.ManualMatch = dialog.Selection;
                _parameters.Inspect(item);
                RefreshPreview();
            }
            catch (Exception ex) { ShowError(ex); }
        }

        private void RunAssignment()
        {
            var items = CheckedItems();
            SetBusy(true, "正在写入选择范围…");
            try
            {
                var requests = new List<ParameterWrite>();
                foreach (var item in items.Where(row => row.Match != null))
                {
                    var node = item.Match!;
                    if (!item.IdentifierWritten && !string.IsNullOrWhiteSpace(node.Code))
                        requests.Add(new ParameterWrite(item, node.Identifier, Autodesk.Revit.DB.ParameterType.Text, node.Code!));
                    requests.AddRange(item.Attributes.Where(state => state.NeedsCopy)
                        .Select(state => new ParameterWrite(state, state.Value!)));
                }

                int written = _parameters.Write(requests, "深圳智能赋参", SetProgress);
                foreach (var item in items)
                    _parameters.Inspect(item);
                RefreshPreview();
                int completed = items.Count(item => item.IdentifierWritten);
                int unmatched = items.Count(item => item.Match == null);
                int noCode = items.Count(item => item.Match != null && string.IsNullOrWhiteSpace(item.Match.Code));
                int missing = items.Sum(item => item.Attributes.Count(state => state.Issue != null || state.NeedsCopy));
                _status.Text = $"合计 {items.Count} 个，标识完成 {completed} 个，写入 {written} 项，待补属性 {missing} 项。";
                MessageBox.Show(this,
                    $"合计 {items.Count} 个构件\n标识完成 {completed} 个，未匹配 {unmatched} 个，缺分类编码 {noCode} 个\n" +
                    $"本批写入 {written} 项，待补属性 {missing} 项\n请在属性预览中查看未完成项。",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { ShowError(ex); }
            finally { SetBusy(false); }
        }

        private void FillMissing()
        {
            var items = CheckedItems();
            var missing = items.SelectMany(item => item.Attributes).Where(state => state.Issue != null || state.NeedsCopy).ToArray();
            if (missing.Length == 0)
            {
                _status.Text = "当前勾选范围没有待填写的属性。";
                return;
            }
            using var dialog = new BatchFillForm(missing);
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;
            SetBusy(true, "正在写回 Revit…");
            try
            {
                int written = _parameters.Write(dialog.Requests, "深圳智能赋参批量填写", SetProgress);
                foreach (var item in items)
                    _parameters.Inspect(item);
                RefreshPreview();
                int failed = dialog.Requests.Count - written;
                _status.Text = $"已写回 {written} 项，写入失败 {failed} 项。";
                if (failed > 0)
                    MessageBox.Show(this, $"已写回 {written} 项，写入失败 {failed} 项。请在构件属性预览中查看原因。",
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex) { ShowError(ex); }
            finally { SetBusy(false); }
        }

        private void RefreshPreview()
        {
            _tree.BeginUpdate();
            foreach (TreeNode root in _tree.Nodes)
                UpdateTree(root);
            _tree.EndUpdate();
            ShowPreview();
            int missingCodes = _model.Count(item => item.Match != null && string.IsNullOrWhiteSpace(item.Match.Code));
            _status.Text = $"项目范围 {_model.Count} 个构件 · 已匹配 {_model.Count(item => item.Match != null)} 个 · 缺分类编码 {missingCodes} 个";
        }

        private static (int Total, int Missing, int Unmatched, StandardNode? Match) UpdateTree(TreeNode node)
        {
            if (node.Tag is ModelItem item)
            {
                int missing = item.Attributes.Count(state => state.Issue != null || state.NeedsCopy);
                node.Text = node.Name + (item.Match == null ? " · 未匹配" :
                    $" · {item.Match.Name}" + (missing > 0 ? $" · 待填 {missing}" : " · 属性齐全"));
                node.ForeColor = item.Match == null || missing > 0 ? Color.Firebrick : Color.DarkGreen;
                return (1, missing, item.Match == null ? 1 : 0, item.Match);
            }
            var children = node.Nodes.Cast<TreeNode>().Select(UpdateTree).ToArray();
            int total = children.Sum(child => child.Total);
            int missingCount = children.Sum(child => child.Missing);
            int unmatched = children.Sum(child => child.Unmatched);
            var firstMatch = children[0].Match;
            var common = firstMatch != null && children.All(child => child.Match == firstMatch) ? firstMatch : null;
            node.Text = $"{node.Name} ({total})" + (common != null ? " · " + common.Name : "") +
                (missingCount > 0 ? $" · 待填 {missingCount}" : "") + (unmatched > 0 ? $" · 未匹配 {unmatched}" : "");
            node.ForeColor = missingCount > 0 || unmatched > 0 ? Color.Firebrick : Color.DarkGreen;
            return (total, missingCount, unmatched, common);
        }

        private void ShowPreview()
        {
            _grid.Rows.Clear();
            UpdateButtons();
            if (_tree.SelectedNode == null || !_ready)
                return;

            var selection = _tree.SelectedNode;
            var selected = selection.Tag is ModelItem item
                ? new[] { item }
                : Descendants(selection).Select(node => node.Tag).OfType<ModelItem>().ToArray();
            var matched = selected.Where(row => row.Match != null).ToArray();
            _summary.Text = $"{selection.Name} · {selected.Length} 个构件 · 已匹配 {matched.Length} 个";
            if (selection.Tag is ModelItem single && single.Match == null)
            {
                string candidate = string.Join(" / ", single.Suggestions.Take(5).Select(node => node.Name));
                _summary.Text += candidate.Length > 0 ? " · 候选 " + candidate : " · 请打开分类树选择候选";
            }

            foreach (var group in matched.GroupBy(row => row.Match!.Identifier))
            {
                var codes = group.Select(row => row.Match!.Code).Where(code => !string.IsNullOrWhiteSpace(code)).Distinct().ToArray();
                var issues = group.Select(_parameters.IdentifierIssue).Where(issue => issue != null).Distinct().ToArray();
                AddRow(group.Key, "文字 STRING", "", group.Key,
                    codes.Length > 1 ? $"{codes.Length} 个编码" : codes.FirstOrDefault() ?? "",
                    "分类编码", issues.Length > 1 ? $"{issues.Length} 种待处理原因" : issues.FirstOrDefault() ?? "已写入",
                    issues.Length > 0, string.Join("；", issues));
            }
            foreach (var group in matched.SelectMany(row => row.Attributes).GroupBy(state =>
                (state.Rule.Name, state.Rule.TypeLabel, state.Unit, state.Rule.RuleLabel)).OrderBy(group => group.Key.Name))
            {
                var values = group.Select(state => state.Value).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct().ToArray();
                var sources = group.Select(state => state.Source).Distinct().ToArray();
                var issues = group.Where(state => state.Issue != null).ToArray();
                int pending = group.Count(state => state.NeedsCopy);
                AddRow(group.Key.Name, group.Key.TypeLabel, group.Key.Unit, string.Join(" / ", sources),
                    values.Length > 1 ? $"不同值 × {values.Length}" : values.FirstOrDefault() ?? "",
                    group.Key.RuleLabel,
                    issues.Length > 1 ? $"待处理 {issues.Length} 个" : issues.FirstOrDefault()?.Issue ??
                        (pending > 0 ? $"可回填 {pending} 个" : "已回填"),
                    issues.Length > 0, string.Join("；", issues.Select(state => state.Issue).Distinct()));
            }
        }

        private void AddRow(string name, string type, string unit, string mapping, string value, string rule,
            string status, bool warning, string reason)
        {
            int index = _grid.Rows.Add(name, type, unit, mapping, value, rule, status);
            var row = _grid.Rows[index];
            row.DefaultCellStyle.BackColor = warning ? Color.MistyRose : Color.White;
            row.Cells[6].Style.ForeColor = warning ? Color.Firebrick : Color.DarkGreen;
            foreach (DataGridViewCell cell in row.Cells)
                cell.ToolTipText = warning ? status + (reason != status && reason.Length > 0 ? " · " + reason : "") : Convert.ToString(cell.Value);
        }

        private void SetBusy(bool busy, string? status = null)
        {
            _busy = busy;
            if (status != null)
            {
                _status.Text = status;
                _progress.Value = 0;
                _status.Refresh();
            }
            _tree.Enabled = !busy;
            _major.Enabled = !busy;
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            _correct.Enabled = !_busy && _ready && _tree.SelectedNode?.Tag is ModelItem;
            _assign.Enabled = _fill.Enabled = !_busy && _ready && _leaves.Values.Any(node => node.Checked);
        }

        private void SetProgress(int count, int total)
        {
            _progress.Maximum = Math.Max(1, total);
            _progress.Value = count;
            _progress.Refresh();
        }

        private void ShowError(Exception ex)
        {
            _status.Text = ex.Message;
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
