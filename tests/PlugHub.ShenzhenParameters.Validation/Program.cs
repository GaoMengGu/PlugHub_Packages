using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using PlugHub.ShenzhenParameters;

internal static class Program
{
    private static void Main()
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream("ShenzhenStandard.json")!;
        var standard = ShenzhenStandard.Read(stream);
        Check(standard.Nodes.Length == 6371 && standard.Nodes.Sum(node => node.Attrs.Length) == 9475, "六专业类型与属性条目");
        Check(standard.Nodes.Count(node => node.Attrs.Length > 0) == 1280, "含属性的分类数");
        Check(standard.Nodes.Sum(node => node.Attrs.Count(rule => rule.Enum != null)) == 257, "枚举覆盖");
        Check(standard.Nodes.Sum(node => node.Attrs.Count(rule => rule.Range != null)) == 1402, "值域覆盖");
        Check(standard.Nodes.Count(node => node.IdentifierRequired) == 6018, "对象标识规则覆盖");
        foreach (var major in standard.Nodes.GroupBy(node => node.Major))
        {
            var exactMatcher = new StandardMatcher(major);
            foreach (var node in major)
                Check(exactMatcher.Match("未指定", node.Name, node.Identifier).Single() == node, "标准名称精确匹配 " + node.Name);
        }

        StandardNode Node(string major, string name) => standard.Nodes.Single(node => node.Major == major && node.Name == name);
        StandardAttribute Rule(string major, string name, string property) => Node(major, name).Attrs.Single(rule => rule.Name == property);
        const string hvac = "通风空调·燃气";
        const string element = "深圳构件标识";
        var matcher = new StandardMatcher(standard.Nodes.Where(node => node.Major == hvac));
        var duct = Node(hvac, "镀锌钢板风管");
        Check(duct.Parent == "金属风管" && duct.Attrs.Length == 8, "风管继承规则");
        Check(matcher.Match("离心式风机", "镀锌钢板风管", element).Single() == duct, "类型精确优先");
        Check(matcher.Match("风管弯头", "三通", element, "通风管道附件").Single().Name == "风管三通", "类型同义词先于族名");
        Check(matcher.Match("轴流式风机", "T35-11", element).Single().Name == "轴流式风机", "族名精确");
        ValidateHvacTree(matcher);
        Check(matcher.Match("其他族", "矩形风管三通_法兰", element).Single().Name == "风管三通", "包含标准关键词");
        Check(matcher.Match("风管附件", "分流三通", element, "通风管道附件", "风管三通").Single().Name == "风管三通", "风管接头关键词");
        Check(matcher.Match("矩形风管", "镀锌钢板 0.6", element, "通风管道", duct.Name).Single() == duct, "风管材质关键词");
        Check(matcher.MatchRules("其他族", "未收录类型", element).Length == 0, "没有规则匹配的构件应过滤");
        Check(matcher.MatchRules("矩形风管", "镀锌钢板 0.6", element, "通风管道", duct.Name).Single() == duct, "保留由上下文匹配的有规则构件");
        Check(matcher.MatchRules("其他族", duct.Name, element).Single().Attrs.Length == 8, "保留匹配分类的全部继承属性");
        Check(matcher.Match("其他族", "镀锌钢板风管", "深圳系统标识").Length == 0, "标识类别隔离");
        Check(Node("给排水", "板式换热器").Attrs.Length == 0, "专业间同名规则不串用");
        var plumbingMatcher = new StandardMatcher(standard.Nodes.Where(node => node.Major == "给排水"));
        foreach (string family in new[] { "下垂喷头", "水泵", "阀门", "补压装置", "橡胶接头", "ZSTX-15" })
        {
            var candidate = plumbingMatcher.MatchRules(family, "DN50", element, "构件").Single();
            Check(candidate.IdentifierRequired && !candidate.IsIfcLabel, family + " 保留标识入口并等待选取具体标签");
        }
        Check(plumbingMatcher.MatchRules("法兰蝶阀", "DN50", element, "构件").Single().Name == "蝶阀",
            "带规格的短阀名可匹配给排水属性");
        Check(plumbingMatcher.MatchRules("增压设备", "生活给水泵-1", element, "构件").Single().Attrs.Length == 11,
            "给水泵仍优先加载具体规则");
        Check(plumbingMatcher.MatchRules("喷淋", "闭式下垂型喷头", element, "构件").Single().IsIfcLabel,
            "识别喷头细分类型");
        Check(plumbingMatcher.MatchIfcLabel("气压罐定压装置", element, "构件")?.Attrs.Length == 10 &&
            plumbingMatcher.MatchIfcLabel("管道补偿器", element, "构件") != null &&
            plumbingMatcher.MatchIfcLabel("橡胶接头", element, "构件") == null,
            "通用族可选给排水细分标签，仅允许标准包中的标识");
        var exchanger = plumbingMatcher.MatchRules("其他族", "板式换热器", element).Single();
        Check(exchanger.IdentifierRequired && exchanger.Attrs.Length == 0, "给排水板式换热器需要标识字段");
        Check(plumbingMatcher.MatchRules("管件", "三通", element, "管件").Single().Name == "三通", "在给排水管件分支内匹配");
        Check(plumbingMatcher.MatchRules("管件", "尺寸 A", element, "管件").Single().IdentifierRequired, "给排水管件保留标识字段");
        Check(plumbingMatcher.MatchRules("管道系统", "自定义名称", "深圳系统标识", "给水排水系统").Single().IdentifierRequired, "给排水系统保留标识字段");
        const string electrical = "电气·智能化";
        var electricalMatcher = new StandardMatcher(standard.Nodes.Where(node => node.Major == electrical));
        var fitting = electricalMatcher.MatchRules("自定义", "尺寸 A", element, "电缆桥架配件").Single();
        Check(fitting.IdentifierRequired && fitting.Attrs.Length == 0, "桥架配件需要标识字段");
        Check(electricalMatcher.MatchRules("桥架", "尺寸 A", element, "电缆桥架").Single().Attrs.Any(rule => rule.Name == "干线支线"), "桥架类别保留规则属性");
        var storey = electricalMatcher.MatchRules("标高", "B01", "深圳空间标识", "楼层").Single();
        Check(storey.Name == "楼层" && storey.IdentifierRequired, "任意楼层名称保留标识字段要求");
        Check(Node(electrical, "标准层").Parent == "楼层" && Node(electrical, "标准层").IdentifierRequired, "楼层细分来自源标识规则");
        Check(Node("建筑", "B超室").Identifier == "深圳空间标识", "IfcSpatialElement 归入空间标识");
        Check(matcher.MatchRules("其他族", "板式换热器", element).Single().Attrs.Any(rule => rule.Name == "换热效率"),
            "同名构件在有规则的专业仍应保留");

        Validate(Rule(hvac, "板式换热器", "换热效率"), new[] { "0", "100", "65.5" }, new[] { "-1", "100.01", "NaN", "65%" });
        Validate(Rule("建筑", "建筑门", "宽度"), new[] { "0.001" }, new[] { "0", "-1" });
        Validate(Rule("建筑", "上下折叠窗", "太阳得热系数"), new[] { "0.1", "1" }, new[] { "0", "1.1" });
        Validate(Rule(hvac, "电动防火阀", "AC/DC"), new[] { "AC", "DC" }, new[] { "AC/DC", "ac", "" });
        Validate(Rule("电气·智能化", "高压进线柜", "外壳防护等级"), new[] { "IP65" }, new[] { "XIP65", "65" });
        Validate(Rule("给排水", "灭火器箱", "灭火级别"), new[] { "1A", "55B" }, new[] { "A1", "C" });
        Validate(Rule(hvac, "镀锌钢板风管", "压力等级"), new[] { "中压", "企业自定义压力级" }, new[] { "" });
        Validate(Rule(hvac, duct.Name, "圆形风管直径"), new[] { "0", "200" }, new[] { "", "200mm" });
        Check(Rule(hvac, duct.Name, "材质").Source == "[Type]>='STRING'", "通风管道材质沿用父级文字规则");
        Validate(Rule(hvac, duct.Name, "材质"), new[] { "镀锌钢板" }, new[] { "", " " });
        foreach (var (name, unit) in new[] { ("额定电压", "V"), ("额定功率", "kW"), ("风量", "m³/h"),
            ("质量", "kg"), ("机外余压", "Pa"), ("风机全压", "Pa"), ("转速", "r/min"), ("风机效率", "%"),
            ("单位风量耗功率", "W/(m³/h)"), ("主体材质", "") })
            Check(Rule(hvac, "一般通用通风机", name).DisplayUnit == unit, "风机输入单位 " + name);
        Check(Rule("给排水", "水管道", "长度").DisplayUnit == "mm", "管长毫米");
        var pipeLength = Rule("给排水", "水管道", "长度");
        Check(pipeLength.MatchesValue("1200.00", "1200") && !pipeLength.MatchesValue("1200", "12"),
            "写回后按数值核对长度");
        Check(!Rule(hvac, duct.Name, "材质").MatchesValue("镀锌钢板", "钢板"), "写回后核对完整材质名称");
        foreach (string name in new[] { "编号", "型号规格", "主体材质" })
            Check(Rule(hvac, "一般通用通风机", name).Source == "[Type]>='STRING'", $"通用通风机 {name} 为文字");
        foreach (string name in new[] { "风量", "风机全压", "机外余压", "转速", "单位风量耗功率" })
            Check(Rule(hvac, "一般通用通风机", name).Source == "[Type]>='REAL'", $"通用通风机 {name} 为实数");
        Validate(Rule(hvac, "一般通用通风机", "风机效率"), new[] { "0", "100" }, new[] { "-1", "100.1", "90%" });
        Check(Rule("电气·智能化", "一联单控跷板开关", "厚度").IsNumber, "原始 NUMBER 类型保留");

        using var supplied = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            "{\"standardName\":\"测试标准\",\"nodes\":[" + string.Join(",", ShenzhenStandard.Majors.SelectMany(major => new[]
            {
                "{\"name\":\"只有编码\",\"major\":\"" + major + "\",\"identifier\":\"深圳构件标识\",\"code\":\"test-code\",\"attrs\":[]}",
                "{\"name\":\"标识字段\",\"major\":\"" + major + "\",\"identifier\":\"深圳构件标识\",\"identifierRequired\":true,\"attrs\":[]}",
                "{\"name\":\"属性规则\",\"major\":\"" + major + "\",\"identifier\":\"深圳构件标识\",\"attrs\":[{\"name\":\"材质\",\"filedType\":\"文字\"}]}",
                "{\"name\":\"旧属性规则\",\"major\":\"" + major + "\",\"identifier\":\"深圳构件标识\",\"code\":\"test-code\",\"attrs\":[{\"name\":\"材质\",\"filedType\":\"文字\"}]}"
            })) + "]}"));
        var overrideNodes = ShenzhenStandard.Read(supplied).Nodes;
        var overrideMatcher = new StandardMatcher(overrideNodes.Where(node => node.Major == hvac));
        Check(overrideMatcher.MatchRules("其他族", "只有编码", element).Length == 0, "忽略旧包中只有编码的节点");
        Check(overrideMatcher.MatchRules("其他族", "标识字段", element).Single().IdentifierRequired, "无编码也保留标识字段创建规则");
        Check(overrideMatcher.MatchRules("其他族", "属性规则", element).Single().Attrs.Single().Name == "材质", "无编码也保留属性创建规则");
        Check(overrideMatcher.MatchRules("其他族", "旧属性规则", element).Single().Attrs.Single().Name == "材质", "旧包中的编码不影响属性规则");
        Check(overrideMatcher.MatchRules("其他族", "test-code", element).Length == 0, "不按编码匹配构件");

        Check(matcher.MatchIfcLabel("镀锌钢板风管", element, "通风管道")?.IfcIdentifier == "[SJG76]镀锌钢板风管",
            "风管用源规则中文标签导出 IFC 分类关联");
        Check(matcher.MatchIfcLabel("通风管道", element, null) == null && Node(hvac, "通风管道").Attrs.Length == 8,
            "风管规则分支可用于创建属性，只有白名单中的标签可写入标识");
        Check(plumbingMatcher.MatchIfcLabel("三通", element, "管件")?.IfcIdentifier == "[SJG76]三通", "给排水管件标签");
        Check(plumbingMatcher.MatchRules("沟槽管件", "异径三通 DN100", element, "管件", "三通").Single().Name == "三通",
            "非标准族名可按管件词给出待确认标签");
        Check(plumbingMatcher.MatchIfcLabel("给水系统", "深圳系统标识", "给水排水系统")?.IfcIdentifier == "[SJG76]给水系统" &&
              plumbingMatcher.MatchIfcLabel("给水排水系统", "深圳系统标识", "给水排水系统") == null, "系统使用白名单名称");
        Check(electricalMatcher.MatchIfcLabel("标准层", "深圳空间标识", "楼层")?.IfcIdentifier == "[SJG76]标准层" &&
              electricalMatcher.MatchIfcLabel("楼层", "深圳空间标识", "楼层") == null, "楼层只能使用七个规定标签");
        Check(electricalMatcher.MatchIfcLabel("电缆桥架配件", element, "电缆桥架配件")?.IfcIdentifier == "[SJG76]电缆桥架配件",
            "桥架配件即使没有普通属性也需要有效标识");
        Check(ShenzhenStandard.ReadIfcLabel(" [SJG76] 标准层 : 地下二层 ") == "标准层" &&
              ShenzhenStandard.ReadIfcLabel("[其他体系]标准层") == null &&
              ShenzhenStandard.ReadIfcLabel("标准层") == "标准层", "识别 IFC 导出字段里的深圳标签并区分其他体系");
        foreach (var value in new[] { "镀锌钢板风管", "[sjg76]镀锌钢板风管", "[SJG76] 镀锌钢板风管 : 送风" })
            Check(matcher.MatchIfcLabel(ShenzhenStandard.ReadIfcLabel(value), element, "通风管道") == duct,
                "风管已有标识可读回 " + value);

        const string primary = "ClassificationCode(10)";
        foreach (var (rules, identifier, branch, choice, previous) in new[]
        {
            (matcher, "深圳空间标识", "楼层", "标准层", "设备层"),
            (matcher, "深圳系统标识", "系统", "机械送风系统", "机械排风系统"),
            (plumbingMatcher, "深圳系统标识", "给水排水系统", "给水系统", "排水系统"),
            (matcher, element, "通风管道附件", "风管三通", "风管弯头"),
            (matcher, element, "通风管道", "镀锌钢板风管", "不锈钢风管")
        })
        {
            var selectedLabel = rules.MatchIfcLabel(choice, identifier, branch)!;
            foreach (var old in new[] { null, previous, choice, "[SJG76]" + previous })
            {
                var reading = rules.ReadIdentifier(identifier, branch, field => (field == primary ? old : null, null));
                var plan = reading.Plan(selectedLabel, manual: true, exactName: false);
                Check(plan.WriteValue == "[SJG76]" + choice && reading.Target == primary,
                    $"{branch} 直接填写或覆盖已有值 {old}");
                var after = rules.ReadIdentifier(identifier, branch, field => (field == reading.Target ? plan.WriteValue : null, null));
                var inspected = after.Plan(after.Match, manual: false, exactName: false);
                Check(after.Value == choice && after.Match == selectedLabel && inspected.Issue == null && inspected.WriteValue == null,
                    $"{branch} 写回后清除标识待处理状态");
            }
        }
        foreach (var slot in new[] { "ClassificationCode", "ClassificationCode(2)", "ClassificationCode(9)", primary })
        {
            var reading = matcher.ReadIdentifier(element, "通风管道", field => (field == slot ? duct.Name : null, null));
            Check(reading.Match == duct && reading.Target == slot && reading.Plan(duct, false, false).Issue == null,
                "已有标识按原导出字段识别和修改 " + slot);
        }
        var legacy = matcher.ReadIdentifier(element, "通风管道", name => (name == element ? duct.Name : null, null));
        Check(legacy.Value == duct.Name && legacy.FromNamedParameter && legacy.Match == duct && legacy.Target == primary &&
            legacy.Plan(duct, false, false) == (null, duct.IfcIdentifier), "中文标识直接回显并可同步到 IFC");
        var occupied = matcher.ReadIdentifier(element, "通风管道", name => (name == primary ? "[其他体系]A" : null, null));
        Check(occupied.Match == null && occupied.Target != primary && occupied.Plan(duct, true, false).WriteValue == duct.IfcIdentifier,
            "保留其他体系并选择空闲的 IFC 字段");
        var wrongBranch = matcher.ReadIdentifier(element, "通风管道", name => (name == primary ? "[SJG76]风管弯头" : null, null));
        Check(wrongBranch.Match == null && wrongBranch.Plan(duct, false, true).WriteValue == null &&
            wrongBranch.Plan(duct, true, false).WriteValue == duct.IfcIdentifier, "错误标识可由人工直接覆盖");
        Check(!StandardMatcher.IsExactName(duct, "矩形风管", "镀锌钢板 0.6") &&
            StandardMatcher.IsExactName(duct, "风管", "镀锌钢板风管"), "区分精确名称和待确认建议");
        Check(standard.Nodes.Any(node => node.Major == "给排水" && node.RequiresSystem), "保留给排水系统归属要求");
        Check(ShenzhenStandard.IfcPropertyType(new[] { Rule(hvac, duct.Name, "矩形风管宽度") }, "Length") == "Length" &&
              ShenzhenStandard.IfcPropertyType(new[] { Rule(hvac, "一般通用通风机", "风机效率") }, "Number") == "Real" &&
              ShenzhenStandard.IfcPropertyType(new[] { Rule(hvac, duct.Name, "材质") }, "Text") == "Text",
            "IFC 映射保留物理长度、实数和文字");
        using var mapping = new StringWriter();
        foreach (var name in new[] { "额定电压", "额定功率", "风量", "质量", "主体材质", "材质", "长度" })
        {
            var guid = ParameterTargets.StableGuid(name);
            Check(ParameterTargets.AvailableGuid(name, _ => false) == guid &&
                ParameterTargets.AvailableGuid(name, id => id == guid) != guid, name + " 仅在 GUID 已占用时更换 GUID");
            foreach (var alias in new[] { "SJG76_" + name, "SJG76_" + name + "_2", "SJG76_" + name + "_12" })
                Check(ParameterTargets.LegacyName(alias, ParameterTargets.StableGuid(alias)) == name &&
                    ParameterTargets.LegacyName(alias, Guid.NewGuid()) == null, "仅迁移插件创建的旧字段 " + alias);
            Check(ParameterTargets.LegacyName(name, guid) == null, "正式参数不能被当成迁移源 " + name);
        }
        ShenzhenStandard.WriteIfcPropertySet(mapping, new[] { ("材质", "Text"),
            ("长度", "Length"), ("矩形风管宽度", "Length") });
        Check(mapping.ToString().StartsWith("PropertySet:\tPset_SJG76\tI\tIfcElement", StringComparison.Ordinal) &&
              mapping.ToString().Contains("\t材质\tText\t材质") && mapping.ToString().Contains("\t长度\tLength\t长度") &&
              mapping.ToString().Contains("\t矩形风管宽度\tLength\t矩形风管宽度"), "IFC 映射使用规则原名");

        var drafts = new PropertyDrafts();
        drafts.Set(hvac, 11, "矩形风管宽度", "mm", "500");
        drafts.Set(hvac, 12, "矩形风管宽度", "mm", "500");
        drafts.Set(hvac, 12, "矩形风管宽度", "mm", "600");
        Check(drafts.Get("给排水", 11, "矩形风管宽度", "mm") == null &&
              drafts.Get(hvac, 11, "矩形风管宽度", "") == null, "切换专业或输入单位不会误用草稿");
        Check(drafts.Get(hvac, 11, "矩形风管宽度", "mm") == "500" &&
              drafts.Get(hvac, 12, "矩形风管宽度", "mm") == "600", "实例修改保留其他构件的类型批填草稿");
        drafts.Set(hvac, 11, "矩形风管宽度", "mm", null);
        Check(drafts.Get(hvac, 11, "矩形风管宽度", "mm") == null &&
              drafts.Get(hvac, 12, "矩形风管宽度", "mm") == "600", "仅清理已提交的草稿");

        var selection = new TreeSelection<string>();
        var visible = new[] { "风管", "矩形风管", "圆形风管", "标高" };
        selection.Select("矩形风管", false, false, visible);
        selection.Select("标高", true, false, visible);
        Check(selection.Nodes.ToHashSet().SetEquals(new[] { "矩形风管", "圆形风管", "标高" }), "Shift 选取可见的连续范围");
        selection.Select("圆形风管", false, true, visible);
        selection.Select("风管", false, true, visible);
        Check(selection.Nodes.ToHashSet().SetEquals(new[] { "风管", "矩形风管", "标高" }), "Ctrl 增减非连续节点");
        var selectedItems = selection.Targets(node => node == "风管" ? new[] { 11, 12, 13 } :
            node == "矩形风管" ? new[] { 11, 12 } : new[] { 20 });
        Check(selectedItems.OrderBy(id => id).SequenceEqual(new[] { 11, 12, 13, 20 }), "父节点遍历所有后代，父子重叠时每个构件只填一次");
        selection.Remove("矩形风管");
        Check(selection.Nodes.ToHashSet().SetEquals(new[] { "风管", "标高" }), "批填后仅移除被筛掉的节点");
        selection.Select("圆形风管", true, false, new[] { "风管", "圆形风管", "标高" });
        Check(selection.Nodes.ToHashSet().SetEquals(new[] { "风管", "圆形风管" }), "刷新保留 Shift 锚点");
        selection.Select("标高", true, false, new[] { "标高" });
        Check(selection.Nodes.SequenceEqual(new[] { "标高" }), "锚点隐藏时以当前节点开始新范围");
        selection.Clear();
        Check(selection.Nodes.Count == 0, "重建模型树清空旧节点引用");
        var storeyLabels = electricalMatcher.IfcLabels("深圳空间标识", "楼层").Select(node => node.Name).ToArray();
        Check(storeyLabels.Length == 7 && storeyLabels.Contains("标准层") && !storeyLabels.Contains("楼层"),
            "右侧楼层标识只提供检测规则允许的七类标签");
        var pipeFittingLabels = plumbingMatcher.IfcLabels("深圳构件标识", "管件").Select(node => node.Name).ToArray();
        Check(pipeFittingLabels.Contains("三通") && !pipeFittingLabels.Contains("标准层") && !pipeFittingLabels.Contains("水管道"),
            "右侧标识选择限制在所属对象的规则分支");

        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 3000; i++)
            Check(matcher.Match("风管", "镀锌钢板风管-" + i, element).Single() == duct, "3000 个名称匹配");
        Console.WriteLine($"标准包、分类匹配和值域校验通过。纯规则匹配 3000 个名称用时 {watch.ElapsedMilliseconds} ms。");
    }

    private static void ValidateHvacTree(StandardMatcher matcher)
    {
        const string element = "深圳构件标识";
        const string hvac = "通风空调·燃气";
        ModelItem Read(Element instance, BuiltInCategory category, string family, string type, string? namedLabel = null)
        {
            instance.Category.Id.IntegerValue = (int)category;
            instance.Document.Type = new ElementType { FamilyName = family, Name = type };
            var item = new ModelItem(instance);
            var ancestor = item.RuleAncestor(hvac);
            item.Candidates = matcher.MatchRules(item.Family, item.ClassificationType, item.Identifier, ancestor, item.MatchContext);
            var reading = matcher.ReadIdentifier(item.Identifier, ancestor,
                name => (name == item.Identifier ? namedLabel : null, null));
            item.IdentifierReading = reading;
            var plan = reading.Plan(item.Match, false, item.Match != null && item.ConfirmsIfcLabel(item.Match));
            item.IdentifierStatus = (reading.Value, plan.Issue, plan.WriteValue == null ? null :
                new ParameterWrite(item, reading.Target, ParameterType.Text, plan.WriteValue));
            return item;
        }

        foreach (var (family, expected, count) in new[]
        {
            ("排风-轴流风机", "轴流式风机", 13),
            ("消防轴流风机", "消防轴流式风机", 13),
            ("风机盘管", "风机盘管机组", 20),
            ("卧式-风机盘管", "卧式风机盘管机组", 20),
            ("多联机-室内机", "多联机室内机", 10),
            ("多联机_室外机", "多联机室外机", 12),
            ("立式空气处理机组", "立式空调机组", 20),
            ("空气处理机", "构件", 0),
            ("AHU-01", "构件", 0)
        })
        {
            var equipment = Read(new FamilyInstance(), BuiltInCategory.OST_MechanicalEquipment, family, "设备-01");
            var rule = equipment.Candidates.Single();
            Check(rule.Name == expected && rule.Attrs.Length == count, family + " 在暖通树中保留并匹配适用属性");
            Check(equipment.IdentifierStatus.Write == null && !equipment.IsAssigned(_ => null),
                family + " 的近似匹配须人工确认标识");
        }
        Check(Read(new FamilyInstance(), BuiltInCategory.OST_GenericModel, "多联机", "室外机-01").Match?.Name == "多联机室外机",
            "跨族名和类型名匹配多联机");
        Check(Read(new DirectShape(), BuiltInCategory.OST_GenericModel, "自定义", "AHU").Match?.Name == "构件",
            "无名称匹配的直接形状仍可选择标识");
        foreach (var category in new[] { BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_FlexPipeCurves })
        {
            var water = Read(new MEPCurve(), category, "空调水管", "DN100");
            Check(water.Match?.Name == "水管道" && water.Match.Attrs.Any(rule => rule.Name == "材质"),
                category + " 空调水管保留水管道属性");
            Check(Read(new MEPCurve(), category, "管道", "燃气无缝钢管").Match?.Name == "燃气无缝钢管",
                "已匹配燃气管道时优先用具体规则");
        }
        Check(matcher.MatchIfcLabel("卧式空调机组", element, "构件")?.Attrs.Length == 20 &&
            matcher.MatchIfcLabel("空气处理机", element, "构件") == null,
            "空气处理机可选适用的机组标签，保留检测规则的中文标识约束");

        var valve = Read(new FamilyInstance(), BuiltInCategory.OST_DuctAccessory, "自定义", "F1", "防火阀");
        valve.MissingSystem = true;
        Check(valve.IdentifierStatus.Write != null && valve.HasIdentifierValue && valve.IsAssigned(_ => null),
            "已读取的中文标识可隐藏，待同步 IFC 和系统归属单独检查");
        valve.ManualMatch = valve.IdentifierReading.Match;
        Check(!valve.IsAssigned(_ => null), "保留待提交的标识草稿");

        var pipe = Read(new MEPCurve(), BuiltInCategory.OST_PipeCurves, "管道", "DN80", "无缝钢管道");
        foreach (var rule in pipe.Match!.Attrs)
            pipe.Attributes.Add(new AttributeState(pipe, rule, "模型值", rule.SourceName, null, true) { NeedsParameter = true });
        Check(pipe.Attributes.Count == 3 && pipe.IsAssigned(_ => null), "可回填的模型已有值可隐藏");
        Check(!pipe.IsAssigned(state => state.Rule.Name == "材质" ? "钢材" : null), "保留已读值上的覆盖草稿");
        var material = pipe.Attributes.Single(state => state.Rule.Name == "材质");
        pipe.Attributes.Remove(material);
        foreach (string? value in new[] { null, " ", "错误值" })
        {
            var missing = new AttributeState(pipe, material.Rule, value, "材质", value == "错误值" ? "类型错误" : null, false);
            pipe.Attributes.Add(missing);
            Check(!missing.HasModelValue && !pipe.IsAssigned(_ => null), "空值或无效值应继续显示");
            pipe.Attributes.Remove(missing);
        }

        var duct = Read(new MEPCurve(), BuiltInCategory.OST_DuctCurves, "矩形风管", "送风", "镀锌钢板风管");
        foreach (var rule in duct.Match!.Attrs)
        {
            bool otherShape = rule.Name == "圆形风管直径";
            string? value = otherShape ? null : rule.IsNumeric ? "200" : "已填写";
            duct.Attributes.Add(new AttributeState(duct, rule, value, rule.Name, rule.Validate(value), false)
                { OtherDuctShape = otherShape });
        }
        Check(duct.IsAssigned(_ => null) && !duct.IsAssigned(state => state.OtherDuctShape ? "0" : null),
            "矩形风管可在直径空缺时隐藏，手动填写的直径草稿仍需显示");
    }

    private static void Validate(StandardAttribute rule, string[] valid, string[] invalid)
    {
        foreach (string value in valid)
            Check(rule.Validate(value) == null, rule.Name + " 应接受 " + value);
        foreach (string value in invalid)
            Check(rule.Validate(value) != null, rule.Name + " 应拒绝 " + value);
    }

    private static void Check(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException(description);
    }
}
