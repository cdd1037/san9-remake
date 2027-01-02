<h1 align="center">San9 Remake</h1>

<p align="center">基于 Godot 和 C# 独立开发的《三国志 IX》非官方开源重制版</p>

<p align="center">
  <img alt="Godot 4.7.2" src="https://img.shields.io/badge/Godot-4.7.2-478CBF?logo=godotengine&amp;logoColor=white">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&amp;logoColor=white">
  <a href="LICENSE"><img alt="GPL-3.0-only" src="https://img.shields.io/badge/license-GPL--3.0--only-22863A"></a>
</p>

<p align="center">
  <a href="https://github.com/cdd1037/san9-remake/releases"><strong>下载桌面版</strong></a> ·
  <a href="#快速开始">快速开始</a> ·
  <a href="docs/mods/README.md">模组指南</a> ·
  <a href="docs/README.md">开发文档</a> ·
  <a href="specs/plans/roadmap.md">路线图</a>
</p>

San9 Remake 保留原作按旬下令、逐日推进的单机玩法，支持 Windows、Linux 和 macOS。项目内置资料、剧本和地图编辑器，可将改动发布为模组，也可以通过 C# 插件扩展游戏规则。

游戏模拟与 Godot 客户端相互独立。同一套规则既用于桌面版，也可通过 [Headless](docs/headless.md) 在命令行运行自动对局，复现战局并对比 AI 决策。

## 开发进度

**目前处于开发阶段，桌面版已可游玩。** 当前重点是改进 AI 的多线作战与增援调度，验证全地图长期对局的稳定性。

| 模块 | 当前状态 |
| --- | --- |
| [核心玩法](docs/history/README.md#核心玩法阶段) | 内政、人事、行军、战斗、外交、计略、武将成长、事件与结局已通过阶段验收。 |
| [桌面客户端](specs/plans/presentation.md) | 支持新局、存读档和游戏设置，已接入战斗演出、音乐与影片。战报和事件提示仍在完善。 |
| [电脑势力与军团委任](specs/plans/ai-evolution.md#当前复查重点) | 已实现自主决策和军团内协同。与原作的行为对照及全地图十年对局验收尚未完成。 |
| [内容编辑](docs/client-content.md#编辑入口与生效范围) | 可编辑武将、头像、兵法、剧本初始状态和地图，支持[从编辑器发布模组](docs/mods/README.md#从编辑器发布)。 |
| [模组管理](docs/mods/README.md) | 支持数据补丁、资源替换、C# 插件和冲突检查。不同方案的存档与编辑草稿相互独立。 |

## 快速开始

> [!IMPORTANT]
> 请自备合法取得的《三国志 IX》繁体中文威力加强版（1.0.1.0 脱壳版或 Steam 版）。仓库和发行包均不含原版程序及游戏资源。

1. 从 [Releases](https://github.com/cdd1037/san9-remake/releases) 下载对应平台的发行包，解压后运行 `San9R`。支持 Windows x64、Linux x64 和 macOS 14 及以上版本（Apple Silicon）。
2. 首次启动时，Windows 会自动查找并读取 Steam 安装目录。未找到时，手动选择直接包含 `San9PK.exe` 或 `San9WPK.exe`、S9 数据和剧本文件的原版目录，点击「进入游戏」。
3. 保留原版安装目录。游戏只读取其中的资源，存档和编辑内容另存到玩家目录。已有标准内容包也可以继续使用。

切换资源来源或排查加载问题，请查看[内容来源说明](docs/client-content.md#桌面内容来源)。升级前请备份[存档和编辑资料](docs/mods/README.md#文件位置)，开发版不会自动迁移旧格式数据。

## 从源码运行

安装 .NET 10 SDK 和 Godot 4.7.2 .NET。按[字体说明](src/San9.Client.Godot/assets/README.md)将 `LXGWWenKaiMonoGBLite-Medium.ttf` 放入 `src/San9.Client.Godot/assets/`。

### 准备内容

将 `private/game-files` 替换为原版目录，在仓库根目录执行以下命令。

```powershell
dotnet run --project src/San9.Tools -- prepare-content --game-dir "private/game-files" --output "local/generated/content"
```

用 Godot 打开 [project.godot](src/San9.Client.Godot/project.godot)，构建 C# 并运行主场景。

只验证模拟逻辑时，可使用 [Headless](docs/headless.md) 自带的测试数据，无需原版资源。自动化测试见[测试说明](tests/README.md#运行入口)。

## 许可与版权

本项目自行编写的代码、工具、测试及文档采用 [GPL-3.0-only](LICENSE) 许可。第三方组件与字体遵循各自许可证。

[《三国志 IX》](https://store.steampowered.com/app/628050/) 的名称、商标及原作内容归光荣特库摩及相关权利人所有。本项目与其无隶属或背书关系。开源许可不授予原作内容及其转换资源的使用或再分发权。
