using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace PlugHub.ShenzhenParameters
{
    public sealed partial class ShenzhenParametersWindow : Window
    {
        private readonly ShenzhenStandard _standard;
        private readonly RevitParameters _parameters;
        private readonly List<ModelItem> _model;
        private readonly HashSet<ModelItem> _checkedItems;
        private readonly Dictionary<ModelItem, ModelNode> _leaves = new Dictionary<ModelItem, ModelNode>();
        private readonly PropertyDrafts _drafts = new PropertyDrafts();
        private readonly TreeSelection<ModelNode> _selection = new TreeSelection<ModelNode>();
        private readonly Dictionary<(string Major, ModelItem Item), StandardNode> _manualMatches =
            new Dictionary<(string, ModelItem), StandardNode>();
        private List<ModelItem> _inScope = new List<ModelItem>();
        private StandardMatcher? _matcher;
        private bool _settingTreeSelection;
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
            if (e.Key == Key.Escape && !_busy &&
                !(e.OriginalSource is TextBox text && text.TemplatedParent is ComboBox) &&
                !(e.OriginalSource is ComboBox))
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
            SetBusy(true, "正在读取 Revit 参数和匹配规则…");
            _selection.Clear();
            ModelTree.ItemsSource = null;
            _leaves.Clear();
            _inScope.Clear();
            ShowPreview();
            try
            {
                var nodes = NodesForMajor();
                string major = Major;
                var knownNodes = new HashSet<string>(nodes.Select(node => node.Name));
                var names = _model.Select(item => (item.CategoryId, item.Family, Type: item.ClassificationType, item.Identifier,
                    Ancestor: item.RuleAncestor(major), item.MatchContext)).ToArray();

                var matcher = new StandardMatcher(nodes);
                _matcher = matcher;
                var matches = await Task.Run(() =>
                {
                    var byType = new Dictionary<(Autodesk.Revit.DB.BuiltInCategory, string, string, string, string?), StandardNode[]>();
                    var results = new StandardNode[names.Length][];
                    for (int index = 0; index < names.Length; index++)
                    {
                        var row = names[index];
                        var key = (row.CategoryId, row.Family, row.Type, row.Identifier, row.Ancestor);
                        if (!byType.TryGetValue(key, out var candidates))
                        {
                            candidates = matcher.MatchRules(row.Family, row.Type, row.Identifier, row.Ancestor,
                                row.Ancestor == null ? Array.Empty<string>() : row.MatchContext);
                            byType.Add(key, candidates);
                        }
                        results[index] = candidates;
                    }
                    return results;
                });

                var inScope = new List<ModelItem>();
                for (int index = 0; index < _model.Count; index++)
                {
                    var item = _model[index];
                    item.Candidates = matches[index];
                    _parameters.ReadIdentifier(item, matcher, major);
                    _manualMatches.TryGetValue((major, item), out var manualMatch);
                    item.ManualMatch = manualMatch;
                    string? ancestor = names[index].Ancestor;
                    if (item.Candidates.Length > 0 || item.Match != null ||
                        ancestor != null && knownNodes.Contains(ancestor))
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
                _inScope = inScope;
                BuildTree();
                RefreshPreview();
            }
            catch (Exception ex) { ShowError(ex); }
            finally { SetBusy(false); }
        }

        private void BuildTree()
        {
            var selectedItem = (ModelTree.SelectedItem as ModelNode)?.Item;
            _selection.Clear();
            _leaves.Clear();
            string query = TreeFilter.Text.Trim();
            var items = _inScope.Where(item => IsVisibleItem(item, query));
            var roots = new ObservableCollection<ModelNode>();
            foreach (var category in items.GroupBy(item => item.Category).OrderBy(group => group.Key))
            {
                var categoryNode = new ModelNode(category.Key);
                roots.Add(categoryNode);
                foreach (var level in category.Where(item => item.IsLevel).OrderBy(item => item.ClassificationType))
                    AddLeaf(categoryNode, level, level.ClassificationType);
                foreach (var family in category.Where(item => !item.IsLevel).GroupBy(item => item.Family).OrderBy(group => group.Key))
                {
                    var familyNode = new ModelNode(family.Key, categoryNode);
                    foreach (var type in family.GroupBy(item => item.ClassificationType).OrderBy(group => group.Key))
                    {
                        var typeNode = new ModelNode(type.Key, familyNode);
                        foreach (var item in type.OrderBy(row => row.Key))
                            AddLeaf(typeNode, item, item.LeafName);
                    }
                }
                foreach (var node in categoryNode.DescendantsAndSelf().Reverse().Where(node => node.Item == null))
                {
                    node.IsChecked = node.Children.All(child => child.IsChecked);
                    node.IsExpanded = query.Length > 0;
                }
            }

            if (selectedItem != null && _leaves.TryGetValue(selectedItem, out var selectedLeaf))
            {
                selectedLeaf.IsSelected = true;
                selectedLeaf.IsInSelection = true;
                _selection.Select(selectedLeaf, false, false, Array.Empty<ModelNode>());
                for (var parent = selectedLeaf.Parent; parent != null; parent = parent.Parent)
                    parent.IsExpanded = true;
            }
            else if (roots.Count > 0)
            {
                roots[0].IsExpanded = true;
                roots[0].IsSelected = true;
                roots[0].IsInSelection = true;
                _selection.Select(roots[0], false, false, Array.Empty<ModelNode>());
            }
            ModelTree.ItemsSource = roots;

            void AddLeaf(ModelNode parent, ModelItem item, string name)
            {
                var leaf = new ModelNode(name, parent, item) { IsChecked = _checkedItems.Contains(item) };
                _leaves.Add(item, leaf);
            }
        }

        private bool IsVisibleItem(ModelItem item, string query) =>
            (HideAssigned.IsChecked != true || !item.IsAssigned(GetDraft)) && (query.Length == 0 || item.MatchesSearch(query));

        private void RefreshWrittenItems(IEnumerable<ModelItem> items)
        {
            string query = TreeFilter.Text.Trim();
            if (HideAssigned.IsChecked != true && query.Length == 0)
                return;

            // Prune filtered leaves in place to retain expanded containers and the Shift anchor.
            var roots = (ObservableCollection<ModelNode>)ModelTree.ItemsSource;
            _settingTreeSelection = true;
            try
            {
                foreach (var item in items.Where(item => !IsVisibleItem(item, query)))
                {
                    var node = _leaves[item];
                    _leaves.Remove(item);
                    while (true)
                    {
                        _selection.Remove(node);
                        var parent = node.Parent;
                        if (parent == null)
                        {
                            roots.Remove(node);
                            break;
                        }
                        parent.Children.Remove(node);
                        if (parent.Children.Count > 0)
                            break;
                        node = parent;
                    }
                }
            }
            finally { _settingTreeSelection = false; }
        }

        private void TreeCheckClicked(object sender, RoutedEventArgs e)
        {
            var checkBox = (CheckBox)sender;
            if (!(checkBox.DataContext is ModelNode node))
                return;
            SetChecked(node, checkBox.IsChecked == true);
            SelectNode(node, Keyboard.Modifiers);
        }

        private void SelectAll(object sender, RoutedEventArgs e) => SetAllChecked(true);
        private void SelectNone(object sender, RoutedEventArgs e) => SetAllChecked(false);

        private void SetAllChecked(bool selected)
        {
            if (ModelTree.ItemsSource is IEnumerable<ModelNode> roots)
                foreach (var root in roots)
                    SetChecked(root, selected);
            UpdateButtons();
        }

        private void AssignedFilterChanged(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || _busy)
                return;
            BuildTree();
            RefreshPreview();
        }

        private void SetChecked(ModelNode node, bool selected)
        {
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
        }

        private List<ModelItem> CheckedItems() => _leaves.Keys.Where(_checkedItems.Contains).ToList();

        private string Major => (string)MajorPicker.SelectedItem;

        private string? GetDraft(AttributeState state) =>
            _drafts.Get(Major, state.Item.Key, state.Rule.Name, state.InputUnit);

        private void StageDraft(string major, AttributeState[] states, string value)
        {
            foreach (var state in states)
                _drafts.Set(major, state.Item.Key, state.Rule.Name, state.InputUnit, value);
            if (!string.IsNullOrWhiteSpace(value) && Major == major)
                CheckTargets(states.Select(state => state.Item));
            UpdateButtons();
        }

        private void CheckTargets(IEnumerable<ModelItem> targets)
        {
            var parents = new HashSet<ModelNode>();
            foreach (var item in targets)
            {
                if (!_leaves.TryGetValue(item, out var leaf) || leaf.IsChecked)
                    continue;
                leaf.IsChecked = true;
                _checkedItems.Add(item);
                for (var parent = leaf.Parent; parent != null; parent = parent.Parent)
                    parents.Add(parent);
            }
            foreach (var parent in parents.OrderByDescending(node => node.Depth))
                parent.IsChecked = parent.Children.All(child => child.IsChecked);
        }

        private bool StageIdentifier(ModelItem[] targets, StandardNode? label)
        {
            bool changed = false;
            foreach (var item in targets)
            {
                if (item.ManualMatch == label)
                    continue;
                if (label == null)
                    _manualMatches.Remove((Major, item));
                else
                    _manualMatches[(Major, item)] = label;
                item.ManualMatch = label;
                _parameters.Inspect(item);
                changed = true;
            }
            if (label != null)
                CheckTargets(targets);
            UpdateButtons();
            return changed;
        }

        private int WriteAndRefresh(List<ModelItem> items, List<ParameterWrite> requests, bool manual)
        {
            string batchName = manual ? "深圳智能赋参批量填写" : "深圳智能赋参";
            var committed = _parameters.Write(requests, batchName, SetProgress);
            var writtenLabels = committed.Where(request => request.Rule == null)
                .ToDictionary(request => request.Item, request => request.Value);
            int written = committed.Count;
            // A binding change also affects unchecked siblings of the same category.
            var fields = new HashSet<(Autodesk.Revit.DB.BuiltInCategory, string)>(committed
                .Where(request => request.Rule != null).Select(request => (request.Item.CategoryId, request.Name)));
            var refreshed = new HashSet<ModelItem>(items);
            foreach (var item in items)
            {
                _parameters.ReadIdentifier(item, _matcher!, Major);
                if (writtenLabels.TryGetValue(item, out var expected))
                {
                    if (item.IdentifierReading.Match?.IfcIdentifier == expected && !item.IdentifierReading.FromNamedParameter)
                    {
                        _manualMatches.Remove((Major, item));
                        item.ManualMatch = null;
                    }
                    else
                        written--;
                }
                _parameters.Inspect(item);
            }
            foreach (var sibling in _inScope.Where(item => !refreshed.Contains(item) &&
                item.Attributes.Any(state => (state.NeedsParameter || state.NeedsCopy) &&
                    fields.Contains((item.CategoryId, state.Rule.Name)))))
            {
                _parameters.Inspect(sibling);
                if (_leaves.ContainsKey(sibling))
                    refreshed.Add(sibling);
            }
            foreach (var request in committed.Where(request => request.Rule != null))
            {
                var state = request.Item.Attributes.FirstOrDefault(field => field.Rule.Name == request.Name);
                if (state == null || state.NeedsParameter || request.Value != null &&
                    (state.NeedsCopy || state.Issue != null || !state.Rule.MatchesValue(request.Value, state.Value)))
                    written--;
                else if (manual)
                    _drafts.Set(Major, state.Item.Key, state.Rule.Name, state.InputUnit, null);
            }
            RefreshWrittenItems(refreshed);
            RefreshPreview();
            return written;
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

                int written = WriteAndRefresh(items, requests, manual: false);
                int unmatched = items.Count(item => item.Match == null);
                int missingIdentifiers = items.Count(item => item.IdentifierStatus.Issue != null);
                int missingSystems = items.Count(item => item.MissingSystem);
                int missingParameters = items.Sum(item => item.Attributes.Count(state => state.NeedsParameter));
                int missing = items.Sum(item => item.Attributes.Count(state => state.Issue != null || state.NeedsCopy));
                StatusText.Text = $"合计 {items.Count} 个，处理成功 {written} 项，待处理标识 {missingIdentifiers} 项，待补属性 {missing} 项。";
                MessageBox.Show(this,
                    $"合计 {items.Count} 个构件\n待选标识 {unmatched} 个\n" +
                    $"待处理标识 {missingIdentifiers} 项，待检查系统归属 {missingSystems} 个\n本批处理成功 {written} 项（含创建字段）\n" +
                    (missingParameters > 0 ? $"待创建属性参数 {missingParameters} 项，" : "") +
                    $"待补属性 {missing} 项\n请在属性预览中查看未完成项。",
                    Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex) { ShowError(ex); }
            finally { SetBusy(false); }
        }

        private void FillDrafts(object sender, RoutedEventArgs e)
        {
            var items = CheckedItems();
            SetBusy(true, "正在写回 Revit…");
            try
            {
                var requests = new List<ParameterWrite>();
                foreach (var item in items)
                {
                    if (item.ManualMatch != null && item.IdentifierStatus.Write is ParameterWrite identifier)
                        requests.Add(identifier);
                    foreach (var state in item.Attributes)
                    {
                        string? draft = GetDraft(state)?.Trim();
                        if (draft == null)
                            continue;
                        string? error = state.Rule.Validate(draft);
                        if (error != null)
                        {
                            StatusText.Text = $"构件 {item.Key} · {state.Rule.Name} · {error}";
                            return;
                        }
                        requests.Add(new ParameterWrite(state, draft, overwrite: true));
                    }
                }
                int blocked = items.Count(item => item.ManualMatch != null && item.IdentifierStatus.Write == null);
                int written = WriteAndRefresh(items, requests, manual: true);
                StatusText.Text = $"已写回 {written} 项，未写入或读回不符 {requests.Count - written + blocked} 项。";
            }
            catch (Exception ex) { ShowError(ex); }
            finally { SetBusy(false); }
        }

        private void SaveIfcPropertySet(object sender, RoutedEventArgs e)
        {
            var states = CheckedItems().SelectMany(item => item.Attributes).ToArray();
            if (states.Length == 0)
                return;
            try
            {
                using var content = new StringWriter();
                content.NewLine = "\r\n";
                _parameters.WriteIfcPropertySet(content, states);
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "保存 Revit IFC 自定义属性集",
                    Filter = "文本文件 (*.txt)|*.txt",
                    FileName = "深圳交付-IFC属性集.txt"
                };
                if (dialog.ShowDialog(this) != true)
                    return;
                File.WriteAllText(dialog.FileName, content.ToString(), new System.Text.UTF8Encoding(true));
                int pending = states.Count(state => state.NeedsCopy || state.NeedsParameter || GetDraft(state) != null);
                StatusText.Text = (pending == 0 ? "" : $"还有 {pending} 项待写入，请先完成赋参。") +
                    "IFC 属性集已保存。导出 IFC4 时启用“导出用户定义属性集”并选择此文件。";
            }
            catch (Exception ex) { ShowError(ex); }
        }

        private void UpdateTreeLabels()
        {
            if (ModelTree.ItemsSource is IEnumerable<ModelNode> roots)
                foreach (var root in roots)
                    UpdateTree(root);
        }

        private void RefreshPreview()
        {
            UpdateTreeLabels();
            ShowPreview();
            StatusText.Text = _leaves.Count > 0
                ? $"规则范围 {_inScope.Count} 个 · 当前显示 {_leaves.Count} 个 · 已勾选 {CheckedItems().Count} 个"
                : _inScope.Count == 0 ? "当前专业在所选范围内没有命中检测规则的构件。"
                : TreeFilter.Text.Trim().Length > 0 ? "没有符合筛选条件的构件。" : $"已隐藏 {_inScope.Count} 个已赋值构件。";
        }

        private static (int Total, int Labels, int Attributes, int Systems) UpdateTree(ModelNode node)
        {
            var counts = (Total: 0, Labels: 0, Attributes: 0, Systems: 0);
            string label = node.Name;
            if (node.Item is ModelItem item)
            {
                counts.Total = 1;
                counts.Labels = item.IdentifierStatus.Issue == null ? 0 : 1;
                counts.Attributes = item.Attributes.Count(state => !state.HasModelValue && !state.OtherDuctShape);
                counts.Systems = item.MissingSystem ? 1 : 0;
                if (item.IdentifierStatus.Value != null)
                    label += " · " + item.IdentifierStatus.Value;
                else if (item.Match != null)
                    label += " · " + item.Match.Name;
            }
            else
            {
                foreach (var child in node.Children)
                {
                    var childCounts = UpdateTree(child);
                    counts.Total += childCounts.Total;
                    counts.Labels += childCounts.Labels;
                    counts.Attributes += childCounts.Attributes;
                    counts.Systems += childCounts.Systems;
                }
                label += $" ({counts.Total})";
            }
            if (counts.Labels > 0)
                label += $" · 待填标识 {counts.Labels}";
            if (counts.Attributes > 0)
                label += $" · 待补属性 {counts.Attributes}";
            if (counts.Systems > 0)
                label += $" · 待查系统归属 {counts.Systems}";
            node.Label = label;
            return counts;
        }

        private void ModelSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (!_settingTreeSelection && e.NewValue is ModelNode node)
                SelectNode(node, Keyboard.Modifiers & ModifierKeys.Shift);
        }

        private void SelectTreeLabel(object sender, MouseButtonEventArgs e)
        {
            if (!(((FrameworkElement)sender).DataContext is ModelNode node))
                return;
            _settingTreeSelection = true;
            try
            {
                for (DependencyObject? element = (FrameworkElement)sender; element != null; element = VisualTreeHelper.GetParent(element))
                {
                    if (!(element is TreeViewItem row))
                        continue;
                    row.Focus();
                    row.SetCurrentValue(TreeViewItem.IsSelectedProperty, true);
                    if (e.ClickCount == 2 && Keyboard.Modifiers == ModifierKeys.None && row.HasItems)
                        row.SetCurrentValue(TreeViewItem.IsExpandedProperty, !row.IsExpanded);
                    break;
                }
            }
            finally { _settingTreeSelection = false; }
            SelectNode(node, Keyboard.Modifiers);
            e.Handled = true;
        }

        private void ModelTreeKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) &&
                ModelTree.SelectedItem is ModelNode node)
            {
                SelectNode(node, Keyboard.Modifiers);
                e.Handled = true;
            }
        }

        private void SelectNode(ModelNode node, ModifierKeys modifiers)
        {
            var previous = _selection.Nodes.ToArray();
            bool extend = modifiers.HasFlag(ModifierKeys.Shift);
            var rows = ModelTree.ItemsSource as IEnumerable<ModelNode>;
            _selection.Select(node, extend, modifiers.HasFlag(ModifierKeys.Control),
                extend && rows != null ? rows.SelectMany(root => root.DescendantsAndSelf(visibleOnly: true)) : Array.Empty<ModelNode>());
            foreach (var row in previous.Concat(_selection.Nodes))
                row.IsInSelection = _selection.Contains(row);
            ShowPreview();
        }

        private void ShowPreview()
        {
            UpdateButtons();
            if (_selection.Nodes.Count == 0)
            {
                PreviewGrid.ItemsSource = null;
                Summary.Text = "";
                return;
            }

            var selected = _selection.Targets(node => node.DescendantsAndSelf().Select(child => child.Item).OfType<ModelItem>());
            string major = Major;
            var rows = new ObservableCollection<PreviewRow>();
            var identifierGroups = selected.Where(item => item.Match == null || item.Match.IdentifierRequired)
                .GroupBy(item => (item.Identifier, item.Category, Ancestor: item.RuleAncestor(major))).ToArray();
            foreach (var group in identifierGroups)
            {
                var targets = group.ToArray();
                var issues = targets.Select(item => item.IdentifierStatus.Issue).OfType<string>().ToArray();
                var values = targets.Select(item => item.IdentifierStatus.Value).Distinct().ToArray();
                int pendingCopies = targets.Count(item => item.IdentifierReading.FromNamedParameter);
                string status = pendingCopies > 0 ? $"已读取 · 可同步 IFC {pendingCopies} 个" : "已读取标识";
                if (issues.Length > 0)
                    status = targets.Length == 1 ? issues[0] : $"待填标识 {issues.Length} 个";
                string qualifier = group.Key.Ancestor == "楼层" ? "楼层" : group.Key.Category;
                string source = string.Join(" / ", targets.Select(item => item.IdentifierReading.Field).Distinct());
                var row = new PreviewRow($"{group.Key.Identifier}（{qualifier}）", "文字 STRING", "", source,
                    values.Length > 1 ? $"不同值 × {values.Length}" : values[0] ?? "",
                    "IFC 类型标签", "", status, string.Join("；", issues.Distinct()), issues.Length > 0, issues.Length == 0)
                {
                    HasModelValues = () => targets.All(item => item.HasIdentifierValue)
                };
                var options = _matcher!.IfcLabels(group.Key.Identifier, group.Key.Ancestor)
                    .OrderBy(node => node.Name).Select(node => node.Name).ToArray();
                if (options.Length > 0)
                {
                    var drafts = targets.Select(item => item.ManualMatch?.Name).Distinct().ToArray();
                    row.Edit(drafts.Length == 1 ? drafts[0] ?? "" : "", choice =>
                    {
                        if (_busy || major != Major || PreviewGrid.ItemsSource != rows)
                            return;
                        var label = _matcher.MatchIfcLabel(choice.Trim(), group.Key.Identifier, group.Key.Ancestor);
                        try
                        {
                            if (StageIdentifier(targets, label))
                            {
                                UpdateAttributes();
                                UpdateTreeLabels();
                            }
                        }
                        catch (Exception ex) { ShowError(ex); }
                    }, options);
                }
                rows.Add(row);
            }

            UpdateAttributes();
            PreviewGrid.ItemsSource = rows;
            FilterProperties();

            // Keep the active identifier editor alive while its choice changes the applicable properties.
            void UpdateAttributes()
            {
                while (rows.Count > identifierGroups.Length)
                    rows.RemoveAt(rows.Count - 1);
                AddAttributes(selected, rows);
            }
        }

        private void AddAttributes(ModelItem[] selected, ObservableCollection<PreviewRow> rows)
        {
            var matched = selected.Where(item => item.Match != null).ToArray();
            string selectionName = _selection.Nodes.Count == 1 ? _selection.Nodes.Single().Name : $"已选 {_selection.Nodes.Count} 个节点";
            Summary.Text = $"{selectionName} · {selected.Length} 个构件";
            var classifications = matched.Select(item => item.Match!).Distinct().ToArray();
            if (classifications.Length == 1)
                Summary.Text += $" · {classifications[0].Name}";
            int totalMissingParameters = matched.Sum(item => item.Attributes.Count(state => state.NeedsParameter));
            int missing = matched.Sum(item => item.Attributes.Count(state => state.Issue != null));
            int pending = matched.Sum(item => item.Attributes.Count(state => state.NeedsCopy));
            if (totalMissingParameters > 0)
                Summary.Text += $" · 待创建参数 {totalMissingParameters} 项";
            if (missing + pending > 0)
                Summary.Text += $" · 缺项或不合规 {missing} 项 · 可回填 {pending} 项";

            int missingSystems = matched.Count(item => item.MissingSystem);
            if (missingSystems > 0)
                rows.Add(new PreviewRow("系统归属", "", "", "", "", "机电构件须设置系统", "",
                    $"待检查 {missingSystems} 个", "Revit 未读到有效的系统归属，请核对模型连接和 IFC 系统关联。",
                    true, false));
            foreach (var group in matched.SelectMany(item => item.Attributes).GroupBy(state =>
                (state.Rule.Name, state.Rule.TypeLabel, state.InputUnit, state.Rule.RuleLabel,
                    RuleKind: state.Rule.Enum != null ? "枚举" : state.Rule.Range == null ? "" :
                        state.Rule.IsNumeric ? "值域" : "格式")).OrderBy(group => group.Key.Name))
            {
                var values = group.Select(state => state.Value).Distinct().ToArray();
                var sources = group.Select(state => state.Source == state.Rule.Name || state.Value == null
                    ? state.Rule.Name : $"{state.Source} → {state.Rule.Name}").Distinct().ToArray();
                var issues = group.Where(state => state.Issue != null).ToArray();
                int pendingCopies = group.Count(state => state.NeedsCopy);
                int missingParameters = group.Count(state => state.NeedsParameter);
                string status = issues.Length > 1 ? $"待处理 {issues.Length} 个" : issues.FirstOrDefault()?.Issue ??
                    (pendingCopies > 0 ? $"可回填 {pendingCopies} 个" : "已回填");
                if (missingParameters > 0)
                    status = $"待建 {missingParameters} · " + status;
                var unit = group.Key.InputUnit.Length > 0 ? group.Key.InputUnit : group.First().Rule.IsNumeric ? "未指定" : "—";
                var states = group.ToArray();
                var row = new PreviewRow(group.Key.Name, group.Key.TypeLabel, unit, string.Join(" / ", sources),
                    values.Length > 1 ? $"不同值 × {values.Length}" : values.FirstOrDefault() ?? "", group.Key.RuleLabel, group.Key.RuleKind,
                    status,
                    string.Join("；", issues.Select(state => state.Issue).Distinct()),
                    issues.Length > 0, issues.Length == 0 && pendingCopies == 0)
                {
                    HasModelValues = () => states.All(state => state.HasModelValue && GetDraft(state) == null)
                };
                var drafts = states.Select(GetDraft).Distinct().ToArray();
                string major = Major;
                row.Edit(drafts.Length == 1 ? drafts[0] ?? "" : "", value => StageDraft(major, states, value), states[0].Rule.Enum);
                rows.Add(row);
            }
        }

        private void PropertyFilterChanged(object sender, RoutedEventArgs e) => FilterProperties();

        private void FilterProperties()
        {
            if (PreviewGrid?.ItemsSource == null)
                return;
            string query = PropertyFilter.Text.Trim();
            bool hideValues = HidePopulated.IsChecked == true;
            PreviewGrid.Items.Filter = entry => entry is PreviewRow row &&
                (!hideValues || row.HasModelValues?.Invoke() != true) &&
                (row.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 row.Mapping.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void ChoiceTextChanged(object sender, TextChangedEventArgs e)
        {
            var box = (ComboBox)sender;
            if (!box.IsKeyboardFocusWithin || !(e.OriginalSource is TextBox input) || !(box.DataContext is PreviewRow row))
                return;
            // Wait for IME composition and the two-way binding to update the draft.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                if (!box.IsKeyboardFocusWithin || box.DataContext != row || input.Text != row.Draft ||
                    input.Text == box.SelectedItem as string)
                    return;
                bool show = row.IsSearching && box.Items.Count > 0;
                if (box.IsDropDownOpen == show)
                    return;
                // WPF selects all text when the popup opens. Preserve the user's insertion point.
                int caret = input.CaretIndex;
                box.IsDropDownOpen = show;
                input.Select(caret, 0);
            }));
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
            TreeTools.IsEnabled = !busy;
            TreeFilter.IsEnabled = !busy;
            PropertyFilter.IsEnabled = !busy;
            HidePopulated.IsEnabled = !busy;
            PreviewGrid.IsEnabled = !busy;
            MajorPicker.IsEnabled = !busy;
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            AssignButton.IsEnabled = !_busy && _leaves.Keys.Any(item => _checkedItems.Contains(item) && item.Match != null);
            FillButton.IsEnabled = !_busy && _leaves.Keys.Any(item => _checkedItems.Contains(item) &&
                (item.ManualMatch != null && item.IdentifierStatus.Write != null ||
                 item.Attributes.Any(state => GetDraft(state) != null)));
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
            private bool _inSelection;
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
            public ObservableCollection<ModelNode> Children { get; } = new ObservableCollection<ModelNode>();
            public bool IsExpanded { get; set; }
            public bool IsSelected { get; set; }
            public bool IsInSelection
            {
                get => _inSelection;
                set
                {
                    if (_inSelection == value)
                        return;
                    _inSelection = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsInSelection)));
                }
            }
            internal ModelNode? Parent { get; }
            internal int Depth => Parent == null ? 0 : Parent.Depth + 1;
            internal ModelItem? Item { get; }

            public bool IsChecked
            {
                get => _checked;
                set
                {
                    if (_checked == value)
                        return;
                    _checked = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
                }
            }

            public string Label
            {
                get => _label;
                set
                {
                    if (_label == value)
                        return;
                    _label = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
                }
            }

            internal IEnumerable<ModelNode> DescendantsAndSelf(bool visibleOnly = false)
            {
                yield return this;
                if (visibleOnly && !IsExpanded)
                    yield break;
                foreach (var child in Children)
                    foreach (var node in child.DescendantsAndSelf(visibleOnly))
                        yield return node;
            }
        }

        private sealed class PreviewRow : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            private readonly string _status;
            private string _draft = "";
            private Action<string>? _stage;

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
                _status = status;
                Details = string.Join("\n", new[] { mapping, value, rule, details.Length > 0 ? details : status }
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
            public string Status
            {
                get
                {
                    if (IsSearching)
                        return Choices!.IsEmpty ? "没有匹配项" : "请选择完整值";
                    return _edited && !string.IsNullOrWhiteSpace(Draft) ? "待写入" : _status;
                }
            }
            private bool _edited;
            public string Details { get; }
            public bool HasIssue { get; }
            public bool IsComplete { get; }
            internal Func<bool>? HasModelValues { get; set; }
            public ListCollectionView? Choices { get; private set; }
            public bool CanEditText => _stage != null && Choices == null;
            public bool CanChoose => Choices != null;
            public bool IsSearching => Choices != null && !string.IsNullOrWhiteSpace(Draft) && !Choices.Contains(Draft.Trim());

            public string Draft
            {
                get => _draft;
                set
                {
                    if (_draft == value || value == null)
                        return;
                    _draft = value;
                    _edited = true;
                    if (Choices != null)
                    {
                        string query = _draft.Trim();
                        if (query.Length == 0 || Choices.SourceCollection.Cast<string>().Contains(query))
                            Choices.Filter = null;
                        else
                            Choices.Filter = option => ((string)option).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
                    _stage?.Invoke(IsSearching ? "" : _draft);
                }
            }

            internal void Edit(string value, Action<string> stage, string[]? choices = null)
            {
                _draft = value;
                _stage = stage;
                Choices = choices == null ? null : new ListCollectionView(choices);
            }
        }
    }
}
