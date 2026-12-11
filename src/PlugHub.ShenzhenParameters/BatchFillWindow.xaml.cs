using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace PlugHub.ShenzhenParameters
{
    public sealed partial class BatchFillWindow : Window
    {
        private readonly PropertyGroup[] _groups;
        internal BatchFillWindow(IEnumerable<AttributeState> states)
        {
            _groups = states.GroupBy(state => state.Rule.Name, StringComparer.Ordinal)
                .OrderByDescending(group => group.Count()).ThenBy(group => group.Key)
                .Select(group => new PropertyGroup(group.Key, group.ToArray())).ToArray();

            InitializeComponent();
            FilterGroups();
        }

        internal IReadOnlyCollection<ParameterWrite> Requests { get; private set; } = Array.Empty<ParameterWrite>();

        private void SearchChanged(object sender, TextChangedEventArgs e)
        {
            if (IsLoaded)
                FilterGroups();
        }

        private void FilterGroups(PropertyGroup? select = null)
        {
            var previous = select ?? PropertyList.SelectedItem as PropertyGroup;
            string query = SearchBox.Text.Trim();
            var groups = _groups.Where(group => group.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToArray();
            PropertyList.ItemsSource = groups;
            PropertyList.SelectedItem = groups.Contains(previous) ? previous : groups.FirstOrDefault();
            RenderEditors();
        }

        private void PropertyChanged(object sender, SelectionChangedEventArgs e) => RenderEditors();

        private void ModeChanged(object sender, RoutedEventArgs e)
        {
            if (PropertyList.SelectedItem is PropertyGroup group)
            {
                group.PerType = ApplyByType.IsChecked == true;
                RenderEditors();
            }
        }

        private void RenderEditors()
        {
            var group = PropertyList.SelectedItem as PropertyGroup;
            EditorPanel.Visibility = group == null ? Visibility.Collapsed : Visibility.Visible;
            if (group == null)
            {
                Editors.ItemsSource = null;
                return;
            }

            ApplyToAll.IsEnabled = group.All.CanApply;
            ApplyToAll.IsChecked = !group.PerType;
            ApplyByType.IsChecked = group.PerType;
            ModeHint.Visibility = group.All.CanApply ? Visibility.Collapsed : Visibility.Visible;
            Editors.ItemsSource = group.ActiveEntries;
            EditorScroll.ScrollToHome();
        }

        private void Submit(object sender, RoutedEventArgs e)
        {
            var requests = new List<ParameterWrite>();
            foreach (var group in _groups)
            {
                foreach (var entry in group.ActiveEntries)
                {
                    string value = entry.Draft.Trim();
                    if (value.Length == 0)
                        continue;
                    entry.Validate();
                    if (entry.Error != null)
                    {
                        ErrorText.Text = group.Name + " · " + entry.Error;
                        SearchBox.Clear();
                        FilterGroups(group);
                        Editors.UpdateLayout();
                        (Editors.ItemContainerGenerator.ContainerFromItem(entry) as FrameworkElement)?.BringIntoView();
                        return;
                    }
                    requests.AddRange(entry.States.Select(state => new ParameterWrite(state, value)));
                }
            }
            if (requests.Count == 0)
            {
                ErrorText.Text = "请至少填写一个属性。";
                return;
            }
            Requests = requests;
            DialogResult = true;
        }

        private sealed class PropertyGroup
        {
            internal PropertyGroup(string name, AttributeState[] states)
            {
                Name = name;
                All = new FillEntry(name + $" · {states.Length} 个构件", states);
                Types = states.GroupBy(state => (state.Item.Category, state.Item.Family, state.Item.Type, state.Item.Match!.Name,
                        state.Rule.TypeLabel, state.InputUnit, state.Rule.RuleLabel))
                    .Select(group => new FillEntry($"{group.Key.Family} / {group.Key.Type} · {group.Key.Name} · {group.Count()} 个构件",
                        group.ToArray())).ToArray();
                PerType = !All.CanApply;
            }

            internal string Name { get; }
            internal FillEntry All { get; }
            internal FillEntry[] Types { get; }
            internal bool PerType { get; set; }
            internal IEnumerable<FillEntry> ActiveEntries => PerType ? Types : new[] { All };
            public override string ToString() => $"{Name}   ·   {Types.Length} 类型 × {All.States.Length} 构件";
        }

        private sealed class FillEntry : INotifyPropertyChanged
        {
            private string _draft = "";
            private readonly string _hint;

            internal FillEntry(string label, AttributeState[] states)
            {
                Label = label;
                States = states;
                var choices = states.Select(state => state.Rule.Enum).OfType<string[]>().ToArray();
                if (choices.Length > 0)
                    EnumValues = choices[0].Where(value => states.All(state => state.Rule.Validate(value) == null)).ToArray();
                CanApply = states.Select(state => (state.Rule.IsNumeric, state.InputUnit)).Distinct().Count() == 1 &&
                    (EnumValues == null || EnumValues.Length > 0);
                Choices = EnumValues == null ? Array.Empty<string>() : new[] { "" }.Concat(EnumValues).ToArray();
                Requirements = string.Join("；", states.Select(state =>
                    string.Join(" · ", new[] { state.Rule.TypeLabel, state.InputUnit, state.Rule.RuleLabel }
                        .Where(text => text.Length > 0))).Distinct());
                var example = states.Select(state => state.Rule.Example).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
                _hint = !CanApply ? "同组规则存在冲突，请逐个勾选构件填写。" :
                    example == null ? "" : "例如 " + example;
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            public string Label { get; }
            public string Requirements { get; }
            public string[] Choices { get; }
            public bool HasChoices => EnumValues != null;
            public bool CanApply { get; }
            public string Feedback => Error ?? _hint;
            public string Draft
            {
                get => _draft;
                set
                {
                    if (_draft == (value ?? ""))
                        return;
                    _draft = value ?? "";
                    Validate();
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Draft)));
                }
            }
            internal AttributeState[] States { get; }
            private string[]? EnumValues { get; }
            internal string? Error { get; private set; }

            internal void Validate()
            {
                Error = string.IsNullOrWhiteSpace(Draft) ? null :
                    !CanApply ? "当前输入范围的规则不一致" :
                    States.Select(state => state.Rule.Validate(Draft.Trim())).FirstOrDefault(error => error != null);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Feedback)));
            }
        }
    }
}
