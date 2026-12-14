using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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
                if (CategoryId == BuiltInCategory.OST_PipeCurves) return "水管道";
                if (CategoryId == BuiltInCategory.OST_PipeFitting) return "管件";
                if (Element is Autodesk.Revit.DB.Plumbing.PipingSystem) return "给水排水系统";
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
            string? issue, bool needsCopy, string unit, string inputUnit)
        {
            Item = item;
            Rule = rule;
            Value = value;
            Source = source;
            Issue = issue;
            NeedsCopy = needsCopy;
            Unit = unit;
            InputUnit = inputUnit;
        }

        internal ModelItem Item { get; }
        internal StandardAttribute Rule { get; }
        internal string? Value { get; }
        internal string Source { get; }
        internal string? Issue { get; }
        internal bool NeedsCopy { get; }
        internal bool NeedsParameter { get; set; }
        internal string Unit { get; }
        internal string InputUnit { get; }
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

        internal ParameterWrite(AttributeState state, string? value)
            : this(state.Item, state.Rule.Name, state.Rule.IsNumeric
                ? state.Rule.DisplayUnit == "mm" ? ParameterType.Length : ParameterType.Number
                : ParameterType.Text, value, state.Rule) { }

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
                ["保温隔热层厚度"] = BuiltInParameter.RBS_INSULATION_THICKNESS,
                ["型号规格"] = BuiltInParameter.ALL_MODEL_MODEL,
                ["编号"] = BuiltInParameter.ALL_MODEL_MARK,
                ["材质"] = BuiltInParameter.MATERIAL_ID_PARAM,
                ["主体材质"] = BuiltInParameter.MATERIAL_ID_PARAM
            };

        private readonly Document _document;
        private Dictionary<string, List<BindingInfo>> _bindings;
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
                var target = GetTarget(item.Element, rule.Name);
                var value = ReadValue(target, rule, false, out var unit, out var targetIssue);
                string? issue = targetIssue ?? rule.Validate(value);
                _writeIssues.TryGetValue((item.Key, rule.Name), out var writeIssue);
                if (target?.HasValue == true && (issue == null || !string.IsNullOrWhiteSpace(value) || targetIssue != null))
                {
                    item.Attributes.Add(new AttributeState(item, rule, value, rule.Name, writeIssue ?? issue,
                        false, unit, unit));
                    continue;
                }

                string inputUnit = unit;
                string sourceName = rule.SourceName;
                if (item.Element is Duct duct && type is MEPCurveType ductType &&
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
                        value = ReadValue(source, rule, true, out unit, out var sourceIssue);
                        sourceName = source.Definition.Name;
                        issue = sourceIssue ?? rule.Validate(value);
                        if (issue == null && rule.IsNumeric && inputUnit != unit)
                            issue = "来源与目标单位不同，请按交付口径填写数值";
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
                if (target == null && !needsCopy && writeIssue == null)
                    issue = "缺少参数及有效值";
                item.Attributes.Add(new AttributeState(item, rule, value, sourceName, writeIssue ?? issue,
                    needsCopy, unit, inputUnit) { NeedsParameter = target == null });
            }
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

        internal void WriteIfcPropertySet(TextWriter writer, IEnumerable<StandardAttribute> rules)
        {
            var properties = rules.GroupBy(rule => rule.Name, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal).Select(group =>
                {
                    if (_bindings.TryGetValue(group.Key, out var bindings) && bindings.Count != 1)
                        throw new InvalidOperationException($"「{group.Key}」有多个项目参数定义，无法确定 IFC 来源。");
                    var type = bindings?.Single().Definition.ParameterType;
                    var ifcType = ShenzhenStandard.IfcPropertyType(group, type?.ToString());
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
                    _bindings.TryGetValue(name, out var existing);
                    BindingInfo? binding = existing?.Count == 1 ? existing[0] : null;
                    if (existing != null && (binding == null || !binding.IsInstance))
                        throw new InvalidOperationException("同名项目参数存在重名或类型绑定冲突");
                    var types = requests.Select(request => request.Type).Distinct().ToArray();
                    if (binding == null && types.Contains(ParameterType.Text) && types.Length > 1)
                        throw new InvalidOperationException("所选分类对同名参数要求不同的数据类型，请分批处理并检查项目参数定义");

                    var type = binding?.Definition.ParameterType ??
                        (types.Contains(ParameterType.Length) ? ParameterType.Length : types[0]);
                    var applicable = new List<ParameterWrite>();
                    var needsBinding = new List<ParameterWrite>();
                    foreach (var request in requests)
                    {
                        if (!IsCompatible(request, type))
                        {
                            SetIssue(request, "目标共享参数类型或单位不兼容");
                            continue;
                        }
                        var element = request.Item.Element;
                        if (GetTarget(element, name) == null)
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
                    var target = needsBinding.Count == 0 ? binding : EnsureBinding(name, type, binding, needsBinding, definitions);
                    foreach (var request in applicable)
                    {
                        var element = request.Item.Element;
                        var parameter = target?.GetParameter(element) ?? FindInstanceParameter(element, name);
                        string? error = WriteInstance(request, parameter);
                        if (error == null)
                            written.Add(request);
                        else
                            SetIssue(request, error);
                    }
                    if (written.Count == 0)
                    {
                        sub.RollBack();
                        return Array.Empty<ParameterWrite>();
                    }
                    if (sub.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("参数写入未提交");
                    foreach (var request in written)
                        _writeIssues.Remove((request.Item.Key, request.Name));
                    return written;
                }
                catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException || ex is InvalidOperationException ||
                                           ex is ArgumentException)
                {
                    if (sub.GetStatus() == TransactionStatus.Started)
                        sub.RollBack();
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

            var named = FindInstanceParameter(item.Element, item.Identifier);
            if (named == null || named.IsReadOnly || named.Definition.ParameterType != ParameterType.Text ||
                named.AsString() == item.ManualMatch.Name)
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
            if (!IsCompatible(request, parameter.Definition.ParameterType))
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

        private BindingInfo EnsureBinding(string name, ParameterType type, BindingInfo? binding,
            IEnumerable<ParameterWrite> requests, DefinitionGroup definitions)
        {
            var categories = binding?.Categories.ToDictionary(category => category.Id.IntegerValue) ??
                new Dictionary<int, Category>();
            bool extended = false;
            foreach (var category in requests.Select(request => request.Item.Element.Category))
            {
                if (!categories.ContainsKey(category.Id.IntegerValue))
                {
                    categories.Add(category.Id.IntegerValue, category);
                    extended = true;
                }
            }

            if (binding != null && !extended)
                return binding;
            var set = _document.Application.Create.NewCategorySet();
            foreach (var category in categories.Values)
                set.Insert(category);
            var instanceBinding = _document.Application.Create.NewInstanceBinding(set);
            var map = _document.ParameterBindings;
            if (binding == null)
            {
                var sharedDefinitions = new FilteredElementCollector(_document).OfClass(typeof(SharedParameterElement))
                    .Cast<SharedParameterElement>().Where(element => element.Name == name).ToArray();
                if (sharedDefinitions.Length > 1)
                    throw new InvalidOperationException("项目存在多个同名共享参数定义");
                Guid guid = sharedDefinitions.FirstOrDefault()?.GuidValue ?? StableGuid(name);
                var shared = SharedParameterElement.Lookup(_document, guid);
                Definition definition;
                if (shared != null)
                {
                    definition = shared.GetDefinition();
                    if (definition.Name != name || definition.ParameterType != type)
                        throw new InvalidOperationException("项目中存在名称或类型不同的同 GUID 参数");
                }
                else
                    definition = definitions.Definitions.Create(new ExternalDefinitionCreationOptions(name, type) { GUID = guid });
                if (!map.Insert(definition, instanceBinding, BuiltInParameterGroup.PG_DATA) &&
                    (shared == null || !map.ReInsert(definition, instanceBinding, BuiltInParameterGroup.PG_DATA)))
                    throw new InvalidOperationException("无法创建项目共享参数绑定");
                _document.Regenerate();
                var created = SharedParameterElement.Lookup(_document, guid);
                if (created == null)
                    throw new InvalidOperationException("未找到新建共享参数");
                return new BindingInfo(created.GetDefinition(), guid, true);
            }

            // ReInsert can reset existing instance values. Restore any affected values in the same subtransaction.
            bool variedAcrossGroups = binding.Definition.VariesAcrossGroups;
            var original = new FilteredElementCollector(_document)
                .WherePasses(new ElementMulticategoryFilter(binding.Categories.Select(category => category.Id).ToList()))
                .WhereElementIsNotElementType().Select(element => (Element: element, Parameter: binding.GetParameter(element)))
                .Where(row => row.Parameter != null)
                .Select(row => (row.Element, Value: ReadRaw(row.Parameter!))).ToArray();
            if (!map.ReInsert(binding.Definition, instanceBinding, binding.Definition.ParameterGroup))
                throw new InvalidOperationException("无法扩展共享参数绑定");
            _document.Regenerate();
            var newDefinition = (_document.GetElement(binding.Definition.Id) as ParameterElement)?.GetDefinition()
                ?? throw new InvalidOperationException("扩展绑定后的参数定义不存在");
            var updated = new BindingInfo(newDefinition, binding.Guid, true);
            if (newDefinition.VariesAcrossGroups != variedAcrossGroups)
                newDefinition.SetAllowVaryBetweenGroups(_document, variedAcrossGroups);
            foreach (var row in original)
            {
                var parameter = updated.GetParameter(row.Element);
                if (parameter == null || (!Equals(row.Value, ReadRaw(parameter)) && !SetRaw(parameter, row.Value)))
                    throw new InvalidOperationException("扩展绑定无法保留现有值");
            }
            return updated;
        }

        private static Guid StableGuid(string name)
        {
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes("plughub.modules.shenzhen-parameters/" + name));
            return new Guid(hash.Take(16).ToArray());
        }

        private static bool IsCompatible(ParameterWrite request, ParameterType type)
        {
            if (request.Type == ParameterType.Text)
                return type == ParameterType.Text;
            if (request.Type == ParameterType.Length)
                return type == ParameterType.Length;
            return type != ParameterType.YesNo && type != ParameterType.Text;
        }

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
            if (request.Rule?.IsNumber == true && parameter.StorageType == StorageType.Integer &&
                value >= int.MinValue && value <= int.MaxValue && Math.Truncate(value) == value)
                return (parameter.HasValue && parameter.AsInteger() == (int)value) || parameter.Set((int)value);
            if (parameter.StorageType != StorageType.Double)
                return false;
            var unit = NumericUnit(parameter, request.Rule!);
            if (unit != DisplayUnitType.DUT_UNDEFINED)
                value = UnitUtils.ConvertToInternalUnits(value, unit);
            return (parameter.HasValue && parameter.AsDouble() == value) || parameter.Set(value);
        }

        private static string? ReadValue(Parameter? parameter, StandardAttribute rule, bool source, out string unit, out string? issue)
        {
            unit = rule.DisplayUnit;
            issue = null;
            if (parameter == null)
                return null;
            if (rule.IsNumeric && unit.Length == 0 && parameter.StorageType == StorageType.Double)
            {
                var displayUnit = NumericUnit(parameter, rule);
                if (displayUnit != DisplayUnitType.DUT_UNDEFINED)
                    unit = LabelUtils.GetLabelFor(displayUnit);
            }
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
                if (parameter.StorageType == StorageType.Double &&
                    (rule.DisplayUnit != "mm" || parameter.Definition.ParameterType == ParameterType.Length))
                {
                    var displayUnit = NumericUnit(parameter, rule);
                    double value = parameter.AsDouble();
                    if (displayUnit != DisplayUnitType.DUT_UNDEFINED)
                    {
                        value = UnitUtils.ConvertFromInternalUnits(value, displayUnit);
                    }
                    return value.ToString("G15", CultureInfo.InvariantCulture);
                }
                if ((source || rule.IsNumber) && rule.DisplayUnit.Length == 0 && parameter.StorageType == StorageType.Integer &&
                    parameter.Definition.ParameterType != ParameterType.YesNo)
                    return parameter.AsInteger().ToString(CultureInfo.InvariantCulture);
            }
            issue = "Revit 参数类型或单位不匹配";
            return parameter.AsValueString();
        }

        private static DisplayUnitType NumericUnit(Parameter parameter, StandardAttribute rule)
        {
            if (rule.DisplayUnit == "mm")
                return DisplayUnitType.DUT_MILLIMETERS;
            return parameter.Definition.ParameterType == ParameterType.Number || parameter.DisplayUnitType == DisplayUnitType.DUT_GENERAL
                ? DisplayUnitType.DUT_UNDEFINED
                : parameter.DisplayUnitType;
        }

        private static Dictionary<string, Parameter[]> ParametersByName(Element element) =>
            element.Parameters.Cast<Parameter>().GroupBy(parameter => parameter.Definition.Name, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

        private static IEnumerable<Parameter> FindSources(Element element, Element? type, Dictionary<string, Parameter[]> instance,
            Dictionary<string, Parameter[]>? typeParameters, StandardAttribute rule)
        {
            var exact = new[] { rule.Name, rule.SourceName }.Distinct(StringComparer.Ordinal);
            foreach (string name in exact)
            {
                if (instance.TryGetValue(name, out var parameters) && parameters.Length == 1 && parameters[0].HasValue)
                    yield return parameters[0];
                if (typeParameters != null && typeParameters.TryGetValue(name, out parameters) &&
                    parameters.Length == 1 && parameters[0].HasValue)
                    yield return parameters[0];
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
        }

        private Parameter? GetTarget(Element element, string name)
        {
            if (_bindings.TryGetValue(name, out var bindings))
            {
                if (bindings.Count != 1 || !bindings[0].IsInstance)
                    return null;
                var parameter = bindings[0].GetParameter(element);
                if (parameter != null)
                    return parameter;
            }
            return FindInstanceParameter(element, name);
        }

        private static Parameter? FindInstanceParameter(Element element, string name)
        {
            // A family can already expose the field without a project binding. Keep built-ins as sources.
            var parameters = element.GetParameters(name);
            if (parameters.Count != 1 || parameters[0].Id.IntegerValue <= 0)
                return null;
            var parameter = parameters[0];
            return parameter.StorageType == StorageType.ElementId || parameter.Definition.ParameterType == ParameterType.YesNo
                ? null : parameter;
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
            internal Parameter? GetParameter(Element element) => Guid.HasValue
                ? element.get_Parameter(Guid.Value) : element.get_Parameter(Definition);
        }
    }
}
