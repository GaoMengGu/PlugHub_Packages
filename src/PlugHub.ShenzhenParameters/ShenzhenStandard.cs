using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;

namespace PlugHub.ShenzhenParameters
{
    [DataContract]
    internal sealed class ShenzhenStandard
    {
        internal const string FileName = "深圳标准包.json";
        internal const string IfcClassificationParameter = "ClassificationCode(10)";
        internal const string IfcClassificationPrefix = "[SJG76]";
        // The Revit exporter reads ClassificationCode and ClassificationCode(2) through (10).
        internal static readonly string[] ClassificationFields = Enumerable.Range(1, 10).Reverse()
            .Select(index => index == 1 ? "ClassificationCode" : $"ClassificationCode({index})").ToArray();
        internal static readonly string[] Majors = { "通风空调·燃气", "给排水", "电气·智能化", "建筑", "结构", "总图" };
        internal static readonly string[] Identifiers = { "深圳构件标识", "深圳空间标识", "深圳建筑标识", "深圳系统标识" };

        [DataMember(Name = "standardName", IsRequired = true)]
        public string Name { get; private set; } = "";

        [DataMember(Name = "nodes", IsRequired = true)]
        public StandardNode[] Nodes { get; private set; } = Array.Empty<StandardNode>();

        internal static string OverridePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PlugHub", "ShenzhenParameters", FileName);

        internal static ShenzhenStandard Load()
        {
            using var stream = typeof(ShenzhenStandard).Assembly.GetManifestResourceStream("ShenzhenStandard.json")
                ?? throw new InvalidOperationException("插件缺少内置深圳标准包。");
            var embedded = Read(stream);
            if (!File.Exists(OverridePath))
                return embedded;

            using var local = File.OpenRead(OverridePath);
            var standard = Read(local);
            if (standard.Name == embedded.Name && !standard.Nodes.Any(node => node.IsIfcLabel))
                standard.ApplyIdentifierRules(embedded);
            return standard;
        }

        internal void ApplyIdentifierRules(ShenzhenStandard embedded)
        {
            var current = Nodes.ToDictionary(node => (node.Major, node.Name));
            foreach (var source in embedded.Nodes)
                if (current.TryGetValue((source.Major, source.Name), out var node))
                {
                    node.IdentifierRequired = source.IdentifierRequired;
                    node.Identifier = source.Identifier;
                    node.IsIfcLabel = source.IsIfcLabel;
                    node.RequiresSystem = source.RequiresSystem;
                }
            Nodes = Nodes.Concat(embedded.Nodes.Where(node => !current.ContainsKey((node.Major, node.Name)) &&
                node.Parent == "楼层" && current.ContainsKey((node.Major, "楼层")))).ToArray();
        }

        internal static string? ReadIfcLabel(string? value)
        {
            value = value?.Trim();
            if (string.IsNullOrEmpty(value))
                return null;
            string label = value!;
            if (label.StartsWith(IfcClassificationPrefix, StringComparison.OrdinalIgnoreCase))
                label = label.Substring(IfcClassificationPrefix.Length);
            else if (label.StartsWith("[", StringComparison.Ordinal))
                return null;
            int description = label.LastIndexOf(':');
            label = (description < 0 ? label : label.Substring(0, description)).Trim();
            return label.Length == 0 ? null : label;
        }

        internal static string IfcPropertyType(IEnumerable<StandardAttribute> rules, string? boundType)
        {
            var field = rules.First();
            if (rules.Any(rule => rule.IsNumeric != field.IsNumeric))
                throw new InvalidOperationException($"「{field.Name}」有不同的规则值类型，无法使用同一 IFC 映射。");
            bool length = rules.Any(rule => rule.DisplayUnit == "mm");
            if (!field.IsNumeric && (boundType == null || boundType == "Text"))
                return "Text";
            if (field.IsNumeric && (boundType == "Length" || boundType == null && length))
                return "Length";
            if (field.IsNumeric && !length && (boundType == "Number" || boundType == null))
                return "Real";
            if (field.IsNumeric && !length && boundType == "Integer" && rules.All(rule => rule.IsNumber))
                return "Integer";
            throw new InvalidOperationException($"「{field.Name}」的项目参数类型或单位与 IFC 映射不兼容。");
        }

        internal static void WriteIfcPropertySet(TextWriter writer, (string Name, string Type)[] properties)
        {
            var separators = new[] { '\t', '\r', '\n' };
            if (properties.Any(row => row.Name.IndexOfAny(separators) >= 0))
                throw new InvalidOperationException("IFC 属性名称包含制表符或换行。");
            writer.WriteLine("PropertySet:\tPset_SJG76\tI\tIfcElement,IfcSpace,IfcBuildingStorey,IfcSystem,IfcBuilding");
            foreach (var property in properties)
                writer.WriteLine($"\t{property.Name}\t{property.Type}\t{property.Name}");
        }

        internal static ShenzhenStandard Read(Stream stream)
        {
            var serializer = new DataContractJsonSerializer(typeof(ShenzhenStandard));
            var standard = serializer.ReadObject(stream) as ShenzhenStandard;
            if (standard == null || string.IsNullOrWhiteSpace(standard.Name) || standard.Nodes == null)
                throw new InvalidDataException("深圳标准包缺少标准名称或分类节点。");

            foreach (string major in Majors)
            {
                var nodes = standard.Nodes.Where(node => node != null && node.Major == major).ToList();
                if (nodes.Count == 0 || nodes.Any(node => string.IsNullOrWhiteSpace(node.Name)) ||
                    nodes.Select(node => node.Name).Distinct(StringComparer.Ordinal).Count() != nodes.Count)
                    throw new InvalidDataException(major + "的分类不能为空或重名。");

                var byName = nodes.ToDictionary(node => node.Name, StringComparer.Ordinal);
                foreach (var node in nodes)
                {
                    if (!Identifiers.Contains(node.Identifier) || node.Attrs == null ||
                        (node.IsIfcLabel && (!node.IdentifierRequired || node.Name.IndexOfAny(new[] { '\r', '\n', '\t', ':' }) >= 0)) ||
                        node.Attrs.Any(attr => attr == null || Identifiers.Contains(attr.Name) ||
                            ClassificationFields.Contains(attr.Name) || !attr.IsSupported()) ||
                        node.Attrs.Select(attr => attr.Name).Distinct(StringComparer.Ordinal).Count() != node.Attrs.Length)
                        throw new InvalidDataException(major + " / " + node.Name + "含不支持或重复的属性规则。");

                    var seen = new HashSet<string>(StringComparer.Ordinal) { node.Name };
                    var cursor = node;
                    while (!string.IsNullOrEmpty(cursor.Parent))
                    {
                        if (!seen.Add(cursor.Parent!) || !byName.TryGetValue(cursor.Parent!, out var parent))
                            throw new InvalidDataException(major + " / " + node.Name + "的父节点无效。");
                        cursor = parent;
                    }
                }
            }

            if (standard.Nodes.Any(node => node == null || !Majors.Contains(node.Major)))
                throw new InvalidDataException("深圳标准包含有未知专业。");
            return standard;
        }
    }

    [DataContract]
    internal sealed class StandardNode
    {
        [DataMember(Name = "name", IsRequired = true)]
        public string Name { get; private set; } = "";
        [DataMember(Name = "major", IsRequired = true)]
        public string Major { get; private set; } = "";
        [DataMember(Name = "parent")]
        public string? Parent { get; private set; }
        [DataMember(Name = "identifier", IsRequired = true)]
        public string Identifier { get; internal set; } = "";
        [DataMember(Name = "identifierRequired", EmitDefaultValue = false)]
        public bool IdentifierRequired { get; internal set; }
        [DataMember(Name = "ifcLabel", EmitDefaultValue = false)]
        public bool IsIfcLabel { get; internal set; }
        [DataMember(Name = "requiresSystem", EmitDefaultValue = false)]
        public bool RequiresSystem { get; internal set; }
        [DataMember(Name = "aliases")]
        public string[]? Aliases { get; private set; }
        [DataMember(Name = "attrs", IsRequired = true)]
        public StandardAttribute[] Attrs { get; private set; } = Array.Empty<StandardAttribute>();

        internal bool HasRules => Attrs.Length > 0 || IdentifierRequired;

        internal string? IfcIdentifier => IsIfcLabel ? ShenzhenStandard.IfcClassificationPrefix + Name : null;
    }

    [DataContract]
    internal sealed class StandardAttribute
    {
        private static readonly Regex Interval = new Regex(@"^(?<min>-?\d+(?:\.\d+)?)~(?<max>-?\d+(?:\.\d+)?)$");
        private static readonly Regex LowerBound = new Regex(@"^>(?<inclusive>=?)(?<min>-?\d+(?:\.\d+)?)$");
        private static readonly Regex OpenClosed = new Regex(@"^\(>(?<min>-?\d+(?:\.\d+)?)且<=(?<max>-?\d+(?:\.\d+)?)\)$");
        private static readonly Regex Prefix = new Regex("^s\"([^\"]+)\"$");
        private static readonly Regex Suffix = new Regex("^e\"[^\"]+\"(?:\\|e\"[^\"]+\")*$");

        [DataMember(Name = "name", IsRequired = true)]
        public string Name { get; private set; } = "";
        [DataMember(Name = "filedType", IsRequired = true)]
        public string FieldType { get; private set; } = "";
        [DataMember(Name = "source")]
        public string? Source { get; private set; }
        [DataMember(Name = "unit")]
        public string? Unit { get; private set; }
        [DataMember(Name = "revitParam")]
        public string? RevitParam { get; private set; }
        [DataMember(Name = "range")]
        public string? Range { get; private set; }
        [DataMember(Name = "enum")]
        public string[]? Enum { get; private set; }
        [DataMember(Name = "example")]
        public string? Example { get; private set; }

        internal bool IsNumeric => FieldType == "数值";
        internal bool IsNumber => Source == "[Type]>='NUMBER'";
        internal string TypeLabel => IsNumeric ? (IsNumber ? "数值 NUMBER" : "数值 REAL") : "文字 STRING";
        internal string RuleLabel => Enum != null ? string.Join(" / ", Enum) : DisplayRange();
        // The MVDLite checks specify value types and ranges. These are input conventions
        // for numeric attributes that have no unit in the supplied mapping.
        internal string DisplayUnit => !IsNumeric ? "" : !string.IsNullOrEmpty(Unit) ? Unit! : Name switch
        {
            "额定电压" => "V",
            "额定功率" => "kW",
            "额定电流" => "A",
            "风量" => "m³/h",
            "质量" => "kg",
            "运行质量" => "kg",
            "风机全压" => "Pa",
            "机外余压" => "Pa",
            "转速" => "r/min",
            "风机效率" => "%",
            "单位风量耗功率" => "W/(m³/h)",
            "风速" => "m/s",
            "长度" => "mm",
            "宽度" => "mm",
            "高度" => "mm",
            "厚度" => "mm",
            "外径" => "mm",
            "公称直径" => "mm",
            "壁厚" => "mm",
            _ => ""
        };
        internal string SourceName => string.IsNullOrWhiteSpace(RevitParam) ? Name : RevitParam!;

        internal bool IsSupported()
        {
            if (string.IsNullOrWhiteSpace(Name) || (FieldType != "数值" && FieldType != "文字") ||
                (!string.IsNullOrEmpty(Unit) && (Unit != "mm" || !IsNumeric)) ||
                (Enum != null && (IsNumeric || Enum.Length == 0 || Enum.Any(string.IsNullOrWhiteSpace))))
                return false;
            if (string.IsNullOrEmpty(Range))
                return true;
            if (!IsNumeric)
                return Prefix.IsMatch(Range!) || Suffix.IsMatch(Range!);
            var interval = Interval.Match(Range!);
            var open = OpenClosed.Match(Range!);
            return (interval.Success && Bound(interval, "min") <= Bound(interval, "max")) ||
                   (open.Success && Bound(open, "min") < Bound(open, "max")) ||
                   LowerBound.IsMatch(Range!);
        }

        internal string? Validate(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return "缺项 / 空值";
            if (Enum != null && !Enum.Contains(value, StringComparer.Ordinal))
                return "可选值 " + RuleLabel;
            if (IsNumeric)
            {
                if (!TryNumber(value!, out var number))
                    return "请输入有效的" + TypeLabel;
                if (!string.IsNullOrEmpty(Range) && !WithinRange(Range!, number))
                    return "数值应满足 " + RuleLabel;
            }
            else if (!string.IsNullOrEmpty(Range))
            {
                var prefix = Prefix.Match(Range!);
                if (prefix.Success && !value!.StartsWith(prefix.Groups[1].Value, StringComparison.Ordinal))
                    return RuleLabel;
                if (Suffix.IsMatch(Range!) && !Range!.Split('|').Any(item => value!.EndsWith(item.Substring(2, item.Length - 3), StringComparison.Ordinal)))
                    return RuleLabel;
            }
            return null;
        }

        internal bool MatchesValue(string expected, string? actual)
        {
            if (!IsNumeric)
                return expected == actual;
            return actual != null && TryNumber(expected, out var input) && TryNumber(actual, out var stored) &&
                Math.Abs(input - stored) <= Math.Max(1, Math.Abs(input)) * 1e-12;
        }

        internal static bool TryNumber(string value, out double number)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
                   !double.IsNaN(number) && !double.IsInfinity(number);
        }

        private static double Bound(Match match, string group) =>
            double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

        private static bool WithinRange(string range, double value)
        {
            var interval = Interval.Match(range);
            if (interval.Success)
                return value >= Bound(interval, "min") && value <= Bound(interval, "max");
            var lower = LowerBound.Match(range);
            if (lower.Success)
                return lower.Groups["inclusive"].Length == 1 ? value >= Bound(lower, "min") : value > Bound(lower, "min");
            var open = OpenClosed.Match(range);
            return open.Success && value > Bound(open, "min") && value <= Bound(open, "max");
        }

        private string DisplayRange()
        {
            if (string.IsNullOrEmpty(Range))
                return "";
            var prefix = Prefix.Match(Range!);
            if (prefix.Success)
                return "必须以 " + prefix.Groups[1].Value + " 开头";
            if (Suffix.IsMatch(Range!))
                return "必须以 " + string.Join(" 或 ", Range!.Split('|').Select(item => item.Substring(2, item.Length - 3))) + " 结尾";
            return Range!;
        }
    }

    internal sealed class IdentifierReading
    {
        internal IdentifierReading(string field, string? value, StandardNode? match, string? issue = null, string? target = null)
        {
            Field = field;
            Value = value;
            Match = match;
            Issue = issue;
            Target = target ?? field;
        }

        internal string Field { get; }
        internal string? Value { get; }
        internal StandardNode? Match { get; }
        internal string? Issue { get; }
        internal bool FromNamedParameter => Field != Target;
        internal string Target { get; }

        internal (string? Issue, string? WriteValue) Plan(StandardNode? match, bool manual, bool exactName)
        {
            if (Issue != null)
                return (Issue, null);
            if (match?.IfcIdentifier == null)
                return ("请选择检测规则允许的中文标签", null);
            if (manual)
                return (Match == match ? null : "待写入标识", match.IfcIdentifier);
            if (Match == match)
                return (null, FromNamedParameter ? match.IfcIdentifier : null);
            if (!exactName || Value != null)
                return ("请选择标识", null);
            return ("待写入标识", match.IfcIdentifier);
        }
    }

    internal sealed class StandardMatcher
    {
        private readonly ILookup<string, StandardNode> _names;
        private readonly ILookup<string, StandardNode> _aliases;
        private readonly (string Token, StandardNode Node)[] _keywords;
        private readonly Dictionary<string, StandardNode> _byName;
        private readonly bool _isHvac;

        internal StandardMatcher(IEnumerable<StandardNode> nodes)
        {
            var all = nodes.ToArray();
            _isHvac = all.FirstOrDefault()?.Major == "通风空调·燃气";
            _byName = all.ToDictionary(node => node.Name, StringComparer.Ordinal);
            _names = all.ToLookup(node => Normalize(node.Name));
            _aliases = all.SelectMany(node => (node.Aliases ?? Array.Empty<string>())
                .Where(alias => !string.IsNullOrWhiteSpace(alias))
                .Select(alias => (Alias: Normalize(alias), Node: node))).ToLookup(pair => pair.Alias, pair => pair.Node);
            _keywords = all.Where(node => !string.IsNullOrEmpty(node.Parent))
                .Select(node => (Token: KeywordText(Normalize(node.Name), node.Identifier), Node: node))
                .Where(pair => pair.Token.Length >= 3 || (pair.Node.Major == "给排水" && pair.Node.IsIfcLabel &&
                    pair.Token.Length == 2 && pair.Token.EndsWith("阀", StringComparison.Ordinal)))
                .OrderByDescending(pair => pair.Token.Length).ToArray();
        }

        internal StandardNode[] Match(string family, string type, string identifier, string? ancestor = null,
            params string[] contextKeywords)
        {
            string typeName = Normalize(type);
            string familyName = Normalize(family);
            foreach (var candidates in new[] { _names[typeName], _aliases[typeName], _names[familyName], _aliases[familyName] })
            {
                var applicable = candidates.Where(IsApplicable).Distinct().ToArray();
                if (applicable.Length > 0)
                    return applicable;
            }

            // Only broaden keyword suggestions. A model name still has to match the original
            // catalog entry exactly before it can supply an identifier automatically.
            familyName = KeywordText(familyName, identifier);
            typeName = KeywordText(typeName, identifier);
            if (_isHvac && identifier == "深圳构件标识" && familyName.EndsWith("多联机", StringComparison.Ordinal) &&
                (typeName.StartsWith("室内机", StringComparison.Ordinal) || typeName.StartsWith("室外机", StringComparison.Ordinal)))
                typeName = "多联机" + typeName;

            int bestLength = 0;
            var best = new List<StandardNode>();
            foreach (var keyword in _keywords)
            {
                if (keyword.Token.Length < bestLength)
                    break;
                if (!IsApplicable(keyword.Node) ||
                    (!typeName.Contains(keyword.Token) && !familyName.Contains(keyword.Token)))
                    continue;
                bestLength = keyword.Token.Length;
                best.Add(keyword.Node);
            }
            if (best.Count > 0)
                return best.Distinct().ToArray();

            return contextKeywords.SelectMany(term => _names[Normalize(term)])
                .Where(IsApplicable).Distinct().ToArray();

            bool IsApplicable(StandardNode node) => node.Identifier == identifier && IsDescendant(node, ancestor);
        }

        internal StandardNode[] MatchRules(string family, string type, string identifier, string? ancestor = null,
            params string[] contextKeywords)
        {
            var matched = Match(family, type, identifier, ancestor, contextKeywords)
                .Where(node => node.HasRules).ToArray();
            if (matched.Length > 0 || ancestor == null || !_byName.TryGetValue(ancestor, out var fallback) ||
                fallback.Identifier != identifier || !fallback.HasRules)
                return matched;
            return new[] { fallback };
        }

        internal StandardNode? MatchIfcLabel(string? label, string identifier, string? ancestor) =>
            label != null && _byName.TryGetValue(label, out var node) &&
            node.IsIfcLabel && node.Identifier == identifier && IsDescendant(node, ancestor) ? node : null;

        internal IdentifierReading ReadIdentifier(string identifier, string? ancestor,
            Func<string, (string? Value, string? Issue)> read)
        {
            IdentifierReading? target = null;
            string? conflict = null;
            foreach (string field in ShenzhenStandard.ClassificationFields)
            {
                var (value, issue) = read(field);
                if (issue != null)
                {
                    if (field == ShenzhenStandard.IfcClassificationParameter)
                        conflict = issue;
                    continue;
                }
                var label = ShenzhenStandard.ReadIfcLabel(value);
                var match = MatchIfcLabel(label, identifier, ancestor);
                if (match != null)
                    return new IdentifierReading(field, label, match);

                // Fix a stale Shenzhen label in place. Leave fields owned by other systems alone.
                if (value?.TrimStart().StartsWith(ShenzhenStandard.IfcClassificationPrefix, StringComparison.OrdinalIgnoreCase) == true)
                    target = new IdentifierReading(field, label, null);
                else if (target == null && string.IsNullOrWhiteSpace(value))
                    target = new IdentifierReading(field, null, null);
            }

            target ??= new IdentifierReading(ShenzhenStandard.IfcClassificationParameter, null, null,
                conflict ?? "IFC 导出参数已被其他分类体系使用");
            // Older projects can have a Chinese display parameter without an IFC export field.
            var named = read(identifier);
            var existing = ShenzhenStandard.ReadIfcLabel(named.Value);
            var source = MatchIfcLabel(existing, identifier, ancestor);
            if (existing != null && named.Issue == null && (source != null || target.Value == null))
                return new IdentifierReading(identifier, existing, source, target.Issue, target.Field);
            return target;
        }

        internal IEnumerable<StandardNode> IfcLabels(string identifier, string? ancestor) =>
            _byName.Values.Where(node => node.IsIfcLabel && node.Identifier == identifier && IsDescendant(node, ancestor));

        internal static bool IsExactName(StandardNode node, string family, string type) =>
            Normalize(node.Name) == Normalize(type) || Normalize(node.Name) == Normalize(family);

        private bool IsDescendant(StandardNode node, string? ancestor)
        {
            if (ancestor == null)
                return true;
            while (node.Name != ancestor)
            {
                if (string.IsNullOrEmpty(node.Parent) || !_byName.TryGetValue(node.Parent!, out var parent))
                    return false;
                node = parent;
            }
            return true;
        }

        private static string Normalize(string text) => text.Trim().Normalize(System.Text.NormalizationForm.FormKC).ToUpperInvariant();

        private string KeywordText(string name, string identifier)
        {
            if (!_isHvac || identifier != "深圳构件标识")
                return name;
            string compact = Regex.Replace(name, @"[\s_·/()-]+", "");
            compact = compact.Replace("轴流风机", "轴流式风机").Replace("多联机空调室", "多联机室");
            compact = Regex.Replace(compact, "风机盘管(?!机组)", "风机盘管机组");
            return Regex.Replace(compact, "空气处理机组?", "空调机组");
        }
    }
}
