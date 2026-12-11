using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PlugHub.ShenzhenParameters
{
    internal sealed class BatchFillForm : Form
    {
        private readonly PropertyGroup[] _groups;
        private readonly ListBox _list = new ListBox { Dock = DockStyle.Fill, AccessibleName = "待填属性" };
        private readonly TextBox _search = new TextBox { Dock = DockStyle.Fill, AccessibleName = "搜索属性" };
        private readonly FlowLayoutPanel _fields = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true
        };
        private readonly Label _error = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = Color.Firebrick };
        private readonly Dictionary<FillEntry, Control> _visibleEditors = new Dictionary<FillEntry, Control>();

        internal BatchFillForm(IEnumerable<AttributeState> states)
        {
            _groups = states.GroupBy(state => state.Rule.Name, StringComparer.Ordinal)
                .OrderByDescending(group => group.Count()).ThenBy(group => group.Key)
                .Select(group => new PropertyGroup(group.Key, group.ToArray())).ToArray();

            Text = "批量填写 · 待补属性";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(820, 570);
            MinimumSize = new Size(640, 450);
            AutoScaleMode = AutoScaleMode.Dpi;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            Controls.Add(layout);
            layout.Controls.Add(new Label { Text = "搜索属性", AutoSize = true }, 0, 0);
            layout.Controls.Add(_search, 0, 1);
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
            layout.Controls.Add(body, 0, 2);
            body.Controls.Add(_list, 0, 0);
            body.Controls.Add(_fields, 1, 0);
            layout.Controls.Add(_error, 0, 3);
            var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var submit = new Button { Text = "写回 Revit", AutoSize = true };
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            footer.Controls.Add(submit);
            footer.Controls.Add(cancel);
            layout.Controls.Add(footer, 0, 4);
            CancelButton = cancel;
            _search.TextChanged += (_, __) => FilterGroups();
            _list.SelectedIndexChanged += (_, __) => RenderEditors();
            _fields.SizeChanged += (_, __) => SizeEditors();
            submit.Click += (_, __) => Submit();
            FilterGroups();
        }

        internal IReadOnlyCollection<ParameterWrite> Requests { get; private set; } = Array.Empty<ParameterWrite>();

        private void FilterGroups(PropertyGroup? select = null)
        {
            var previous = select ?? _list.SelectedItem as PropertyGroup;
            _list.BeginUpdate();
            _list.Items.Clear();
            _list.Items.AddRange(_groups.Where(group =>
                group.Name.IndexOf(_search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0).ToArray());
            _list.EndUpdate();
            if (previous != null && _list.Items.Contains(previous))
                _list.SelectedItem = previous;
            else if (_list.Items.Count > 0)
                _list.SelectedIndex = 0;
            else
                RenderEditors();
        }

        private void RenderEditors()
        {
            _fields.SuspendLayout();
            foreach (Control old in _fields.Controls.Cast<Control>().ToArray())
                old.Dispose();
            _visibleEditors.Clear();
            if (_list.SelectedItem is PropertyGroup group)
            {
                var modes = new FlowLayoutPanel { Height = 35, WrapContents = false, Margin = new Padding(0) };
                var all = new RadioButton { Text = "应用到全部", AutoSize = true, Checked = !group.PerType, Enabled = group.All.CanApply };
                var byType = new RadioButton { Text = "按类型分别填写", AutoSize = true, Checked = group.PerType };
                modes.Controls.Add(all);
                modes.Controls.Add(byType);
                _fields.Controls.Add(modes);
                if (!group.All.CanApply)
                    _fields.Controls.Add(new Label { Text = "类型、单位或枚举选项不同，请按类型填写。", AutoSize = true });
                all.Click += (_, __) => { if (group.PerType) { group.PerType = false; RenderEditors(); } };
                byType.Click += (_, __) => { if (!group.PerType) { group.PerType = true; RenderEditors(); } };
                foreach (var entry in group.ActiveEntries)
                    AddEditor(entry);
            }
            SizeEditors();
            _fields.ResumeLayout();
        }

        private void AddEditor(FillEntry entry)
        {
            var panel = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(4, 8, 5, 8), Margin = new Padding(0, 0, 0, 3), BackColor = Color.FromArgb(246, 248, 251) };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            panel.Controls.Add(new Label { Text = entry.Label, Dock = DockStyle.Fill, AutoSize = true }, 0, 0);
            string requirements = string.Join("；", entry.States.Select(state =>
                string.Join(" · ", new[] { state.Rule.TypeLabel, state.InputUnit, state.Rule.RuleLabel }.Where(text => text.Length > 0))).Distinct());
            panel.Controls.Add(new Label { Text = requirements, ForeColor = SystemColors.GrayText, Dock = DockStyle.Fill, AutoSize = true }, 0, 1);
            Control input;
            if (entry.EnumValues != null)
            {
                var choice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
                choice.Items.Add("");
                choice.Items.AddRange(entry.EnumValues);
                choice.SelectedItem = entry.Draft;
                choice.SelectedIndexChanged += (_, __) => entry.Draft = choice.SelectedItem as string ?? "";
                input = choice;
            }
            else
            {
                var text = new TextBox { Dock = DockStyle.Fill, Text = entry.Draft };
                text.TextChanged += (_, __) => entry.Draft = text.Text;
                input = text;
            }
            input.AccessibleName = entry.Label;
            input.Enabled = entry.CanApply;
            panel.Controls.Add(input, 0, 2);
            var example = entry.States.Select(state => state.Rule.Example).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
            string hint = !entry.CanApply ? "同组规则存在冲突，请逐个勾选构件填写。" :
                example == null ? "" : "例如 " + example;
            var feedback = new Label { Text = entry.Error ?? hint, ForeColor = entry.Error == null ? SystemColors.GrayText : Color.Firebrick,
                Dock = DockStyle.Fill, AutoSize = true };
            panel.Controls.Add(feedback, 0, 3);
            input.Validated += (_, __) =>
            {
                entry.Validate();
                feedback.Text = entry.Error ?? hint;
                feedback.ForeColor = entry.Error == null ? SystemColors.GrayText : Color.Firebrick;
            };
            _visibleEditors.Add(entry, input);
            _fields.Controls.Add(panel);
        }

        private void SizeEditors()
        {
            foreach (Control panel in _fields.Controls)
                panel.Width = Math.Max(180, _fields.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 5);
        }

        private void Submit()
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
                        _error.Text = group.Name + " · " + entry.Error;
                        _search.Clear();
                        FilterGroups(group);
                        if (_visibleEditors.TryGetValue(entry, out var editor))
                            editor.Focus();
                        return;
                    }
                    requests.AddRange(entry.States.Select(state => new ParameterWrite(state, value)));
                }
            }
            if (requests.Count == 0)
            {
                _error.Text = "请至少填写一个属性。";
                return;
            }
            Requests = requests;
            DialogResult = DialogResult.OK;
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

        private sealed class FillEntry
        {
            internal FillEntry(string label, AttributeState[] states)
            {
                Label = label;
                States = states;
                var choices = states.Select(state => state.Rule.Enum).OfType<string[]>().ToArray();
                if (choices.Length > 0)
                    EnumValues = choices[0].Where(value => states.All(state => state.Rule.Validate(value) == null)).ToArray();
                CanApply = states.Select(state => (state.Rule.IsNumeric, state.InputUnit)).Distinct().Count() == 1 &&
                    (EnumValues == null || EnumValues.Length > 0);
            }

            internal string Label { get; }
            internal AttributeState[] States { get; }
            internal string[]? EnumValues { get; }
            internal bool CanApply { get; }
            internal string Draft { get; set; } = "";
            internal string? Error { get; private set; }

            internal void Validate()
            {
                Error = string.IsNullOrWhiteSpace(Draft) ? null :
                    !CanApply ? "当前输入范围的规则不一致" :
                    States.Select(state => state.Rule.Validate(Draft.Trim())).FirstOrDefault(error => error != null);
            }
        }
    }
}
