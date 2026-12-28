# 编写 C# 逻辑模组

[返回模组指南](README.md) · [包结构与清单](package.md) · [命令行](cli.md) · [宿主接口源码](../../src/San9.Mod.Hosting/ModContext.cs)

首版提供 C# 托管入口，支持修改指挥兵力和内政征兵上限。优先使用游戏原生扩展，只有尚未开放的规则需要改写方法时才在清单中显式启用 Harmony。逻辑模组在游戏进程内以当前用户权限运行，只有确认信任作者和本次安装内容后才应启用。变更插件、顺序或配置后须重启。

## 加载约定

游戏和 Headless 按已经解析的顺序加载插件。在初始化前，宿主核对接口版本、文件路径、配置和程序集身份。缺失依赖、重复身份、初始化异常或补丁失败会阻止本次启动。插件一旦开始执行，就不能保证撤销已经产生的效果。请查看首个错误，在新进程中使用 `--no-mods` 恢复。

插件包包含 `mod.json` 和清单中指定的 .NET 10 入口 DLL。入口路径相对插件根目录。可将私有托管依赖放在插件根目录下的 `dependencies/`，不支持多个同名程序集并存。宿主共享游戏程序集和 Harmony，勿把这些 DLL 一并打包。可选的 `settings.json` 必须是 JSON 对象，省略时按空对象处理。

使用正式注册接口时，在[通用清单](package.md#清单字段)中加入 `assembly` 和 `hostApiVersion`（当前为 1）。游戏规则更新后无需改清单。未启用 Harmony 时，宿主忽略旧清单中的 `supportedGameBuilds`。已安装的插件可以保留原文件，避免更改指纹。

Harmony 补丁依赖游戏内部实现，建议在游戏更新后复测。若只允许在已验证的构建上运行，可在 `useHarmony` 为 `true` 时填写 `supportedGameBuilds`。非空列表要求精确匹配其中一个构建标识，省略或留空数组则不限制构建。可在模组管理器顶部查看当前标识，或读取 `LogicModHost.GameBuild`。

只改界面的插件可以在 `mod.json` 中声明 [`"affectsGameplay": false`](package.md#存档与回放)，包括使用 Harmony 的界面插件。下面三个示例都修改玩法，保留默认判定。

## 编译并安装示例

三个[示例工程](../../samples/mods/README.md)都支持两种编译方式。安装 .NET 10 SDK 后，在源码仓库根目录运行时默认引用源码工程，在解压后的游戏目录运行时自动引用随游戏发布的 DLL。无需先启动游戏或安装 Godot 编辑器。

如果在仓库内针对某个发行版开发，使用 `dotnet build samples/mods/RewardBonus/RewardBonus.csproj -c Release "-p:San9GameDir=D:/Games/San9R"`。可传游戏根目录、`San9R.app` 或直接包含 `San9.Mod.Hosting.dll` 的目录。指定目录缺少必要文件会报告错误。

在仓库或游戏根目录用 PowerShell 批量编译、整理安装文件。每个输出目录包含清单、入口 DLL 和可选的参数声明。

```powershell
foreach ($name in 'CommanderBonus', 'RecruitBonus', 'RewardBonus') {
    $source = "samples/mods/$name"
    dotnet build "$source/$name.csproj" -c Release
    if ($LASTEXITCODE -ne 0) { throw "$name build failed" }
    $target = "local/generated/example-mods/$name"
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    Copy-Item -LiteralPath "$source/mod.json", "$source/bin/Release/net10.0/$name.dll" -Destination $target
    if (Test-Path -LiteralPath "$source/settings.schema.json") {
        Copy-Item -LiteralPath "$source/settings.schema.json" -Destination $target
    }
}
```

将 `local/generated/example-mods/` 下需要的示例子目录复制到[玩家根目录](README.md#文件位置)的 `mods/` 里。例如 `mods/CommanderBonus/` 应直接包含 `mod.json` 和 `CommanderBonus.dll`。在游戏中刷新、启用模组，点“保存并启用方案”，核对插件并确认信任，保存成功后重启。各示例可以独立安装。

- [CommanderBonus](../../samples/mods/CommanderBonus/CommanderBonus.cs) 默认增加 2000 指挥兵力。随包提供[参数声明](../../samples/mods/CommanderBonus/settings.schema.json)后，玩家可在“参数设置”中以 500 为步长调整至 0 至 10000 人。插件从 `context.Settings.GetProperty("bonus").GetUInt32()` 读取生效值。同名的包内配置会被声明默认值或玩家设置覆盖，其他键照常读取。
- [RecruitBonus](../../samples/mods/RecruitBonus/RecruitBonus.cs) 用原生接口将一次内政征兵的人数上限提高 25%，向下取整。原本能征 2100 人、资金和人口充足时，预览和实际征兵上限均为 2625 人。征满时花费 263 金。
- [RewardBonus](../../samples/mods/RewardBonus/RewardBonus.cs) 演示尚无原生接口的褒奖计算。忠诚度增加量额外加 1，最终忠诚度保持在 100 以内。可对照它的[清单](../../samples/mods/RewardBonus/mod.json)查看显式声明。

## 原生规则

在入口 DLL 中用 `[ModInitializer]` 标记一个静态同步方法，签名为 `static void Initialize(ModContext context)`。入口只能在初始化所在线程同步注册规则。宿主在初始化后一次性冻结全部规则，先按模组顺序、再按同一插件内的注册顺序执行变换。`Baseline` 是原始计算值，`Current` 是上一步结果。

- `context.RegisterCommanderCapacity` 修改个人指挥兵力上限。输入还包括是否为君主、爵位和官职上限。出征预览、AI 和实际兵力校验使用同一条规则，部队仍受阵形容量、驻军等限制。
- `context.RegisterRecruitCount` 修改内政征兵人数上限。输入还包括参与人数、统率合计、兵役人口、现有士兵、驻军容量和可用资金。每一步结果都会限制在 0 到 `Limit` 之间，受兵役人口、剩余驻军容量和每金可征 10 人的约束。未选择武将时可征人数为 0。征兵预览、内政规划评分和指令结算共用这一上限，玩家仍可只征其中一部分。

变换需要保持确定性。只读取输入和初始化时捕获的固定配置，避免依赖系统时间、外部随机数或进程内可变状态。游戏不会自动保存插件的静态字段。首版不支持新增需要跨存档保留的领域状态。

## Harmony 后备入口

只有显式声明 `"useHarmony": true` 时宿主才会以模组 ID 为补丁所有者对入口 DLL 执行一次 `PatchAll`。可同时提供原生入口，此时先调用入口，再应用补丁。省略标记方法的纯补丁插件必须声明该选项。该开关控制宿主行为，不能限制受信任代码自身能够执行的操作。

宿主共享 Lib.Harmony 2.4.3，许可证由发布脚本从 NuGet 包的 MIT 文件生成。补丁依赖内部方法签名，运行时内联或其他插件对同一方法的改动可能影响结果。请在实际游戏路径上检查效果，尤其是正式导出后的客户端。

[进程测试](../../tests/San9.Headless.Tests/LogicModTests.cs)用独立 DLL 验证原生注册、预览和结算一致性，以及显式补丁。导出客户端还须在目标平台实测具体补丁和依赖，调试构建的运行结果无法保证每个导出环境下的兼容性。
