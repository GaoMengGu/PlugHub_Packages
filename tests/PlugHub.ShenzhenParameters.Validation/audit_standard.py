"""Rebuild the offline property catalog from the six V1.2.0 MVDLite files."""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import re
from zipfile import ZipFile

MAJORS = {
    "建筑": "建筑",
    "结构_钢结构_装配式混凝土": "结构",
    "给排水": "给排水",
    "通风空调_燃气": "通风空调·燃气",
    "电气_智能化": "电气·智能化",
    "总图": "总图",
}
PROPERTY = re.compile(r"^(.+?)->任意属性集->任意属性\('(.+?)'\)->属性值(.+)$")
PROTOTYPE_MAPPINGS = {
    "矩形风管宽度": "宽度",
    "矩形风管高度": "高度",
    "圆形风管直径": "直径",
    "保温隔热层厚度": "保温厚度",
    "型号规格": "型号",
    "主体材质": "材质",
}
EXAMPLES = {"压力等级": "低压 / 中压 / 高压", "连接方式": "法兰连接 / 承插连接"}
ALIASES = {"风管三通": ["三通"], "风管弯头": ["弯头"], "风管弯管": ["弯管"]}


def name(token):
    return token[2:-1] if token.startswith('$"') else token


def property_rule(field, expression):
    rule = {"name": field, "source": expression, "filedType": "文字"}
    if expression in ("[Type]>='REAL'", "[Type]>='NUMBER'"):
        rule["filedType"] = "数值"
    elif expression == "[Type]>='STRING'":
        pass
    elif re.fullmatch(r'="[^"]+"(?:\|"[^"]+")*', expression):
        rule["enum"] = re.findall(r'"([^"]+)"', expression)
    elif re.fullmatch(r"=\d+~\d+|>=?\s*\d+|\(>\d+且<=\d+\)", expression):
        rule["filedType"] = "数值"
        rule["range"] = expression.strip("=").replace(" ", "")
    elif re.fullmatch(r'=s"[^"]+"|=e"[^"]+"(?:\|e"[^"]+")*', expression):
        rule["range"] = expression[1:]
    else:
        raise ValueError(f"Unrecognized rule for {field}: {expression}")
    return rule


def read_rules(source, major, legacy):
    parents, tags, local = {}, set(), {}
    identifier_rules = {}
    system_labels = set()
    lines = source.splitlines()
    for number, line in enumerate(lines, 1):
        if "标识" in line and "存在且同深圳建筑信息模型语义字典标准保持一致" in line:
            owner, labels = lines[number].split("->类型标签 = ", 1)
            identifier_rules[name(owner)] = set(re.findall(r"'([^']+)'", labels))
        if line.startswith("需设置系统的机电构件->类型标签 = "):
            system_labels.update(re.findall(r"'([^']+)'", line))
        inheritance = re.fullmatch(r"(.+) 继承 (.+)", line)
        if inheritance:
            child, parent = map(name, inheritance.groups())
            assert child not in parents, child
            parents[child] = parent
        tag = re.match(r"^(.+?)->类型标签\s*=", line)
        if tag:
            tags.add(name(tag[1]))
        match = PROPERTY.fullmatch(line)
        if match:
            child, prop, expr = match.groups()
            rule = property_rule(prop, expr)
            rule["line"] = number
            fields = local.setdefault(name(child), {})
            assert prop not in fields, (child, prop)
            fields[prop] = rule
    assert sum(map(len, local.values())) == sum(line.startswith("# PropName = ") for line in lines)
    assert local.keys() <= tags <= parents.keys()
    assert not re.search(r"\b\d{2}-\d{2}(?:\.\d{2})+", source), "Check newly supplied codes"

    # Several disciplines list storey labels only in the identifier constraint.
    if "楼层" in identifier_rules:
        for label in identifier_rules["楼层"]:
            parents.setdefault(label, "楼层")
            tags.add(label)

    identifier_nodes = set()
    for root, labels in identifier_rules.items():
        identifier_nodes.add(root)
        for label in labels & tags:
            branch = {label}
            cursor = label
            while cursor != root and cursor in parents:
                cursor = parents[cursor]
                branch.add(cursor)
            if cursor == root:
                identifier_nodes.update(branch)

    nodes = []
    for child in sorted(tags):
        chain = [child]
        while parents[chain[-1]] in parents:
            ancestor = parents[chain[-1]]
            assert ancestor not in chain, chain
            chain.append(ancestor)
        root_ifc = parents[chain[-1]]
        suffix = {"IfcBuilding": "建筑", "IfcSpace": "空间", "IfcSpatialElement": "空间", "IfcSystem": "系统",
                  "IfcDistributionSystem": "系统", "IfcBuildingStorey": "空间"}.get(root_ifc, "构件")
        fields = {}
        for ancestor in reversed(chain):
            for prop, rule in local.get(ancestor, {}).items():
                if prop in fields:
                    assert fields[prop]["source"] == rule["source"], (child, prop)
                fields[prop] = {**rule, "definedOn": ancestor}
        old_attrs = {a["name"]: a for a in legacy.get(child, {}).get("attrs", [])}
        for prop, rule in fields.items():
            if rule["filedType"] == "数值" and old_attrs.get(prop, {}).get("unit") == "mm":
                rule["unit"] = "mm"
            if prop in PROTOTYPE_MAPPINGS:
                rule["revitParam"] = PROTOTYPE_MAPPINGS[prop]
            if prop in EXAMPLES and rule["filedType"] == "文字" and "range" not in rule and "enum" not in rule:
                rule["example"] = EXAMPLES[prop]
        node = {"name": child, "major": major, "parent": parents[child] if parents[child] in tags else "",
                "identifier": "深圳" + suffix + "标识", "attrs": [fields[key] for key in sorted(fields)]}
        if child in identifier_nodes:
            node["identifierRequired"] = True
            root = next((item for item in chain if item in identifier_rules), None)
            if child in identifier_rules.get(root, ()):
                node["ifcLabel"] = True
                if child in system_labels:
                    node["requiresSystem"] = True
        if child in ALIASES and major == MAJORS["通风空调_燃气"]:
            node["aliases"] = ALIASES[child]
        nodes.append(node)
    return nodes, sum(map(len, local.values()))


def compare(legacy, nodes):
    index = {(node["major"], node["name"]): node for node in nodes}
    counts = Counter()
    for key, node in legacy.items():
        revised = index.get((node["major"].replace("_", "·"), name(key)))
        if revised is None:
            counts["类型未命中所属专业"] += 1
            continue
        if name(node["parent"]) != revised["parent"]:
            counts["父节点差异"] += 1
        fields = {attr["name"]: attr for attr in revised["attrs"]}
        counts["缺少属性"] += len(fields.keys() - {attr["name"] for attr in node["attrs"]})
        for old in node["attrs"]:
            new = fields.get(old["name"])
            if new is None:
                counts["该专业无此属性规则"] += 1
                continue
            for field in ("filedType", "enum", "range"):
                if old.get(field) != new.get(field):
                    counts[field] += 1
    return dict(counts)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("legacy", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    legacy = {name(key): value for key, value in json.loads(args.legacy.read_text(encoding="utf-8-sig")).items()}
    nodes, sources = [], []
    with ZipFile(args.archive) as archive:
        for suffix, major in MAJORS.items():
            filename, = (f for f in archive.namelist() if f.endswith(f"_{suffix}V1.2.0.mvdlite"))
            raw = archive.read(filename)
            catalog, rule_count = read_rules(raw.decode("utf-8-sig"), major, legacy)
            nodes.extend(catalog)
            sources.append({"major": major, "file": filename, "sha256": hashlib.sha256(raw).hexdigest()})
            print(major, len(catalog), sum(bool(n["attrs"]) for n in catalog), rule_count, sum(len(n["attrs"]) for n in catalog))
    header = json.dumps({"standardName": "深圳市建筑工程BIM设计交付标准 V1.2.0", "sources": sources}, ensure_ascii=False)
    rows = ",\n".join("  " + json.dumps(node, ensure_ascii=False, separators=(",", ":")) for node in nodes)
    args.output.write_text(header[:-1] + ',\n"nodes": [\n' + rows + "\n]}\n", encoding="utf-8")
    print("原包与同专业规则差异", compare(legacy, nodes))
    print("枚举/值域", sum("enum" in a for n in nodes for a in n["attrs"]),
          sum("range" in a for n in nodes for a in n["attrs"]))


if __name__ == "__main__":
    main()
