using System;
using System.Diagnostics;
using System.Linq;
using PlugHub.ShenzhenParameters;

internal static class Program
{
    private static void Main()
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream("ShenzhenStandard.json")!;
        var standard = ShenzhenStandard.Read(stream);
        Check(standard.Nodes.Length == 6336 && standard.Nodes.Sum(node => node.Attrs.Length) == 9475, "六专业类型与属性条目");
        Check(standard.Nodes.Count(node => node.Attrs.Length > 0) == 1280, "含属性的分类数");
        Check(standard.Nodes.Sum(node => node.Attrs.Count(rule => rule.Enum != null)) == 257, "枚举覆盖");
        Check(standard.Nodes.Sum(node => node.Attrs.Count(rule => rule.Range != null)) == 1402, "值域覆盖");
        Check(standard.Nodes.All(node => node.Code == null), "示例编码不得进入生产标准包");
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
        Check(matcher.Match("其他族", "矩形风管三通_法兰", element).Single().Name == "风管三通", "包含标准关键词");
        Check(matcher.Match("风管附件", "分流三通", element, "通风管道附件", "风管三通").Single().Name == "风管三通", "风管接头关键词");
        Check(matcher.Match("矩形风管", "镀锌钢板 0.6", element, "通风管道", duct.Name).Single() == duct, "风管材质关键词");
        Check(matcher.MatchRules("其他族", "未收录类型", element).Length == 0, "没有规则匹配的构件应过滤");
        Check(matcher.MatchRules("矩形风管", "镀锌钢板 0.6", element, "通风管道", duct.Name).Single() == duct, "保留由上下文匹配的有规则构件");
        Check(matcher.MatchRules("其他族", duct.Name, element).Single().Attrs.Length == 8, "保留匹配分类的全部继承属性");
        Check(matcher.Match("其他族", "镀锌钢板风管", "深圳系统标识").Length == 0, "标识类别隔离");
        Check(Node("给排水", "板式换热器").Attrs.Length == 0, "专业间同名规则不串用");
        var plumbingMatcher = new StandardMatcher(standard.Nodes.Where(node => node.Major == "给排水"));
        Check(plumbingMatcher.MatchRules("其他族", "板式换热器", element).Length == 0, "过滤当前专业没有属性或编码规则的分类");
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
        foreach (string name in new[] { "编号", "型号规格", "主体材质" })
            Check(Rule(hvac, "一般通用通风机", name).Source == "[Type]>='STRING'", $"通用通风机 {name} 为文字");
        foreach (string name in new[] { "风量", "风机全压", "机外余压", "转速", "单位风量耗功率" })
            Check(Rule(hvac, "一般通用通风机", name).Source == "[Type]>='REAL'", $"通用通风机 {name} 为实数");
        Validate(Rule(hvac, "一般通用通风机", "风机效率"), new[] { "0", "100" }, new[] { "-1", "100.1", "90%" });
        Check(Rule("电气·智能化", "一联单控跷板开关", "厚度").IsNumber, "原始 NUMBER 类型保留");

        using var supplied = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            "{\"standardName\":\"测试标准\",\"nodes\":[" + string.Join(",", ShenzhenStandard.Majors.Select(major =>
                "{\"name\":\"样例\",\"major\":\"" + major + "\",\"identifier\":\"深圳构件标识\",\"code\":\"test-code\",\"attrs\":[]}")) + "]}"));
        var overrideNodes = ShenzhenStandard.Read(supplied).Nodes;
        Check(overrideNodes.All(node => node.Code == "test-code"), "有效覆盖包中的分类编码");
        var overrideMatcher = new StandardMatcher(overrideNodes.Where(node => node.Major == hvac));
        Check(overrideMatcher.MatchRules("其他族", "样例", element).Single().Code == "test-code", "保留只有编码规则的构件");

        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 3000; i++)
            Check(matcher.Match("风管", "镀锌钢板风管-" + i, element).Single() == duct, "3000 个名称匹配");
        Console.WriteLine($"标准包、分类匹配和值域校验通过。纯规则匹配 3000 个名称用时 {watch.ElapsedMilliseconds} ms。");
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
