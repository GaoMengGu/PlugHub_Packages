# PlugHub 外部插件包开发说明

## 分支命名

新任务分支按全局 AGENTS.md 规定使用 `type/short-description`；具体前缀和选择规则以全局约定为准。

本目录是 PlugHub 外部插件包开发项目。PlugHub 主框架只负责模块契约、发现、安装状态、排序、组合、诊断和 Revit 2020 入口适配，不直接包含业务功能。

## 目录结构

```text
PlugHub_Packages/
  packages.json
  build.ps1
  dist/
  src/
    PlugHub.DuctPreferredJunction/
      DuctPreferredJunctionModule.cs
      DuctPreferredJunctionSwitcherCommand.cs
    PlugHub.FamilyMaterialParameters/
      FamilyMaterialParametersModule.cs
      BatchAddMaterialParameterCommand.cs
    PlugHub.FamilyFileSaver/
      FamilyFileSaverModule.cs
      SaveFamilyFilesCommand.cs
      FamilySelectionWindow.xaml
    PlugHub.GridVisibility/
      GridVisibilityModule.cs
      ToggleGridVisibilityCommand.cs
    PlugHub.LevelVisibility/
      LevelVisibilityModule.cs
      ToggleLevelVisibilityCommand.cs
    PlugHub.MepTypeFilterVisibility/
      MepTypeFilterVisibilityModule.cs
      ApplyMepTypeFilterVisibilityCommand.cs
```

约定：

- 一个 DLL 项目对应一个独立插件包，或一组强相关功能。
- 一个命令文件只承载一个用户可触发功能的 Revit API 操作。
- 模块描述文件只实现 `IPlugHubModule.Describe()` 元数据，不写业务逻辑。
- `packages.json` 是 PlugHub 读取外部插件包的推荐入口，声明模块、功能和命令类型；平铺投放单个 DLL 时也可以使用 `<DllName>.packages.json`。
- 根 `indexVersion` 表示仓库索引和 Release 快照版本；`modules[].version` 表示单个模块在 PlugHub 框架中展示和比较的版本。

## 构建

本仓库与框架仓库须以 `PlugHub_Packages/`、`PlugHub/` 并列放置。插件项目和 CI 均从相邻 `PlugHub` 引用 Contracts。开发版 Contracts 的版本号可能同为 0.0.0，交付时需记录实际项目路径、框架提交和 DLL SHA256。

```powershell
.\build.ps1 -RevitApiDir "D:\Program Files\Autodesk\Revit 2020"
```

没有安装 Revit 的 CI 环境使用 NuGet 编译引用：

```powershell
.\build.ps1 -UseRevitApiNuGet
```

构建输出位于：

```text
dist/
```

`packages.json` 中的 module `assembly` 默认指向 `dist/*.dll`，feature 默认继承 module 的 `assembly` 作为命令程序集。因此可以直接把整个 `PlugHub_Packages` 文件夹配置为 PlugHub 本地插件包来源，或配置为仓库来源。

GitHub Actions 会在 `main` 分支构建后提交 `dist/*.dll`。`bin/obj` 和 `dist/*.pdb` 不进入仓库。

## 接入 PlugHub

方式一：配置本地来源。

在 PlugHub 的 `config\sources.json` 中启用或新增：

```json
{
  "id": "local-plughub-packages",
  "type": "localFolder",
  "path": "D:/AI/code/PlugHub_Packages",
  "manifestPath": "packages.json",
  "enabled": true
}
```

方式二：配置公开仓库来源。

在 PlugHub 的 `config\sources.json` 中启用或新增：

```json
{
  "id": "plughub-public-packages",
  "provider": "gitee",
  "visibility": "public",
  "repository": "https://gitee.com/GaoMengGu/PlugHub_Packages",
  "ref": "main",
  "manifestPath": "packages.json",
  "enabled": true
}
```

如果需要使用 GitHub 镜像，把 `provider` 改为 `github`，并把 `repository` 写成 `GaoMengGu/PlugHub_Packages`。

方式三：复制到投放目录。

将 `packages.json`、`dist` 和 `icons` 文件夹复制到 PlugHub 部署目录下的 `packages\dropins\<package-folder>`。PlugHub 启动时会递归扫描所有 `packages.json` 和 `*.packages.json`。

## 多插件包组织

一个来源目录可以包含多个插件包子文件夹，每个子文件夹放一份 `packages.json`。如果需要平铺投放，也可以使用 DLL 邻接清单 `<DllName>.packages.json`。例如：

```text
packages/dropins/
  DuctTools/
    packages.json
    dist/PlugHub.DuctPreferredJunction.dll
  FamilyTools/
    packages.json
    dist/PlugHub.FamilyMaterialParameters.dll
  ViewTools/
    packages.json
    dist/PlugHub.GridVisibility.dll
    dist/PlugHub.LevelVisibility.dll
```

## 新增插件包步骤

1. 新建 .NET Framework 4.8 类库项目。
2. 引用相邻 `PlugHub/src/PlugHub.Contracts/PlugHub.Contracts.csproj`，使用与目标框架匹配的 Contracts。
3. 创建一个模块描述类，实现 `IPlugHubModule`。
4. 创建一个命令类，实现 Revit 的 `IExternalCommand`。
5. 在 `packages.json` 中新增模块记录和功能记录，并为模块设置 `version` 和 `author`。
6. 放入 `icons/<feature>.png`，图标默认按 [icons.md](icons.md) 使用文生图生成候选，再后处理为 32×32 透明底 PNG；主体控制在 24×24 安全区，四周保留 4px 透明留白，不提交 64×64 或多倍图。
7. 运行 `build.ps1`，确认 DLL 输出到 `dist`。
8. 启动或重启 Revit，让 PlugHub 重新扫描插件包。

## 清单字段约定

- 根 `indexVersion` 必须使用 `V<major>.<minor>.<patch>`，由发布 workflow 在普通发布时自动递增；它只表示仓库索引和 Release 快照。
- `module.id` 和 `feature.id` 必须全局唯一。
- `module.version` 必须使用 `V<major>.<minor>.<patch>`。只在该模块实际变更时递增；仓库页展示和更新判断使用该字段。修 bug、改 Ribbon 名称或调整模块元数据递增 patch；新增兼容功能递增 minor；不兼容改动才递增 major。一次提交改到多个模块时，只递增实际变更的那些模块。
- `module.author` 当前统一写 `GAOMENGGU`；框架只保留该元数据，暂不参与调用。
- `module.displayName` 只用于一级工具分类，统一按业务归类：族相关为 `族工具`；土建相关为 `土建工具`；机电相关为 `机电工具`；出图/注释相关为 `出图工具`；管线综合调整相关为 `管综工具`；视图相关为 `视图工具`；无法归入上述业务面的统一为 `小工具`。新增模块优先按这个规则设置清单 `displayName`，并同步模块描述类的 `Name` 和功能 `Group`。
- `module.assembly` 指向命令 DLL。相对路径按插件包清单所在目录解析。
- `module.category` 和 `module.tags` 用于仓库筛选、默认布局和展示元数据。
- `feature.displayName`、`feature.description`、`feature.iconPath` 和 `feature.commandType` 是功能入口的主要字段。
- `feature.commandType` 必须是完整类型名，并实现 `Autodesk.Revit.UI.IExternalCommand`。
- `feature.commandAssembly` 不再写入；feature 默认继承所属 module 的 `assembly`。
- 模块 `enabled` / `visible` 和功能 `defaultState` 已从框架状态契约删除，不写入清单或描述类；安装状态决定功能资格。`order`、`buttonSize`、`feature.group`、`feature.category` 和 `feature.tags` 不写入仓库清单，布局由框架及用户本地配置负责。
- `iconPath` 为空时使用 PlugHub 默认图标；相对路径按插件包清单所在目录解析。仓库内真实图标必须遵循 [icons.md](icons.md)，默认使用文生图生成候选，并以后处理产出的 32×32 透明底 PNG 入库，保留 4px 安全留白以避免 Revit Ribbon 裁切。

## 随框架启动

仅 `PlugHub.ProjectAutoSave` 声明 `autoStart: true` 和 `startupType: PlugHub.ProjectAutoSave.ProjectAutoSaveApplication`，入口在同一 module `assembly` 中实现公开、无参的 Revit `IExternalApplication`。其余插件包省略这两个字段，通过命令入口按需执行。不要把 `type`、`IPlugHubModule.Initialize` 或按钮 `commandType` 当作启动入口，也不要额外注册独立 `.addin`。

自动保存入口在框架 `OnStartup` 返回前同步订阅 `UIControlledApplication.Idling`，不访问活动文档。事件发生后从 sender 获取 `UIApplication`，沿用现有 XML 设置、间隔和文档安全检查；首次默认关闭，已有启用设置在下次启动后继续生效。关闭保存开关仅跳过保存，保留事件订阅以便再次启用；框架 `OnShutdown` 注销事件并清理会话计时。刷新不重新初始化，更新、安装或卸载自启包须重启 Revit。

本次只移除旧状态成员及修正启动链路；保留模块描述、空 `Initialize/Shutdown`、功能 ID、commandKey 和排序等仍有用途的元数据。`dependsOn` 不提供启动依赖调度；`frameworkVersionRange` 不会执行兼容性拦截，需协调匹配框架与包构建。不要修改 `moduleSources.enabled`、来源权限或窗口自身 Visibility。

## 验证边界

本目录可以通过 `dotnet build` 验证 C# 编译。真实 Revit 命令行为必须在 Windows + Revit 2020 中使用测试模型副本或族文件副本验证。

构建完成后，检查自动保存生命周期、清单中每个模块的 DLL 和 Revit 入口，以及清单元数据：

```powershell
dotnet run --project tests/PlugHub.ProjectAutoSave.LifecycleValidation
.\tests\Validate-Package.ps1
```

回归用 Revit 测试替身验证注册、禁用/重新启用、文档保护、保存异常与关闭；实际 XML 读取/写入和 Revit UI 仍需在实机检查。Revit 2020 实机应覆盖无文档启动、已有启用设置、只注册一次、刷新后不重复注册、关闭后注销，以及包更新/卸载重启切换。退出 Revit 后回退时须同时恢复匹配框架、全部包 DLL/依赖和清单副本，不能只回滚 JSON。
