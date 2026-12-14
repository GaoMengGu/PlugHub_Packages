using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;

namespace PlugHub.ShenzhenParameters
{
    internal sealed class ModelItem
    {
        internal ModelItem(Element element)
        {
            Element = element;
            Key = element.Id.IntegerValue;
            Category = element.Category.Name;
            var type = element.Document.GetElement(element.GetTypeId()) as ElementType;
            CategoryId = (BuiltInCategory)element.Category.Id.IntegerValue;
            Family = type?.FamilyName ?? Category;
            Type = type?.Name ?? element.Name ?? Category;
            LeafName = element is MEPSystem ? $"{element.Name} · {Key}" : "构件 " + Key;
            ClassificationType = Type;
            if (element is SpatialElement)
                ClassificationType = element.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? Type;
            else if (element is Level)
                ClassificationType = element.Name ?? Type;
            Identifier = element is SpatialElement || element is Level ? "深圳空间标识" :
                element is MEPSystem || element is ElectricalSystem ? "深圳系统标识" :
                element is ProjectInfo ? "深圳建筑标识" : "深圳构件标识";
            if (CategoryId == BuiltInCategory.OST_DuctFitting || CategoryId == BuiltInCategory.OST_DuctAccessory)
            {
                MatchContext = new[] { "三通", "弯头", "变径管", "静压箱", "风管接头" }
                    .Where(term => Type.Contains(term) || Family.Contains(term))
                    .Select(term => term.Length == 2 ? "风管" + term : term).ToArray();
            }
            else if (IsDuct)
            {
                MatchContext = new[] { "镀锌钢板", "不锈钢", "普通钢板", "铝合金", "彩色喷涂钢板" }
                    .Where(term => Type.Contains(term) || Family.Contains(term)).Select(term => term + "风管").ToArray();
            }
            else if (IsPipe)
            {
                // A pipe in an HVAC model is usually a water line. Explicit gas rules and
                // existing labels still take precedence over this attribute fallback.
                MatchContext = new[] { "水管道" };
            }
            else if (CategoryId == BuiltInCategory.OST_PipeFitting)
            {
                MatchContext = new[] { "三通", "四通", "弯头", "管帽" }
                    .Where(term => Type.Contains(term) || Family.Contains(term)).ToArray();
            }
        }

        internal Element Element { get; }
        internal int Key { get; }
        internal string Category { get; }
        internal BuiltInCategory CategoryId { get; }
        internal string Family { get; }
        internal string Type { get; }
        internal string Identifier { get; }
        private bool IsDuct => CategoryId == BuiltInCategory.OST_DuctCurves || CategoryId == BuiltInCategory.OST_FlexDuctCurves;
        private bool IsPipe => CategoryId == BuiltInCategory.OST_PipeCurves || CategoryId == BuiltInCategory.OST_FlexPipeCurves;
        private bool IsMepComponent => Element is FamilyInstance || Element is DirectShape || Element is MEPCurve ||
            Element is FabricationPart || Element is InsulationLiningBase || IsPipe || IsDuct ||
            CategoryId == BuiltInCategory.OST_MechanicalEquipment || CategoryId == BuiltInCategory.OST_DuctTerminal ||
            CategoryId == BuiltInCategory.OST_DuctAccessory || CategoryId == BuiltInCategory.OST_PipeFitting ||
            CategoryId == BuiltInCategory.OST_PipeAccessory || CategoryId == BuiltInCategory.OST_Sprinklers ||
            CategoryId == BuiltInCategory.OST_PlumbingFixtures || CategoryId == BuiltInCategory.OST_FabricationPipework ||
            CategoryId == BuiltInCategory.OST_PipeInsulations;
        internal string[] MatchContext { get; } = Array.Empty<string>();
        internal StandardNode[] Candidates { get; set; } = Array.Empty<StandardNode>();
        internal IdentifierReading IdentifierReading { get; set; } = new IdentifierReading(ShenzhenStandard.IfcClassificationParameter, null, null);
        internal StandardNode? ManualMatch { get; set; }
        internal StandardNode? Match => ManualMatch ?? IdentifierReading.Match ?? (Candidates.Length == 1 ? Candidates[0] : null);
        internal (string? Value, string? Issue, ParameterWrite? Write) IdentifierStatus { get; set; }
        internal bool MissingSystem { get; set; }
        internal List<AttributeState> Attributes { get; set; } = new List<AttributeState>();

        // A valid model value may still need to be copied to a project or IFC parameter.
        // System connectivity is checked separately from parameter completeness.
        internal bool HasIdentifierValue => ManualMatch == null &&
            IdentifierReading.Match != null && IdentifierStatus.Issue == null;

        internal bool IsAssigned(Func<AttributeState, string?> getDraft) => Match != null &&
            (!Match.IdentifierRequired || HasIdentifierValue) &&
            Attributes.All(state => (state.OtherDuctShape || state.HasModelValue) && getDraft(state) == null);

        internal string? RuleAncestor(string major)
        {
            if (Element is Level)
                return "楼层";
            if (Element is SpatialElement)
                return "空间";
            if (major == "通风空调·燃气")
            {
                if (Element is MEPSystem) return "系统";
                if (IsDuct) return "通风管道";
                if (CategoryId == BuiltInCategory.OST_DuctFitting) return "通风管道附件";
            }
            else if (major == "给排水")
            {
                if (IsPipe) return "水管道";
                if (Element is Autodesk.Revit.DB.Plumbing.PipingSystem) return "给水排水系统";
            }
            else if (major == "电气·智能化")
            {
                if (CategoryId == BuiltInCategory.OST_CableTray) return "电缆桥架";
                if (CategoryId == BuiltInCategory.OST_CableTrayFitting) return "电缆桥架配件";
            }
            else
                return null;

            // In discipline-specific MEP files the top-level element rule applies even
            // when a custom family or equipment model number has no catalog match.
            return IsMepComponent ? "构件" : null;
        }

        internal string ClassificationType { get; }
        internal bool IsLevel => Element is Level;
        internal string LeafName { get; }

        internal bool MatchesSearch(string query)
        {
            bool Contains(string? text) => text?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            return Contains(Category) || Contains(Family) || Contains(ClassificationType) ||
                Contains(LeafName) || Contains(Key.ToString(CultureInfo.InvariantCulture)) ||
                Contains(Match?.Name) || Contains(IdentifierReading.Value);
        }

        internal bool ConfirmsIfcLabel(StandardNode node) =>
            StandardMatcher.IsExactName(node, Family, ClassificationType) ||
            (node.Name == "电缆桥架配件" && CategoryId == BuiltInCategory.OST_CableTrayFitting) ||
            (node.Name == "电缆桥架" && CategoryId == BuiltInCategory.OST_CableTray);
    }

    internal sealed class AttributeState
    {
        internal AttributeState(ModelItem item, StandardAttribute rule, string? value, string source,
            string? issue, bool needsCopy)
        {
            Item = item;
            Rule = rule;
            Value = value;
            Source = source;
            Issue = issue;
            NeedsCopy = needsCopy;
        }

        internal ModelItem Item { get; }
        internal StandardAttribute Rule { get; }
        internal string? Value { get; }
        internal string Source { get; }
        internal string? Issue { get; }
        internal bool NeedsCopy { get; }
        internal bool NeedsParameter { get; set; }
        internal bool OtherDuctShape { get; set; }
        internal bool HasModelValue => Issue == null && !string.IsNullOrWhiteSpace(Value);
        internal string InputUnit => Rule.DisplayUnit;
    }

    internal sealed class ParameterWrite
    {
        internal ParameterWrite(ModelItem item, string name, ParameterType type, string? value, StandardAttribute? rule = null)
        {
            Item = item;
            Name = name;
            Type = type;
            Value = value;
            Rule = rule;
        }

        internal ParameterWrite(AttributeState state, string? value, bool overwrite = false)
            : this(state.Item, state.Rule.Name, StorageTypeFor(state.Rule), value, state.Rule)
        {
            Overwrite = overwrite;
        }

        internal bool Overwrite { get; }

        internal static ParameterType StorageTypeFor(StandardAttribute rule) => !rule.IsNumeric
            ? ParameterType.Text : rule.DisplayUnit == "mm" ? ParameterType.Length : ParameterType.Number;

        internal ModelItem Item { get; }
        internal string Name { get; }
        internal ParameterType Type { get; }
        internal string? Value { get; }
        internal StandardAttribute? Rule { get; }
    }
}
