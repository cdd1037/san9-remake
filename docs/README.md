# 项目文档

[构建和启动](../README.md#快速开始) · [工程流程](development/engineering-workflow.md#变更流程) · [测试入口](../tests/README.md#运行入口) · [路线图](../specs/plans/roadmap.md)

## 按开发任务查阅

| 任务 | 先查约定 | 定位与验证 |
| --- | --- | --- |
| 修改游戏规则 | [行为规格目录](../specs/behavior/README.md)、[设计决策](../specs/decisions/README.md) | [状态归属](architecture/runtime-state.md)、[测试覆盖取舍](../tests/README.md#覆盖取舍) |
| 排查电脑与委任 | [AI 开发入口](../specs/ai/README.md)、[待评估问题](../specs/plans/ai-evaluation.md) | [代码与测试](../src/San9.Application/AI/README.md)、[同档对照](headless.md#常规进攻同档对照) |
| 排查存档、回放和状态差异 | [模拟与存档](../specs/behavior/README.md#模拟与存档) | [状态诊断](development/state-diagnostics.md)、[进程验证](../tests/README.md#公共协议与进程覆盖) |
| 接入数据或地图 | [内容与导入](../specs/behavior/README.md#内容与导入)、[坐标](architecture/map-coordinates.md) | [内容核对](client-content.md#接入前的数据核对)、[地图导入](map-import.md)、[开局回归](../tests/README.md#内容包检查与开局回归) |
| 修改界面与表现 | [界面规格](../specs/behavior/README.md#界面与显示)、[UI 实现](ui/README.md) | [纹理资源](texture-resources.md)、[引擎检查](ui/engine-verification.md) |
| 研究原作或复查历史结果 | [原作证据](../research/README.md)、[研究方法](development/research-method.md) | [历史验收](history/README.md)、[性能记录](history/ai/turn-performance.md) |

## 使用与内容

| 需求 | 入口 |
| --- | --- |
| 转换、校验、准备与导出内容 | [内容管线](client-content.md) |
| 安装、制作与发布模组 | [模组指南](mods/README.md)、[文件位置](mods/README.md#文件位置)、[包结构](mods/package.md)、[数据补丁](mods/patches.md)、[逻辑插件](mods/logic.md)、[命令行](mods/cli.md) |
| 命令脚本、保存恢复与退出码 | [Headless](headless.md) |
| 界面、交互与显示约定 | [UI索引](ui/README.md) |
| 音频、影片资源准备 | [音频](audio-preparation.md)、[影片](movie-preparation.md) |
| 本地设置与跨局资料 | [用户设置](user-settings.md)、[玩家档案](player-profile.md) |
| 独立公共资料编辑 | [资料编辑器](shared-data-editor.md) |
| 剧本初始状态编辑 | [剧本编辑器](scenario-editor.md) |
| 地貌、地域与据点布局编辑 | [地图编辑器](map-editor.md) |

## 架构与开发

[运行时架构](architecture/README.md) · [协作与工具](development/README.md) · [目录职责](development/project-conventions.md#目录职责) · [测试说明](../tests/README.md)

## 规格、研究与历史

| 需要记录的内容 | 维护位置 |
| --- | --- |
| 已采用的行为、契约和验收 | [规格](../specs/README.md#规格维护)。重要取舍单列[决策](../specs/decisions/README.md) |
| 实现、操作与验证方式 | 本目录及各模块 README |
| 未交付工作与评估方法 | [计划](../specs/plans/README.md) |
| 原作事实、复现实验与反例 | [研究区](../research/README.md#目录与维护) |
| 阶段结果、旧设计与专项测量 | [历史资料](history/README.md) |
