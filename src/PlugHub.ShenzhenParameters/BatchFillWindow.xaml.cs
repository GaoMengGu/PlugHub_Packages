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
            WindowTheme.Apply(this);
            int affected = _groups.SelectMany(group => group.All.States).Select(state => state.Item.Key).Distinct().Count();
            Heading.Text = $"批量填写 · {_groups.Length} 项待补属性 · 涉及 {affected} 个构件";
            FilterGroups();
        }

        internal IReadOnlyCollection<ParameterWrite> Requests { get; private set; } = Array.Empty<ParameterWrite>();

        private void SearchChanged(object sender, TextChangedEventArgs e)
        {
            if (IsLoaded)
                FilterGroups();
        }

        private void FilterGroups()
        {
            string query = SearchBox.Text.Trim();
            var groups = _groups.Where(group => group.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToArray();
            Groups.ItemsSource = groups;
            NoResults.Visibility = groups.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            GroupScroll.ScrollToHome();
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
                        Groups.UpdateLayout();
                        (Groups.ItemContainerGenerator.ContainerFromItem(group) as FrameworkElement)?.BringIntoView();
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

        private sealed class PropertyGroup : INotifyPropertyChanged
        {
            private bool _perType;

            internal PropertyGroup(string name, AttributeState[] states)
            {
                Name = name;
                All = new FillEntry(name + $" · {states.Length} 个构件", states);
                Types = states.GroupBy(state => (state.Item.Category, state.Item.Family, state.Item.Type, state.Item.Match!.Name,
                        state.Rule.TypeLabel, state.InputUnit, state.Rule.RuleLabel))
                    .Select(group => new FillEntry($"{group.Key.Family} / {group.Key.Type} · {group.Key.Name} · {group.Count()} 个构件",
                        group.ToArray())).ToArray();
                _perType = !All.CanApply;
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            public string Name { get; }
            public FillEntry All { get; }
            public FillEntry[] Types { get; }
            public string Counts => $"{Types.Length} 类型 · {All.States.Length} 构件";
            public bool AllSelected
            {
                get => !_perType;
                set
                {
                    if (value && All.CanApply)
                        SetPerType(false);
                }
            }
            public bool PerType
            {
                get => _perType;
                set
                {
                    if (value)
                        SetPerType(true);
                }
            }
            private void SetPerType(bool perType)
            {
                if (_perType == perType)
                    return;
                _perType = perType;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PerType)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AllSelected)));
            }
            internal IEnumerable<FillEntry> ActiveEntries => PerType ? Types : new[] { All };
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
