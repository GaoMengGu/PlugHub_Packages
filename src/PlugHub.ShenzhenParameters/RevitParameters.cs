using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;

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
            HvacAncestor = CategoryId == BuiltInCategory.OST_DuctCurves ? "通风管道" :
                CategoryId == BuiltInCategory.OST_DuctFitting || CategoryId == BuiltInCategory.OST_DuctAccessory
                    ? "通风管道附件" : null;
            if (HvacAncestor == "通风管道附件")
            {
                MatchContext = new[] { "三通", "弯头", "变径管", "静压箱", "风管接头" }
                    .Where(term => Type.Contains(term) || Family.Contains(term))
                    .Select(term => term.Length == 2 ? "风管" + term : term).ToArray();
            }
            if (HvacAncestor == "通风管道")
            {
                MatchContext = new[] { "镀锌钢板", "不锈钢", "普通钢板", "铝合金", "彩色喷涂钢板" }
                    .Where(term => Type.Contains(term) || Family.Contains(term)).Select(term => term + "风管").ToArray();
            }
            if (CategoryId == BuiltInCategory.OST_PipeFitting)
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
        internal string? HvacAncestor { get; }
        internal string[] MatchContext { get; } = Array.Empty<string>();
        internal StandardNode[] Candidates { get; set; } = Array.Empty<StandardNode>();
        internal IdentifierReading IdentifierReading { get; set; } = new IdentifierReading(ShenzhenStandard.IfcClassificationParameter, null, null);
        internal StandardNode? ManualMatch { get; set; }
        internal StandardNode? Match => ManualMatch ?? IdentifierReading.Match ?? (Candidates.Length == 1 ? Candidates[0] : null);
        internal (string? Value, string? Issue, ParameterWrite? Write) IdentifierStatus { get; set; }
        internal bool MissingSystem { get; set; }
        internal List<AttributeState> Attributes { get; set; } = new List<AttributeState>();

        internal string? RuleAncestor(string major)
        {
            if (Element is Level)
                return "楼层";
            if (Element is SpatialElement)
                return "空间";
            if (major == "通风空调·燃气")
                return Element is MEPSystem ? "系统" : HvacAncestor;
            if (major == "给排水")
            {
                if (CategoryId == BuiltInCategory.OST_PipeCurves || CategoryId == BuiltInCategory.OST_FlexPipeCurves)
                    return "水管道";
                if (Element is Autodesk.Revit.DB.Plumbing.PipingSystem) return "给水排水系统";
                // The plumbing rules check top-level IfcElements even when the supplier's
                // family name is unknown. Pipe fittings can also represent valves or expansion joints.
                if (Element is FamilyInstance || Element is DirectShape || CategoryId == BuiltInCategory.OST_PipeFitting ||
                    CategoryId == BuiltInCategory.OST_PipeAccessory || CategoryId == BuiltInCategory.OST_Sprinklers ||
                    CategoryId == BuiltInCategory.OST_PlumbingFixtures || CategoryId == BuiltInCategory.OST_MechanicalEquipment ||
                    CategoryId == BuiltInCategory.OST_FabricationPipework || CategoryId == BuiltInCategory.OST_PipeInsulations)
                    return "构件";
            }
            if (major == "电气·智能化")
            {
                if (CategoryId == BuiltInCategory.OST_CableTray) return "电缆桥架";
                if (CategoryId == BuiltInCategory.OST_CableTrayFitting) return "电缆桥架配件";
            }
            return null;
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

    internal sealed class RevitParameters
    {
        private static readonly HashSet<BuiltInCategory> NonReportCategories = new HashSet<BuiltInCategory>
        {
            BuiltInCategory.OST_HVAC_Zones, BuiltInCategory.OST_LegendComponents, BuiltInCategory.OST_PreviewLegendComponents,
            BuiltInCategory.OST_Sheets, BuiltInCategory.OST_Cameras, BuiltInCategory.OST_Camera_Lines,
            BuiltInCategory.OST_TopographyContours, BuiltInCategory.OST_SecondaryTopographyContours,
            BuiltInCategory.OST_SunPath1, BuiltInCategory.OST_SunPath2
        };

        private static readonly Dictionary<string, BuiltInParameter> SourceBuiltIns =
            new Dictionary<string, BuiltInParameter>(StringComparer.Ordinal)
            {
                ["矩形风管宽度"] = BuiltInParameter.RBS_CURVE_WIDTH_PARAM,
                ["矩形风管高度"] = BuiltInParameter.RBS_CURVE_HEIGHT_PARAM,
                ["圆形风管直径"] = BuiltInParameter.RBS_CURVE_DIAMETER_PARAM,
                ["长度"] = BuiltInParameter.CURVE_ELEM_LENGTH,
                ["保温隔热层厚度"] = BuiltInParameter.RBS_INSULATION_THICKNESS,
                ["型号规格"] = BuiltInParameter.ALL_MODEL_MODEL,
                ["编号"] = BuiltInParameter.ALL_MODEL_MARK,
                ["材质"] = BuiltInParameter.MATERIAL_ID_PARAM,
                ["主体材质"] = BuiltInParameter.MATERIAL_ID_PARAM
            };

        private readonly Document _document;
        private Dictionary<string, List<BindingInfo>> _bindings;
        private readonly Dictionary<string, List<BindingInfo>> _legacy = new Dictionary<string, List<BindingInfo>>(StringComparer.Ordinal);
        private readonly Dictionary<(int, string), string> _writeIssues = new Dictionary<(int, string), string>();

        internal RevitParameters(Document document)
        {
            _document = document;
            _bindings = ReadBindings();
        }

        internal static List<ModelItem> GetModel(UIDocument uiDocument)
        {
            var doc = uiDocument.Document;
            var selected = uiDocument.Selection.GetElementIds();
            IEnumerable<Element> candidates = selected.Count > 0
                ? selected.Select(id => doc.GetElement(id))
                : new FilteredElementCollector(doc).WhereElementIsNotElementType();
            return candidates.Where(element => element?.Category != null && !(element is ElementType) &&
                    !element.ViewSpecific && !(element is RevitLinkInstance) && !(element is Opening) &&
                    !(element is View) && !(element is Material) && !(element is AppearanceAssetElement) &&
                    !(element is BasePoint) && !(element is InternalOrigin) && !(element is SunAndShadowSettings) &&
                    !(element is Zone) && !(element is Autodesk.Revit.DB.Analysis.AnalysisDisplayStyle) &&
                    !(element is Autodesk.Revit.DB.Plumbing.PipeSegment) &&
                    !NonReportCategories.Contains((BuiltInCategory)element.Category.Id.IntegerValue) &&
                    (!(element is FamilyInstance instance) || instance.SuperComponent == null) &&
                    (element.Category.CategoryType == CategoryType.Model ||
                     element is ProjectInfo || element is Level || element is MEPSystem || element is ElectricalSystem))
                .Select(element => new ModelItem(element)).ToList();
        }

        internal void ReadIdentifier(ModelItem item, StandardMatcher matcher, string major)
        {
            var type = _document.GetElement(item.Element.GetTypeId());
            item.IdentifierReading = matcher.ReadIdentifier(item.Identifier, item.RuleAncestor(major), name =>
            {
                var instance = ReadText(item.Element, name);
                return instance.Issue != null || !string.IsNullOrWhiteSpace(instance.Value) || type == null
                    ? instance : ReadText(type, name);
            });
        }

        private static (string? Value, string? Issue) ReadText(Element element, string name)
        {
            var parameters = element.GetParameters(name);
            if (parameters.Count > 1)
                return (null, $"「{name}」参数重名");
            var parameter = parameters.FirstOrDefault();
            if (parameter != null && parameter.StorageType != StorageType.String)
                return (null, $"「{name}」须为文字类型");
            return (parameter?.AsString(), null);
        }

        internal void Inspect(ModelItem item)
        {
            item.Attributes.Clear();
            item.IdentifierStatus = InspectIdentifier(item);
            item.MissingSystem = item.Match?.RequiresSystem == true && !HasSystem(item.Element);
            if (!(item.Match is StandardNode node))
                return;

            if (node.Attrs.Length == 0)
                return;

            var type = _document.GetElement(item.Element.GetTypeId());
            var instanceParameters = ParametersByName(item.Element);
            var typeParameters = type == null ? null : ParametersByName(type);
            foreach (var rule in node.Attrs)
            {
                var required = ParameterWrite.StorageTypeFor(rule);
                var target = GetTarget(item.Element, rule.Name, required);
                var value = ReadValue(target, rule, false, out var targetIssue);
                string? issue = targetIssue ?? rule.Validate(value);
                _writeIssues.TryGetValue((item.Key, rule.Name), out var writeIssue);
                if (target?.HasValue == true && (issue == null || !string.IsNullOrWhiteSpace(value) || targetIssue != null))
                {
                    item.Attributes.Add(new AttributeState(item, rule, value, rule.Name, writeIssue ?? issue, false));
                    continue;
                }

                string sourceName = rule.SourceName;
                var legacy = LegacySource(item.Element, rule.Name, required);
                if (legacy != null)
                {
                    value = ReadValue(legacy, rule, false, out var sourceIssue);
                    sourceName = legacy.Definition.Name;
                    issue = sourceIssue ?? rule.Validate(value);
                }
                else if (item.Element is Duct duct && type is MEPCurveType ductType &&
                    rule.DisplayUnit == "mm" && IsDuctDimension(rule.Name))
                {
                    value = ReadDuctDimension(duct, ductType.Shape, rule.Name);
                    sourceName = "Revit 风管尺寸";
                    issue = rule.Validate(value);
                }
                else
                {
                    foreach (var source in FindSources(item.Element, type, instanceParameters, typeParameters, rule))
                    {
                        value = ReadValue(source, rule, true, out var sourceIssue);
                        sourceName = source.Definition.Name;
                        issue = sourceIssue ?? rule.Validate(value);
                        if (issue == null)
                            break;
                    }
                }
                if (issue != null && (rule.Name == "材质" || rule.Name == "主体材质"))
                {
                    var materials = item.Element.GetMaterialIds(false);
                    if (materials.Count == 1 && _document.GetElement(materials.Single()) is Material material)
                    {
                        value = material.Name;
                        sourceName = "构件材料";
                        issue = rule.Validate(value);
                    }
                }
                if (issue == null && target != null && target.IsReadOnly)
                    issue = "目标参数只读";
                bool needsCopy = issue == null;
                if (target == null && !needsCopy && writeIssue == null && string.IsNullOrWhiteSpace(value))
                    issue = "缺少参数及有效值";
                item.Attributes.Add(new AttributeState(item, rule, value, sourceName, writeIssue ?? issue,
                    needsCopy) { NeedsParameter = target == null && legacy == null });
            }
        }

        private Parameter? LegacySource(Element element, string name, ParameterType type)
        {
            if (!_legacy.TryGetValue(name, out var entries))
                return null;
            return entries.Where(binding => binding.Accepts(type) && binding.AppliesTo(element.Category))
                .Select(binding => binding.GetParameter(element)).FirstOrDefault(parameter => parameter?.HasValue == true &&
                    (type != ParameterType.Text || !string.IsNullOrWhiteSpace(parameter.AsString())));
        }

        private static bool IsDuctDimension(string name) =>
            name == "矩形风管宽度" || name == "矩形风管高度" || name == "圆形风管直径";

        private static string? ReadDuctDimension(Duct duct, ConnectorProfileType shape, string name)
        {
            double? length = name switch
            {
                "矩形风管宽度" when shape == ConnectorProfileType.Rectangular => duct.Width,
                "矩形风管高度" when shape == ConnectorProfileType.Rectangular => duct.Height,
                "圆形风管直径" when shape == ConnectorProfileType.Round => duct.Diameter,
                _ => (double?)null
            };
            return length.HasValue
                ? UnitUtils.ConvertFromInternalUnits(length.Value, DisplayUnitType.DUT_MILLIMETERS)
                    .ToString("G15", CultureInfo.InvariantCulture)
                : null;
        }

        private static bool HasSystem(Element element)
        {
            if (element is MEPCurve curve)
                return curve.MEPSystem != null;
            return element is FamilyInstance instance &&
                instance.MEPModel?.ConnectorManager?.Connectors.Cast<Connector>()
                    .Any(connector => (connector.Domain == Domain.DomainHvac || connector.Domain == Domain.DomainPiping) &&
                        connector.MEPSystem != null) == true;
        }

        internal void WriteIfcPropertySet(TextWriter writer, IEnumerable<AttributeState> states)
        {
            var properties = states.GroupBy(state => state.Rule.Name, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal).Select(group =>
                {
                    var type = ParameterWrite.StorageTypeFor(group.First().Rule);
                    var ifcType = ShenzhenStandard.IfcPropertyType(group.Select(state => state.Rule), type.ToString());
                    return (Name: group.Key, Type: ifcType);
                }).ToArray();
            ShenzhenStandard.WriteIfcPropertySet(writer, properties);
        }

        private (string? Value, string? Issue, ParameterWrite? Write) InspectIdentifier(ModelItem item)
        {
            if (item.Match?.IdentifierRequired == false)
                return default;
            var reading = item.IdentifierReading;
            var match = item.Match;
            var (issue, value) = reading.Plan(match, item.ManualMatch != null, match != null && item.ConfirmsIfcLabel(match));
            if (value == null)
                return (reading.Value, issue, null);
            _writeIssues.TryGetValue((item.Key, reading.Target), out var writeIssue);
            return (reading.Value, writeIssue ?? issue, new ParameterWrite(item, reading.Target, ParameterType.Text, value));
        }

        internal IReadOnlyCollection<ParameterWrite> Write(IReadOnlyCollection<ParameterWrite> requests, string batchName, Action<int, int>? progress = null)
        {
            if (requests.Count == 0)
                return Array.Empty<ParameterWrite>();
            _bindings = ReadBindings();
            var application = _document.Application;
            string originalPath = application.SharedParametersFilename;
            string temporaryPath = Path.GetTempFileName();
            var written = new List<ParameterWrite>();
            int processed = 0;
            try
            {
                File.WriteAllText(temporaryPath, "# Revit shared parameters\r\n*META\tVERSION\tMINVERSION\r\nMETA\t2\t1\r\n" +
                    "*GROUP\tID\tNAME\r\n*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\r\n");
                application.SharedParametersFilename = temporaryPath;
                var definitions = application.OpenSharedParameterFile()?.Groups.Create("深圳智能赋参")
                    ?? throw new InvalidOperationException("无法打开临时共享参数文件。");

                using (var transaction = new Transaction(_document, batchName))
                {
                    if (transaction.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException("无法启动 Revit 写入事务。");
                    var options = transaction.GetFailureHandlingOptions();
                    options.SetForcedModalHandling(true);
                    options.SetClearAfterRollback(true);
                    transaction.SetFailureHandlingOptions(options);
                    foreach (var group in requests.GroupBy(request => request.Name, StringComparer.Ordinal))
                    {
                        written.AddRange(WriteGroup(group.Key, group.ToArray(), definitions));
                        processed += group.Count();
                        progress?.Invoke(processed, requests.Count);
                    }

                    if (written.Count == 0)
                        transaction.RollBack();
                    else if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit 未提交写入事务，请检查项目状态后重试。");
                }
            }
            finally
            {
                try { application.SharedParametersFilename = originalPath; }
                finally { File.Delete(temporaryPath); }
                _bindings = ReadBindings();
            }
            return written;
        }

        private IReadOnlyCollection<ParameterWrite> WriteGroup(string name, ParameterWrite[] requests, DefinitionGroup definitions)
        {
            using (var sub = new SubTransaction(_document))
            {
                if (sub.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("无法启动参数写入事务。");
                var written = new List<ParameterWrite>();
                try
                {
                    var type = requests[0].Type;
                    if (requests.Any(request => request.Type != type))
                        throw new InvalidOperationException("所选分类对同名参数要求不同的数据类型，请分批处理");
                    var applicable = new List<ParameterWrite>();
                    var needsBinding = new List<ParameterWrite>();
                    foreach (var request in requests)
                    {
                        var element = request.Item.Element;
                        if (GetTarget(element, name, type) == null)
                        {
                            if (!element.Category.AllowsBoundParameters)
                            {
                                SetIssue(request, "Revit 类别不支持项目参数绑定");
                                continue;
                            }
                            needsBinding.Add(request);
                        }
                        applicable.Add(request);
                    }
                    bool replacing = false;
                    if (needsBinding.Count > 0)
                    {
                        replacing = EnsureBinding(name, type, needsBinding, definitions);
                        _bindings = ReadBindings();
                    }
                    foreach (var request in applicable)
                    {
                        var parameter = GetTarget(request.Item.Element, name, type);
                        if (replacing && !request.Overwrite && request.Value != null && parameter?.HasValue == true)
                        {
                            // Automatic source suggestions must not overwrite a different value just migrated.
                            var saved = ReadValue(parameter, request.Rule!, false, out _);
                            if (!string.IsNullOrWhiteSpace(saved) && !request.Rule!.MatchesValue(request.Value, saved))
                                throw new InvalidOperationException($"构件 {request.Item.Key} 的原值与回填值不同，请手动填写「{name}」");
                        }
                        string? error = WriteInstance(request, parameter);
                        if (error == null)
                            written.Add(request);
                        else if (replacing)
                            throw new InvalidOperationException($"同名参数重建已撤销，构件 {request.Item.Key} · {error}");
                        else
                            SetIssue(request, error);
                    }
                    if (written.Count == 0)
                    {
                        sub.RollBack();
                        if (needsBinding.Count > 0)
                            _bindings = ReadBindings();
                        return Array.Empty<ParameterWrite>();
                    }
                    if (replacing)
                    {
                        _document.Regenerate();
                        foreach (var request in written.Where(row => row.Value != null))
                        {
                            var parameter = GetTarget(request.Item.Element, name, type);
                            var value = ReadValue(parameter, request.Rule!, false, out var issue);
                            if (issue != null || !request.Rule!.MatchesValue(request.Value!, value))
                                throw new InvalidOperationException($"构件 {request.Item.Key} 的值未能读回，已撤销重建");
                        }
                    }
                    if (sub.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("参数写入未提交");
                    foreach (var request in written)
                        _writeIssues.Remove((request.Item.Key, request.Name));
                    return written;
                }
                catch (Exception ex) when (!(ex is Autodesk.Revit.Exceptions.RegenerationFailedException) &&
                    (ex is Autodesk.Revit.Exceptions.ApplicationException || ex is InvalidOperationException || ex is ArgumentException))
                {
                    if (sub.GetStatus() == TransactionStatus.Started)
                        sub.RollBack();
                    _bindings = ReadBindings();
                    foreach (var request in requests)
                        SetIssue(request, ex.Message);
                    return Array.Empty<ParameterWrite>();
                }
            }
        }

        private string? WriteInstance(ParameterWrite request, Parameter? parameter)
        {
            var item = request.Item;
            if (request.Rule != null || item.ManualMatch == null)
                return WriteParameter(request, parameter);

            var named = FindInstanceParameter(item.Element, item.Identifier, ParameterType.Text);
            if (named == null || named.AsString() == item.ManualMatch.Name)
                return WriteParameter(request, parameter);

            // Keep an existing Chinese instance field and its IFC label in sync for this element.
            using var pair = new SubTransaction(_document);
            if (pair.Start() != TransactionStatus.Started)
                return "无法启动标识写入事务";
            var display = new ParameterWrite(item, item.Identifier, ParameterType.Text, item.ManualMatch.Name);
            var error = WriteParameter(request, parameter) ?? WriteParameter(display, named);
            if (error != null)
            {
                pair.RollBack();
                return error;
            }
            return pair.Commit() == TransactionStatus.Committed ? null : "标识写入未提交";
        }

        private static string? WriteParameter(ParameterWrite request, Parameter? parameter)
        {
            var element = request.Item.Element;
            if (parameter == null)
                return "目标实例参数缺失";
            if (request.Type != parameter.Definition.ParameterType)
                return "目标实例参数类型或单位不兼容";
            if (request.Rule == null && element.GetParameters(request.Name).Count != 1)
                return "IFC 导出参数重名";
            if (request.Value == null)
                return null;
            if (parameter.IsReadOnly)
                return "目标实例参数只读";
            if (element.GroupId != ElementId.InvalidElementId &&
                parameter.Definition is InternalDefinition definition && !definition.VariesAcrossGroups)
                return "组成员参数不能单独更改";
            try
            {
                return SetValue(parameter, request) ? null : "当前值或参数存储类型无法写入";
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                return ex.Message;
            }
        }

        // Called only for categories without an unambiguous instance target. A
        // same-name binding in another category must not make this one a conflict.
        private bool EnsureBinding(string name, ParameterType type, List<ParameterWrite> requests, DefinitionGroup definitions)
        {
            var categories = requests.Select(request => request.Item.Element.Category)
                .GroupBy(category => category.Id.IntegerValue).Select(group => group.First()).ToList();
            var existing = _bindings.TryGetValue(name, out var bindings) ? bindings : new List<BindingInfo>();
            var conflicts = existing.Where(binding => categories.Any(binding.AppliesTo)).ToArray();
            if (conflicts.Length == 0 && existing.Count == 1 && existing[0].Accepts(type))
            {
                categories.AddRange(existing[0].Categories);
                Rebind(existing[0], categories);
                return false;
            }
            foreach (var category in categories)
            {
                var bound = conflicts.Where(binding => binding.AppliesTo(category)).ToArray();
                if (bound.Length == 1 && bound[0].Accepts(type))
                    throw new InvalidOperationException($"「{category.Name}」已绑定「{name}」，但构件无法读取该参数");
            }
            var rule = requests[0].Rule;
            if (conflicts.Length > 0 && rule == null)
                throw new InvalidOperationException("IFC 标识字段绑定冲突，请检查项目参数");
            var guid = ParameterTargets.AvailableGuid(name, id => SharedParameterElement.Lookup(_document, id) != null);
            var preserved = new Dictionary<int, object>();
            bool varies = false;
            if (conflicts.Length > 0)
            {
                var manual = new HashSet<int>(requests.Where(request => request.Overwrite).Select(request => request.Item.Key));
                foreach (var old in conflicts)
                {
                    var affected = categories.Where(old.AppliesTo).ToList();
                    CheckReferences(old.Definition.Id);
                    SaveForReplacement(old, affected, rule!, manual, preserved);
                    varies |= old.IsInstance && old.Definition.VariesAcrossGroups;
                }
                foreach (var old in conflicts)
                {
                    var remaining = old.Categories.Where(bound => !categories.Any(category => category.Id == bound.Id)).ToList();
                    if (remaining.Count > 0)
                        Rebind(old, remaining);
                    else
                    {
                        var id = old.Definition.Id;
                        if (id.IntegerValue <= 0 || !(_document.GetElement(id) is ParameterElement))
                            throw new InvalidOperationException("只能重建项目绑定参数");
                        var deleted = _document.Delete(id);
                        if (deleted.Count != 1 || !deleted.Contains(id))
                            throw new InvalidOperationException("删除同名参数会影响其他元素，已撤销重建");
                    }
                }
                _document.Regenerate();
            }

            var target = CreateBinding(name, type, guid, categories, definitions, rule == null);
            if (varies && !target.Definition.VariesAcrossGroups)
                target.Definition.SetAllowVaryBetweenGroups(_document, true);
            foreach (var entry in preserved)
                RestoreValue(target, _document.GetElement(new ElementId(entry.Key)), entry.Value);
            return conflicts.Length > 0;
        }

        private CategorySet CategorySetFor(IEnumerable<Category> categories)
        {
            var set = _document.Application.Create.NewCategorySet();
            foreach (var category in categories)
                set.Insert(category);
            return set;
        }

        private BindingInfo CreateBinding(string name, ParameterType type, Guid guid, List<Category> categories,
            DefinitionGroup definitions, bool classification)
        {
            SharedParameterElement? shared = null;
            if (classification)
            {
                var slots = new FilteredElementCollector(_document).OfClass(typeof(SharedParameterElement))
                    .Cast<SharedParameterElement>().Where(element => element.Name == name).ToArray();
                if (slots.Length > 1 || slots.Any(slot => slot.GetDefinition().ParameterType != type))
                    throw new InvalidOperationException("IFC 标识字段存在重名或类型冲突");
                shared = slots.FirstOrDefault();
                guid = shared?.GuidValue ?? guid;
            }
            Definition definition = shared != null ? (Definition)shared.GetDefinition() :
                definitions.Definitions.Create(new ExternalDefinitionCreationOptions(name, type) { GUID = guid });
            var instanceBinding = _document.Application.Create.NewInstanceBinding(CategorySetFor(categories));
            var map = _document.ParameterBindings;
            var group = classification ? BuiltInParameterGroup.PG_DATA : BuiltInParameterGroup.PG_IFC;
            if (!map.Insert(definition, instanceBinding, group) &&
                (shared == null || !map.ReInsert(definition, instanceBinding, group)))
                throw new InvalidOperationException("无法创建项目共享参数绑定");
            _document.Regenerate();
            var created = SharedParameterElement.Lookup(_document, guid);
            if (created == null || created.Name != name || created.GetDefinition().ParameterType != type)
                throw new InvalidOperationException("未找到新建共享参数");
            return new BindingInfo(created.GetDefinition(), guid, true);
        }

        private FilteredElementCollector InCategories(List<Category> categories) =>
            new FilteredElementCollector(_document)
                .WherePasses(new ElementMulticategoryFilter(categories.Select(category => category.Id).ToList()));

        // ReInsert can clear the values of retained categories, including type bindings.
        private void Rebind(BindingInfo binding, List<Category> categories)
        {
            var retained = categories.Where(binding.AppliesTo).ToList();
            var collector = InCategories(retained);
            var owners = binding.IsInstance ? collector.WhereElementIsNotElementType() : collector.WhereElementIsElementType();
            var original = owners.Select(element => (Element: element, Parameter: binding.GetParameter(element)))
                .Where(row => row.Parameter != null)
                .Select(row => (row.Element, Value: ReadRaw(row.Parameter!))).ToArray();
            var id = binding.Definition.Id;
            bool varies = binding.IsInstance && binding.Definition.VariesAcrossGroups;
            var set = CategorySetFor(categories);
            var factory = _document.Application.Create;
            ElementBinding updated = binding.IsInstance ? (ElementBinding)factory.NewInstanceBinding(set) : factory.NewTypeBinding(set);
            if (!_document.ParameterBindings.ReInsert(binding.Definition, updated, binding.Definition.ParameterGroup))
                throw new InvalidOperationException("无法调整项目参数绑定");
            _document.Regenerate();
            var definition = (_document.GetElement(id) as ParameterElement)?.GetDefinition()
                ?? throw new InvalidOperationException("调整绑定后的参数定义不存在");
            if (binding.IsInstance && definition.VariesAcrossGroups != varies)
                definition.SetAllowVaryBetweenGroups(_document, varies);
            var result = new BindingInfo(definition, binding.Guid, binding.IsInstance);
            foreach (var row in original)
                RestoreValue(result, row.Element, row.Value);
        }

        private static void RestoreValue(BindingInfo target, Element element, object? value)
        {
            var parameter = target.GetParameter(element);
            if (parameter == null || (!Equals(value, ReadRaw(parameter)) &&
                (!SetRaw(parameter, value) || !Equals(value, ReadRaw(parameter)))))
                throw new InvalidOperationException($"无法保留构件 {element.Id.IntegerValue} 的已有值，已撤销绑定变更");
        }

        private void CheckReferences(ElementId id)
        {
            foreach (ViewSchedule schedule in new FilteredElementCollector(_document).OfClass(typeof(ViewSchedule)))
            {
                var definition = schedule.Definition;
                if (UsesField(definition) || definition.HasEmbeddedSchedule && UsesField(definition.EmbeddedDefinition))
                    throw new InvalidOperationException($"同名参数用于明细表「{schedule.Name}」，已保留原参数");
            }
            foreach (ParameterFilterElement filter in new FilteredElementCollector(_document).OfClass(typeof(ParameterFilterElement)))
            {
                if (filter.GetElementFilterParameters().Contains(id) ||
                    filter.GetCategories().Any(category => filter.GetElementFilterParametersForCategory(category).Contains(id)))
                    throw new InvalidOperationException($"同名参数用于过滤器「{filter.Name}」，已保留原参数");
            }

            bool UsesField(ScheduleDefinition schedule) =>
                schedule.GetFieldOrder().Any(field => schedule.GetField(field).ParameterId == id);
        }

        private void SaveForReplacement(BindingInfo binding, List<Category> affected, StandardAttribute rule,
            HashSet<int> manual, Dictionary<int, object> values)
        {
            var owners = InCategories(affected).WhereElementIsNotElementType();
            var usedTypes = new HashSet<int>();
            foreach (var element in owners)
            {
                var owner = binding.IsInstance ? element : _document.GetElement(element.GetTypeId());
                if (owner == null)
                    continue;
                if (!binding.IsInstance)
                    usedTypes.Add(owner.Id.IntegerValue);
                var parameter = binding.GetParameter(owner);
                if (parameter == null)
                    continue;
                if (parameter.GetAssociatedGlobalParameter() != ElementId.InvalidElementId)
                    throw new InvalidOperationException($"同名参数关联了全局参数，已保留构件 {owner.Id.IntegerValue} 的绑定");
                int key = element.Id.IntegerValue;
                if (manual.Contains(key) || !parameter.HasValue)
                    continue;

                var value = ReplacementValue(parameter, rule);
                if (value == null)
                    continue;
                if (values.TryGetValue(key, out var previous) && !Equals(value, previous))
                    throw new InvalidOperationException($"构件 {key} 有多个不同的「{rule.Name}」值，请手动填写该构件");
                values[key] = value;
            }

            // A populated type without instances has nowhere to store its value after conversion.
            if (!binding.IsInstance && InCategories(affected).WhereElementIsElementType()
                .Any(type => !usedTypes.Contains(type.Id.IntegerValue) && binding.GetParameter(type)?.HasValue == true))
                throw new InvalidOperationException($"未放置的类型仍有「{rule.Name}」值，已保留原参数");
        }

        private static object? ReplacementValue(Parameter parameter, StandardAttribute rule)
        {
            var type = ParameterWrite.StorageTypeFor(rule);
            if (parameter.Definition.ParameterType == type)
                return ReadRaw(parameter);
            if (parameter.StorageType == StorageType.String)
            {
                var text = parameter.AsString();
                if (string.IsNullOrEmpty(text))
                    return null;
                if (type == ParameterType.Text)
                    return text;
                if (StandardAttribute.TryNumber(text, out double numeric))
                    return ToInternalValue(type, numeric);
            }
            else
            {
                var converted = ReadValue(parameter, rule, true, out var issue);
                if (issue == null && converted != null)
                {
                    if (type == ParameterType.Text)
                        return converted;
                    if (StandardAttribute.TryNumber(converted, out double number))
                        return ToInternalValue(type, number);
                }
            }
            throw new InvalidOperationException($"构件 {parameter.Element.Id.IntegerValue} 的「{rule.Name}」值无法换算，请手动填写");
        }

        private static double ToInternalValue(ParameterType type, double value) => type == ParameterType.Length
            ? UnitUtils.ConvertToInternalUnits(value, DisplayUnitType.DUT_MILLIMETERS) : value;

        private static object? ReadRaw(Parameter parameter)
        {
            if (!parameter.HasValue)
                return null;
            switch (parameter.StorageType)
            {
                case StorageType.String: return parameter.AsString();
                case StorageType.Double: return parameter.AsDouble();
                case StorageType.Integer: return parameter.AsInteger();
                case StorageType.ElementId: return parameter.AsElementId();
                default: return null;
            }
        }

        private static bool SetRaw(Parameter parameter, object? value)
        {
            if (parameter.IsReadOnly)
                return false;
            switch (value)
            {
                case null: return parameter.ClearValue();
                case string text: return parameter.Set(text);
                case double real: return parameter.Set(real);
                case int integer: return parameter.Set(integer);
                case ElementId id: return parameter.Set(id);
                default: return false;
            }
        }

        private static bool SetValue(Parameter parameter, ParameterWrite request)
        {
            if (request.Rule?.Validate(request.Value) != null)
                return false;
            if (request.Type == ParameterType.Text && parameter.StorageType == StorageType.String)
                return parameter.AsString() == request.Value || parameter.Set(request.Value!);
            if (!StandardAttribute.TryNumber(request.Value!, out double value))
                return false;
            if (parameter.StorageType != StorageType.Double)
                return false;
            value = ToInternalValue(request.Type, value);
            return (parameter.HasValue && parameter.AsDouble() == value) || parameter.Set(value);
        }

        private static string? ReadValue(Parameter? parameter, StandardAttribute rule, bool source, out string? issue)
        {
            string unit = rule.DisplayUnit;
            issue = null;
            if (parameter == null)
                return null;
            if (!parameter.HasValue)
                return null;
            if (!rule.IsNumeric)
            {
                if (parameter.StorageType == StorageType.String)
                    return parameter.AsString();
                if (source && parameter.StorageType == StorageType.ElementId &&
                    parameter.Element.Document.GetElement(parameter.AsElementId()) is Material material)
                    return material.Name;
                if (source && rule.Enum?.Contains("是") == true && rule.Enum.Contains("否") &&
                    parameter.Definition.ParameterType == ParameterType.YesNo)
                    return parameter.AsInteger() == 1 ? "是" : "否";
            }
            if (rule.IsNumeric)
            {
                if (parameter.StorageType == StorageType.Double)
                {
                    double value = parameter.AsDouble();
                    if (parameter.Definition.ParameterType != ParameterType.Number)
                    {
                        var display = InputDisplayUnit(unit);
                        var spec = parameter.Definition.UnitType;
                        if (display == DisplayUnitType.DUT_UNDEFINED || !UnitUtils.IsValidUnitType(spec) ||
                            !UnitUtils.IsValidDisplayUnit(spec, display))
                        {
                            issue = "来源单位无法换算，请手动填写";
                            return parameter.AsValueString();
                        }
                        value = UnitUtils.ConvertFromInternalUnits(value, display);
                        if (unit == "r/min")
                            value *= 60 / (2 * Math.PI);
                    }
                    else if (source && unit == "mm")
                    {
                        issue = "来源数值缺少长度单位，请按毫米填写";
                        return parameter.AsValueString();
                    }
                    return value.ToString("G15", CultureInfo.InvariantCulture);
                }
                if (source && unit != "mm" && parameter.StorageType == StorageType.Integer &&
                    parameter.Definition.ParameterType == ParameterType.Integer)
                    return parameter.AsInteger().ToString(CultureInfo.InvariantCulture);
            }
            issue = "Revit 参数类型或单位不匹配";
            return parameter.AsValueString();
        }

        private static DisplayUnitType InputDisplayUnit(string unit) => unit switch
        {
            "mm" => DisplayUnitType.DUT_MILLIMETERS,
            "V" => DisplayUnitType.DUT_VOLTS,
            "kW" => DisplayUnitType.DUT_KILOWATTS,
            "A" => DisplayUnitType.DUT_AMPERES,
            "m³/h" => DisplayUnitType.DUT_CUBIC_METERS_PER_HOUR,
            "kg" => DisplayUnitType.DUT_KILOGRAMS_MASS,
            "Pa" => DisplayUnitType.DUT_PASCALS,
            "r/min" => DisplayUnitType.DUT_RADIANS_PER_SECOND,
            "m/s" => DisplayUnitType.DUT_METERS_PER_SECOND,
            _ => DisplayUnitType.DUT_UNDEFINED
        };

        private static Dictionary<string, Parameter[]> ParametersByName(Element element) =>
            element.Parameters.Cast<Parameter>().GroupBy(parameter => parameter.Definition.Name, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

        private static IEnumerable<Parameter> FindSources(Element element, Element? type, Dictionary<string, Parameter[]> instance,
            Dictionary<string, Parameter[]>? typeParameters, StandardAttribute rule)
        {
            var exact = new[] { rule.Name, rule.SourceName }.Distinct(StringComparer.Ordinal);
            foreach (string name in exact)
            {
                if (instance.TryGetValue(name, out var parameters) && Source(parameters) is Parameter value)
                    yield return value;
                if (typeParameters != null && typeParameters.TryGetValue(name, out parameters) &&
                    Source(parameters) is Parameter typeValue)
                    yield return typeValue;
            }

            if (SourceBuiltIns.TryGetValue(rule.Name, out var builtIn))
            {
                var parameter = element.get_Parameter(builtIn);
                if (parameter?.HasValue == true)
                    yield return parameter;
                parameter = type?.get_Parameter(builtIn);
                if (parameter?.HasValue == true)
                    yield return parameter;
            }

            Parameter? Source(Parameter[] parameters)
            {
                if (parameters.Length == 1)
                    return parameters[0].HasValue ? parameters[0] : null;
                // Prefer a single populated legacy project field over the material ID or calculated length.
                var matches = parameters.Where(p => p.Id.IntegerValue > 0 && p.HasValue &&
                    p.Definition.ParameterType == ParameterWrite.StorageTypeFor(rule)).ToArray();
                return matches.Length == 1 ? matches[0] : null;
            }
        }

        private Parameter? GetTarget(Element element, string name, ParameterType type)
        {
            if (_bindings.TryGetValue(name, out var bindings))
            {
                var applicable = bindings.Where(binding => binding.AppliesTo(element.Category)).ToArray();
                if (applicable.Length > 0)
                    return applicable.Length == 1 && applicable[0].Accepts(type)
                        ? applicable[0].GetParameter(element) : null;
            }
            return FindInstanceParameter(element, name, type);
        }

        private static Parameter? FindInstanceParameter(Element element, string name, ParameterType type)
        {
            // A built-in of the same name is a source only. Loaded families can
            // provide their own writable instance field without a project binding.
            var matches = element.GetParameters(name).Where(parameter => parameter.Id.IntegerValue > 0 &&
                !parameter.IsReadOnly && parameter.Definition.ParameterType == type).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }

        private void SetIssue(ParameterWrite request, string issue) =>
            _writeIssues[(request.Item.Key, request.Name)] = issue;

        private Dictionary<string, List<BindingInfo>> ReadBindings()
        {
            var byName = new Dictionary<string, List<BindingInfo>>(StringComparer.Ordinal);
            var iterator = _document.ParameterBindings.ForwardIterator();
            while (iterator.MoveNext())
            {
                if (!(iterator.Key is InternalDefinition definition) || !(iterator.Current is ElementBinding binding))
                    continue;
                if (!byName.TryGetValue(definition.Name, out var entries))
                    byName.Add(definition.Name, entries = new List<BindingInfo>());
                var entry = entries.FirstOrDefault(row => row.Definition.Id == definition.Id);
                if (entry == null)
                {
                    var shared = _document.GetElement(definition.Id) as SharedParameterElement;
                    entry = new BindingInfo(definition, shared?.GuidValue, binding is InstanceBinding);
                    entries.Add(entry);
                }
                foreach (Category category in binding.Categories)
                    if (!entry.Categories.Any(candidate => candidate.Id == category.Id))
                        entry.Categories.Add(category);
            }
            _legacy.Clear();
            foreach (var field in byName.SelectMany(pair => pair.Value).OrderBy(entry => entry.Definition.Id.IntegerValue))
            {
                var name = ParameterTargets.LegacyName(field.Definition.Name, field.Guid);
                if (name == null)
                    continue;
                if (!_legacy.TryGetValue(name, out var entries))
                    _legacy.Add(name, entries = new List<BindingInfo>());
                entries.Add(field);
            }
            return byName;
        }

        private sealed class BindingInfo
        {
            internal BindingInfo(InternalDefinition definition, Guid? guid, bool isInstance)
            {
                Definition = definition;
                Guid = guid;
                IsInstance = isInstance;
            }

            internal InternalDefinition Definition { get; }
            internal Guid? Guid { get; }
            internal bool IsInstance { get; }
            internal List<Category> Categories { get; } = new List<Category>();
            internal bool AppliesTo(Category category) => Categories.Any(bound => bound.Id == category.Id);
            internal bool Accepts(ParameterType type) => IsInstance && Definition.ParameterType == type;
            internal Parameter? GetParameter(Element element)
            {
                var parameter = Guid.HasValue ? element.get_Parameter(Guid.Value) : element.get_Parameter(Definition);
                return parameter ?? element.GetParameters(Definition.Name).FirstOrDefault(field => field.Id == Definition.Id);
            }
        }
    }
}
