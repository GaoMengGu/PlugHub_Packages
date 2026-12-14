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
            if (value == null || !value.StartsWith(IfcClassificationPrefix, StringComparison.Ordinal))
                return null;
            string label = value.Substring(IfcClassificationPrefix.Length);
            int description = label.LastIndexOf(':');
            return (description < 0 ? label : label.Substring(0, description)).Trim();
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
            if (properties.Any(row => row.Name.IndexOfAny(new[] { '\t', '\r', '\n' }) >= 0))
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
                            attr.Name == IfcClassificationParameter || !attr.IsSupported()) ||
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
        internal string DisplayUnit => Unit ?? "";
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

    internal sealed class StandardMatcher
    {
        private readonly ILookup<string, StandardNode> _names;
        private readonly ILookup<string, StandardNode> _aliases;
        private readonly (string Token, StandardNode Node)[] _keywords;
        private readonly Dictionary<string, StandardNode> _byName;

        internal StandardMatcher(IEnumerable<StandardNode> nodes)
        {
            var all = nodes.ToArray();
            _byName = all.ToDictionary(node => node.Name, StringComparer.Ordinal);
            _names = all.ToLookup(node => Normalize(node.Name));
            _aliases = all.SelectMany(node => (node.Aliases ?? Array.Empty<string>())
                .Where(alias => !string.IsNullOrWhiteSpace(alias))
                .Select(alias => (Alias: Normalize(alias), Node: node))).ToLookup(pair => pair.Alias, pair => pair.Node);
            _keywords = all.Where(node => !string.IsNullOrEmpty(node.Parent))
                .Select(node => (Token: Normalize(node.Name), Node: node)).Where(pair => pair.Token.Length >= 3)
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
    }
}
