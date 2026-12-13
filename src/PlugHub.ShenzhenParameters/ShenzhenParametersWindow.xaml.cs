using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PlugHub.ShenzhenParameters
{
    public sealed partial class ShenzhenParametersWindow : Window
    {
        private readonly ShenzhenStandard _standard;
        private readonly RevitParameters _parameters;
        private readonly List<ModelItem> _model;
        private readonly HashSet<ModelItem> _checkedItems;
        private readonly Dictionary<ModelItem, ModelNode> _leaves = new Dictionary<ModelItem, ModelNode>();
        private bool _busy;

        internal ShenzhenParametersWindow(ShenzhenStandard standard, RevitParameters parameters, List<ModelItem> model, bool selected)
        {
            _standard = standard;
            _parameters = parameters;
            _model = model;
            _checkedItems = new HashSet<ModelItem>(selected ? model : Enumerable.Empty<ModelItem>());
            InitializeComponent();
            WindowTheme.Apply(this);
            StandardName.Text = "当前标准：" + standard.Name;
            MajorPicker.ItemsSource = ShenzhenStandard.Majors;
            MajorPicker.SelectedIndex = 0;
            UpdateButtons();
        }

        private async void WindowLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= WindowLoaded;
            await MatchAsync();
        }

        private void WindowClosing(object? sender, CancelEventArgs e) => e.Cancel = _busy;

        private void CloseWindow(object sender, RoutedEventArgs e) => Close();

        private void WindowKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && !_busy)
                Close();
        }

        private async void MajorChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded && !_busy)
                await MatchAsync();
        }

        private StandardNode[] NodesForMajor() =>
            _standard.Nodes.Where(node => node.Major == MajorPicker.SelectedItem as string).ToArray();

        private async Task MatchAsync()
        {
            SetBusy(true, "正在匹配分类…");
            ModelTree.ItemsSource = null;
            _leaves.Clear();
            ShowPreview();
            try
            {
                var nodes = NodesForMajor();
                string major = (string)MajorPicker.SelectedItem;
                var knownNodes = new HashSet<string>(nodes.Select(node => node.Name));
                var identifiers = new HashSet<string>(nodes.Where(node => node.IsIfcLabel).Select(node => node.Identifier));
                var names = _model.Select(item => (item.Family, Type: item.ClassificationType, item.Identifier,
                    Ancestor: item.RuleAncestor(major), item.MatchContext, Label: _parameters.ReadIfcLabel(item))).ToArray();

                var matches = await Task.Run(() =>
                {
                    var matcher = new StandardMatcher(nodes);
                    var byType = new Dictionary<(string, string, string, string?), StandardNode[]>();
                    var results = new (StandardNode[] Candidates, StandardNode? Exported)[names.Length];
                    for (int index = 0; index < names.Length; index++)
                    {
                        var row = names[index];
                        var key = (row.Family, row.Type, row.Identifier, row.Ancestor);
                        if (!byType.TryGetValue(key, out var candidates))
                        {
                            candidates = matcher.MatchRules(row.Family, row.Type, row.Identifier, row.Ancestor,
                                row.Ancestor == null ? Array.Empty<string>() : row.MatchContext);
                            byType.Add(key, candidates);
                        }
                        results[index] = (candidates, matcher.MatchIfcLabel(row.Label, row.Identifier, row.Ancestor));
                    }
                    return results;
                });

                var inScope = new List<ModelItem>();
                for (int index = 0; index < _model.Count; index++)
                {
                    var item = _model[index];
                    item.Candidates = matches[index].Candidates;
                    item.ExportedMatch = matches[index].Exported;
                    if (item.ManualMatch?.Major != major)
                        item.ManualMatch = null;
                    string? ancestor = names[index].Ancestor;
                    if (item.Candidates.Length > 0 || item.Match != null ||
                        identifiers.Contains(item.Identifier) && (ancestor == null || knownNodes.Contains(ancestor)))
                    {
                        _parameters.Inspect(item);
                        inScope.Add(item);
                    }
                    if ((index + 1) % 50 == 0)
                    {
                        SetProgress(index + 1, _model.Count);
                        await Task.Yield();
                    }
                }
                SetProgress(_model.Count, _model.Count);
                BuildTree(inScope);
                RefreshPreview();
            }
            catch (Exception ex) { ShowError(ex); }
            finally { SetBusy(false); }
        }

        private void BuildTree(IEnumerable<ModelItem> items)
        {
            var roots = new List<ModelNode>();
            foreach (var category in items.GroupBy(item => item.Category).OrderBy(group => group.Key))
            {
                var categoryNode = new ModelNode(category.Key);
                roots.Add(categoryNode);
                foreach (var family in category.GroupBy(item => item.Family).OrderBy(group => group.Key))
                {
                    var familyNode = new ModelNode(family.Key, categoryNode);
                    foreach (var type in family.GroupBy(item => item.ClassificationType).OrderBy(group => group.Key))
                    {
                        var typeNode = new ModelNode(type.Key, familyNode);
                        foreach (var item in type.OrderBy(row => row.Key))
                        {
                            var leaf = new ModelNode("构件 " + item.Key, typeNode, item);
                            leaf.IsChecked = _checkedItems.Contains(item);
                            _leaves.Add(item, leaf);
                        }
                    }
                }
                foreach (var node in categoryNode.DescendantsAndSelf().Reverse().Where(node => node.Item == null))
                    node.IsChecked = node.Children.All(child => child.IsChecked);
            }

            if (roots.Count > 0)
            {
                roots[0].IsExpanded = true;
                roots[0].IsSelected = true;
            }
            ModelTree.ItemsSource = roots;
        }

        private void TreeCheckClicked(object sender, RoutedEventArgs e)
        {
            var checkBox = (CheckBox)sender;
            if (!(checkBox.DataContext is ModelNode node))
                return;
            bool selected = checkBox.IsChecked == true;
            foreach (var child in node.DescendantsAndSelf())
            {
                child.IsChecked = selected;
                if (child.Item == null)
                    continue;
                if (selected)
                    _checkedItems.Add(child.Item);
                else
                    _checkedItems.Remove(child.Item);
            }
            for (var parent = node.Parent; parent != null; parent = parent.Parent)
                parent.IsChecked = parent.Children.All(child => child.IsChecked);
            UpdateButtons();
        }

        private List<ModelItem> CheckedItems() => _leaves.Keys.Where(_checkedItems.Contains).ToList();

        private void CorrectMatch(object sender, RoutedEventArgs e)
        {
            var targets = CorrectionTargets();
            if (targets.Length == 0)
                return;
            var item = targets[0];
            var dialog = new ClassificationWindow(NodesForMajor().Where(node => node.Identifier == item.Identifier),
                item.ClassificationType, item.Match, item.Candidates, item.RuleAncestor((string)MajorPicker.SelectedItem)) { Owner = this };
            if (dialog.ShowDialog() != true)
                return;
            try
            {
                foreach (var target in targets)
                {
                    target.ManualMatch = dialog.Selection;
                    _parameters.Inspect(target);
                }
                RefreshPreview();
            }
            catch (Exception ex) { ShowError(ex); }
        }

        private ModelItem[] CorrectionTargets()
        {
            if (!(ModelTree.SelectedItem is ModelNode selection))
                return Array.Empty<ModelItem>();
            if (selection.Item != null)
                return new[] { selection.Item };
            return selection.Children.Count > 0 && selection.Children.All(child => child.Item != null)
                ? selection.Children.Select(child => child.Item!).ToArray()
                : Array.Empty<ModelItem>();
        }

        private void RunAssignment(object sender, RoutedEventArgs e)
        {
            var items = CheckedItems();
            SetBusy(true, "正在写入选择范围…");
            try
            {
                var requests = new List<ParameterWrite>();
                foreach (var item in items.Where(row => row.Match != null))
                {
                    if (item.IdentifierStatus.Write is ParameterWrite identifier)
                        requests.Add(identifier);
                    requests.AddRange(item.Attributes.Where(state => state.NeedsCopy || state.NeedsParameter)
                        .Select(state => new ParameterWrite(state, state.NeedsCopy ? state.Value : null)));
                }

                int written = _parameters.Write(requests, "深圳智能赋参", SetProgress);
                foreach (var item in items)
                    _parameters.Inspect(item);
                RefreshPreview();
                int unmatched = items.Count(item => item.Match == null);
                int missingIdentifiers = items.Count(item => item.IdentifierStatus.Issue != null);
                int missingSystems = items.Count(item => item.MissingSystem);
                int missingParameters = items.Sum(item => item.Attributes.Count(state => state.NeedsParameter));
                int missing = items.Sum(item => item.Attributes.Count(state => state.Issue != null || state.NeedsCopy));
                StatusText.Text = $"合计 {items.Count} 个，处理成功 {written} 项，待处理标识 {missingIdentifiers} 项，待补属性 {missing} 项。";
                MessageBox.Show(this,
                    $"合计 {items.Count} 个构件\n待确认分类 {unmatched} 个\n" +
                    $"待处理标识 {missingIdentifiers} 项，待检查系统归属 {missingSystems} 个\n本批处理成功 {written} 项（含创建字段）\n" +
                    $"待创建属性参数 {missingParameters} 项，待补属性 {missing} 项\n请在属性预览中查看未完成项。",
                    Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex) { ShowError(ex); }
            finally { SetBusy(false); }
        }

        private void FillMissing(object sender, RoutedEventArgs e)
        {
            var items = CheckedItems();
            var missing = items.SelectMany(item => item.Attributes).Where(state => state.Issue != null || state.NeedsCopy).ToArray();
            if (missing.Length == 0)
            {
                StatusText.Text = "当前勾选范围没有待填写的属性。";
                return;
            }
            var dialog = new BatchFillWindow(missing) { Owner = this };
            if (dialog.ShowDialog() != true)
                return;
            SetBusy(true, "正在写回 Revit…");
            try
            {
                int written = _parameters.Write(dialog.Requests, "深圳智能赋参批量填写", SetProgress);
                foreach (var item in items)
                    _parameters.Inspect(item);
                RefreshPreview();
                int failed = dialog.Requests.Count - written;
                StatusText.Text = $"已写回 {written} 项，写入失败 {failed} 项。";
                if (failed > 0)
                    MessageBox.Show(this, $"已写回 {written} 项，写入失败 {failed} 项。请在构件属性预览中查看原因。",
                        Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex) { ShowError(ex); }
            finally { SetBusy(false); }
        }

        private void SaveIfcPropertySet(object sender, RoutedEventArgs e)
        {
            var rules = CheckedItems().SelectMany(item => item.Attributes).Select(state => state.Rule).ToArray();
            if (rules.Length == 0)
                return;
            try
            {
                using var content = new StringWriter();
                content.NewLine = "\r\n";
                _parameters.WriteIfcPropertySet(content, rules);
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "保存 Revit IFC 自定义属性集",
                    Filter = "文本文件 (*.txt)|*.txt",
                    FileName = "深圳交付-IFC属性集.txt"
                };
                if (dialog.ShowDialog(this) != true)
                    return;
                File.WriteAllText(dialog.FileName, content.ToString(), new System.Text.UTF8Encoding(true));
                StatusText.Text = "IFC 属性集已保存。导出 IFC4 时启用“导出用户定义属性集”并选择此文件。";
            }
            catch (Exception ex) { ShowError(ex); }
        }

        private void RefreshPreview()
        {
            if (ModelTree.ItemsSource is IEnumerable<ModelNode> roots)
                foreach (var root in roots)
                    UpdateTree(root);
            ShowPreview();
            StatusText.Text = _leaves.Count == 0
                ? "当前专业在所选范围内没有命中检测规则的构件。"
                : $"规则范围 {_leaves.Count} 个构件 · 已匹配 {_leaves.Keys.Count(item => item.Match != null)} 个 · 已过滤 {_model.Count - _leaves.Count} 个";
        }

        private (int Total, int Missing, int Ambiguous) UpdateTree(ModelNode node)
        {
            if (node.Item is ModelItem item)
            {
                int missing = item.Attributes.Count(state => state.Issue != null || state.NeedsCopy || state.NeedsParameter) +
                    (item.IdentifierStatus.Issue != null ? 1 : 0) + (item.MissingSystem ? 1 : 0);
                node.Label = item.Match == null ? $"{node.Name} · 待确认分类" :
                    $"{node.Name} · {item.Match.Name}" + (missing > 0 ? $" · 待处理 {missing}" : "");
                return (1, missing, item.Match == null ? 1 : 0);
            }

            var children = node.Children.Select(UpdateTree).ToArray();
            int total = children.Sum(child => child.Total);
            int missingCount = children.Sum(child => child.Missing);
            int ambiguous = children.Sum(child => child.Ambiguous);
            node.Label = $"{node.Name} ({total})" + (missingCount > 0 ? $" · 待处理 {missingCount}" : "") +
                (ambiguous > 0 ? $" · 待确认 {ambiguous}" : "");
            return (total, missingCount, ambiguous);
        }

        private void ModelSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e) => ShowPreview();

        private void ShowPreview()
        {
            UpdateButtons();
            if (!(ModelTree.SelectedItem is ModelNode selection))
            {
                PreviewGrid.ItemsSource = null;
                Summary.Text = "";
                return;
            }

            var selected = selection.DescendantsAndSelf().Select(node => node.Item).OfType<ModelItem>().ToArray();
            var matched = selected.Where(item => item.Match != null).ToArray();
            Summary.Text = $"{selection.Name} · {selected.Length} 个构件 · 已匹配 {matched.Length} 个";
            var classifications = matched.Select(item => item.Match!).Distinct().ToArray();
            if (classifications.Length == 1)
                Summary.Text += $" · {classifications[0].Name}";
            int totalMissingParameters = matched.Sum(item => item.Attributes.Count(state => state.NeedsParameter));
            int missing = matched.Sum(item => item.Attributes.Count(state => state.Issue != null));
            int pending = matched.Sum(item => item.Attributes.Count(state => state.NeedsCopy));
            if (matched.Length > 0)
                Summary.Text += $" · 待创建参数 {totalMissingParameters} 项 · 缺项或不合规 {missing} 项 · 可回填 {pending} 项";
            if (selection.Item is ModelItem single && single.Match == null)
                Summary.Text += " · 候选 " + string.Join(" / ", single.Candidates.Take(5).Select(node => node.Name));

            var rows = new List<PreviewRow>();
            int missingSystems = matched.Count(item => item.MissingSystem);
            if (missingSystems > 0)
                rows.Add(new PreviewRow("系统归属", "", "", "", "", "机电构件须设置系统", "",
                    $"待检查 {missingSystems} 个", "Revit 未读到有效的系统归属，请核对模型连接和 IFC 系统关联。",
                    true, false));
            foreach (var group in matched.Where(item => item.Match!.IdentifierRequired)
                .GroupBy(item => item.Match!.Identifier))
            {
                var issues = group.Select(item => item.IdentifierStatus.Issue).OfType<string>().ToArray();
                var values = group.Select(item => item.IdentifierStatus.Value).OfType<string>().Distinct().ToArray();
                string status = issues.Length > 0 ? $"待处理 {issues.Length} 个" : "Revit 标识已写入";
                rows.Add(new PreviewRow(group.Key, "文字 STRING", "", "IFC 分类关联",
                    values.Length > 1 ? $"不同值 × {values.Length}" : values.FirstOrDefault() ?? "",
                    "IFC 类型标签", "", status, string.Join("；", issues.Distinct()), issues.Length > 0, issues.Length == 0));
            }

            foreach (var group in matched.SelectMany(item => item.Attributes).GroupBy(state =>
                (state.Rule.Name, state.Rule.TypeLabel, state.Unit, state.Rule.RuleLabel,
                    RuleKind: state.Rule.Enum != null ? "枚举" : state.Rule.Range == null ? "" :
                        state.Rule.IsNumeric ? "值域" : "格式")).OrderBy(group => group.Key.Name))
            {
                var values = group.Select(state => state.Value).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct().ToArray();
                var sources = group.Select(state => state.Source).Distinct().ToArray();
                var issues = group.Where(state => state.Issue != null).ToArray();
                int pendingCopies = group.Count(state => state.NeedsCopy);
                int missingParameters = group.Count(state => state.NeedsParameter);
                string status = issues.Length > 1 ? $"待处理 {issues.Length} 个" : issues.FirstOrDefault()?.Issue ??
                    (pendingCopies > 0 ? $"可回填 {pendingCopies} 个" : "已回填");
                if (missingParameters > 0)
                    status = $"待建 {missingParameters} · " + status;
                rows.Add(new PreviewRow(group.Key.Name, group.Key.TypeLabel, group.Key.Unit, string.Join(" / ", sources),
                    values.Length > 1 ? $"不同值 × {values.Length}" : values.FirstOrDefault() ?? "", group.Key.RuleLabel, group.Key.RuleKind,
                    status,
                    string.Join("；", issues.Select(state => state.Issue).Distinct()),
                    issues.Length > 0, issues.Length == 0 && pendingCopies == 0));
            }

            PreviewGrid.ItemsSource = rows;
        }

        private void SetBusy(bool busy, string? status = null)
        {
            _busy = busy;
            if (status != null)
            {
                StatusText.Text = status;
                Progress.Value = 0;
            }
            ModelTree.IsEnabled = !busy;
            MajorPicker.IsEnabled = !busy;
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            CorrectButton.IsEnabled = !_busy && CorrectionTargets().Length > 0;
            AssignButton.IsEnabled = !_busy && _leaves.Keys.Any(item => _checkedItems.Contains(item) && item.Match != null);
            FillButton.IsEnabled = !_busy && _leaves.Keys.Any(item => _checkedItems.Contains(item) &&
                item.Attributes.Any(state => state.Issue != null || state.NeedsCopy));
            IfcMappingButton.IsEnabled = !_busy && _leaves.Keys.Any(item => _checkedItems.Contains(item) && item.Attributes.Count > 0);
        }

        private void SetProgress(int count, int total)
        {
            Progress.Maximum = Math.Max(1, total);
            Progress.Value = count;
        }

        private void ShowError(Exception ex)
        {
            StatusText.Text = ex.Message;
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private sealed class ModelNode : INotifyPropertyChanged
        {
            private bool _checked;
            private string _label;

            internal ModelNode(string name, ModelNode? parent = null, ModelItem? item = null)
            {
                Name = _label = name;
                Parent = parent;
                Item = item;
                parent?.Children.Add(this);
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            public string Name { get; }
            public List<ModelNode> Children { get; } = new List<ModelNode>();
            public bool IsExpanded { get; set; }
            public bool IsSelected { get; set; }
            internal ModelNode? Parent { get; }
            internal ModelItem? Item { get; }

            public bool IsChecked
            {
                get => _checked;
                set
                {
                    _checked = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
                }
            }

            public string Label
            {
                get => _label;
                set
                {
                    _label = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
                }
            }

            internal IEnumerable<ModelNode> DescendantsAndSelf()
            {
                yield return this;
                foreach (var child in Children)
                    foreach (var node in child.DescendantsAndSelf())
                        yield return node;
            }
        }

        private sealed class PreviewRow
        {
            internal PreviewRow(string name, string type, string unit, string mapping, string value, string rule,
                string ruleKind, string status, string details, bool hasIssue, bool isComplete)
            {
                Name = name;
                Type = type;
                Unit = unit;
                Mapping = mapping;
                Value = value;
                Rule = rule;
                RuleKind = ruleKind;
                Status = status;
                Details = string.Join("\n", new[] { value, rule, details.Length > 0 ? details : status }
                    .Where(text => text.Length > 0));
                HasIssue = hasIssue;
                IsComplete = isComplete;
            }

            public string Name { get; }
            public string Type { get; }
            public string Unit { get; }
            public string Mapping { get; }
            public string Value { get; }
            public string Rule { get; }
            public string RuleKind { get; }
            public string Status { get; }
            public string Details { get; }
            public bool HasIssue { get; }
            public bool IsComplete { get; }
        }
    }
}
