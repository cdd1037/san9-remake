# 测试组织与运行

六个测试项目按依赖边界划分，公共 SDK、xUnit 和测试属性由 `tests/Directory.Build.props` 管理。默认解决方案包含五个测试项目；Headless 产品工程参与构建，其测试项目按触发条件独立运行。

## 职责

| 项目 | 主要负责 | 控制重复的原则 |
| --- | --- | --- |
| San9.Core.Tests | 领域规则、边界条件、随机消费、状态不变量 | 在这里展开规则输入矩阵 |
| San9.Application.Tests | 内容到运行态的接线、命令与查询、会话推进、存档和命令脚本 | 保留各功能接线与特殊状态往返，公共会话协议集中验证 |
| San9.Content.Tests | 内容契约、序列化、引用与资源校验 | 与具体原版格式无关的契约放在这里 |
| San9.Importer.San9PkTc101.Tests | 源格式识别、解析、转换与导出 | 验证源数据到共享语义的映射，不重复领域规则矩阵 |
| San9.Client.Godot.Tests | 客户端选取、坐标、显示状态、设置及 Rendering 逻辑 | 自动化逻辑验证不代表实际画面验收 |
| San9.Headless.Tests | 宿主参数、报告、文件产物、恢复与回放接线；真实 CLI 进程覆盖入口、标准流和插件加载隔离 | 领域场景直接调用宿主；仅在验证进程边界或需隔离插件时启动 CLI，不重复规则矩阵 |

Rendering 的测试目前与客户端测试放在一起。仅为目录对称而新增测试程序集不会增加覆盖；后续若需要独立于 Godot 构建和运行，再按依赖需要拆分。

`research/scripts/test_*.py` 验证研究工具，不属于产品 C# 测试集，修改相关 Python 脚本时单独运行对应测试。

Godot 历史画面验收脚本也不属于默认测试集，后续开发默认不执行；只有当前任务明确要求复现对应场景时才运行。脚本分类与入口见[Godot 历史画面验收](../docs/ui/client-verification.md)。

## 运行入口

按实际受影响行为选入口。局部逻辑或小幅规则调整可用受影响项目的定向测试完成验证。共享契约或跨层行为变更在交付前运行默认解决方案。跨目录移动、注释或纯文档变更本身不构成跨层行为变更。纯视觉调整与 Headless 的触发条件见下文。

`dotnet test` 默认包含构建，不在它之前另跑同范围 `dotnet build`。独立于该入口的项目或明确需要的引擎构建除外。最终所需范围通过后不再重复跑定向测试。失败后只重跑受修复影响的范围，未变范围复用已通过结果。

纯文档检查改动涉及的引用、章节锚点、命令与差异；文件或标题迁移时搜索入链，不默认扫描全仓文档。

在仓库根目录执行：

```powershell
# 局部改动：运行受影响项目，例如领域核心。
dotnet test tests/San9.Core.Tests/San9.Core.Tests.csproj

# 调试单个功能；不代替共享契约或跨层变更的全量验证。
dotnet test tests/San9.Application.Tests/San9.Application.Tests.csproj --filter FullyQualifiedName~TigerSearchSessionTests

# 默认全量：五个测试项目，不含 Headless 进程测试。
dotnet test San9Remake.slnx

# 按需验证 Headless CLI 和跨进程协议。
dotnet test tests/San9.Headless.Tests/San9.Headless.Tests.csproj

# 需要分析耗时时输出机器可读结果。
dotnet test San9Remake.slnx --logger "trx;LogFilePrefix=tests" --results-directory local/generated/verification/tests
```

同一代码、输入及相关配置已通过的验证不因准备提交而重复执行。后续只改文档不使代码测试失效；仅文件时间戳变化时先核对实际差异，不能据此判定必须重跑。`G01ScenarioTests` 默认使用公开夹具；设置 `SAN9_G01_SCENARIO` 会切换到指定本地剧本，不能把默认测试通过当作私有内容包已验收。

Headless 默认不运行。修改 CLI 参数解析、退出码、文件产物、存档／命令日志协议或其跨进程接线时，单独运行上述 Headless 命令；普通领域规则、界面和导入器改动运行对应测试即可。共享契约和跨层变更仍运行默认解决方案测试，只有涉及这些进程边界时才追加 Headless。修改公共测试配置时，还需单独验证 Headless 项目继承该配置后的构建与测试。

需要验证全部六个项目时，分别执行两个入口。历史全解决方案测试记录反映当时范围，不代表当前默认入口仍包含 Headless。

## 覆盖取舍

连续调整同一功能时，每轮只验证本次变化。涉及实战表现时，优先从一个典型存档回放到能判断结果的时点。整批改动收敛后，按累计影响统一做必要的全量测试和性能对照。多剧本对照、长局模拟和多轮性能复测留到阶段验收，用户明确要求或发现具体回归风险时再提前扩大范围。

视觉检查按任务需要和收益安排，AI 可主动查看改动效果并即时调整，无需另行请求用户授权；启动游戏、截图和等待用户验收不是固定交付门槛。用户指定验收分工或要求不启动游戏时遵从。交付如实说明实际检查范围，不把编译或单测通过称为视觉验收通过。

表现层按实际风险选择验证，不按所在目录统一要求单测：

| 变化 | 默认验证 |
| --- | --- |
| 布局、配色、字体、文案、装饰动画及效果参数，且不改变输入、状态或契约 | 可不新增或运行自动测试；编译与测试按实际风险和收益选择，无需为流程凑检查 |
| 输入映射、交互状态、动画连续性与时序、资源生命周期 | 运行受影响逻辑测试；对难以稳定人工复现的边界补充有价值的回归覆盖 |
| 内容契约、命令语义、领域状态或跨层行为 | 按对应项目与跨层验证要求执行，不因最终呈现在界面上而豁免 |

不为测试简单视觉代码额外拆分抽象，不把实现中的尺寸、颜色或补间参数抄成断言。坐标映射、状态切换和时间连续性等可独立判断的行为仍可自动验证；这些测试不能证明最终画面效果。

### 控制测试增量

新增用例前，先查相关规则、入口和状态的已有覆盖，明确还可能漏掉什么错误。已有覆盖足够时，运行相关测试即可。不添加只复述实现的断言，不按用例数、代码行数或测试与产品代码比例增删测试。

- **普通调整**优先更新已有用例，复用现有夹具。同一规则的输入差异可补参数行，避免把不同规则合并到难以定位失败的通用测试中。仅调整布局、文案或视觉参数时，按上表处理。
- **缺陷修复**优先用最小场景复现实际错误，尽量确认用例在修复前失败、修复后通过。已有用例能复现时直接沿用。
- **复杂规则**在负责该规则的层覆盖关键分支、边界和不变量。其他层只补独有的接线、状态往返或进程行为，避免逐层重复整套输入组合。
- **高成本验证**只在风险依赖真实存档、磁盘、独立进程或长局推进时使用相应入口。场景推进到足以判断结果的时点即可。
- **删除或替换功能**时同步清理只服务于旧行为的用例和夹具。合并或删除仍有效的用例前，核对它防止的错误、替代覆盖所在，以及是否会丢失独有入口或状态。

## 内容包检查与开局回归

`verify-content`、`verify-startup`、`verify-textures`、`verify-client`四个手动入口默认不调用；仅在用户明确要求，或有具体异常确需排查时选择对应入口和最小范围。代码、内容或转换器发生修改本身不自动触发这些命令，也不将其作为提交／交付固定检查；已有检查结果复用，转换器内部必要校验按原流程执行。

`San9.Tools verify-content`检查转换包和依赖文件，不创建游戏会话或解码全部PNG；`verify-textures`独立检查图片格式、尺寸及解码。全势力／两种模式的运行验证使用显式`verify-startup --content-root <目录> [--scenario <ID>]`，不作为每次转换的固定步骤。转换器及文本定向发布的局部验证不自动追加开局矩阵。命令与职责见[内容管线](../docs/client-content.md#校验职责)。

## 引擎交互与画面

[引擎交互检查](../docs/ui/engine-verification.md)集中维护资料编辑器、工作流／模态生命周期、开局控件、多选名单和界面偏好的入口、环境变量及成功标志。实际画面与试听按当前任务分工验收。

## 公共协议与进程覆盖

探索事件共用以下协议测试，各事件保留专有资格、效果、提示、命令接线和状态往返，避免逐个重复公共失败路径。

| 协议 | 集中覆盖位置 | 事件测试保留的内容 |
| --- | --- | --- |
| 等待响应时禁止保存 | `DailyTaskDecisionTests.TwoSameDayDecisionsContinueInMemoryAndReplayWithoutRepeatingDailyWork`；`SaveBoundaryTests` | 进入 `AwaitingDecision`、事件提示与恢复一致 |
| 同一响应重复提交不产生效果 | 上述日任务测试覆盖仍有待办和已恢复稳定两种状态；`PersistenceTests.OperationWatermarkSurvivesSave` 覆盖存档水位 | 首次响应的事件与领域状态变化 |
| 错误任务、错误阶段、公共互斥字段不修改状态 | `DailyTaskDecisionTests.InvalidResponsesAndNormalCommandsCannotMutatePendingDecision`；`StagedDailyTaskTests` 的过期阶段响应 | 投资金额、具体事件选项、事件专有载荷的校验 |

Headless 测试用独立目录保存产物。`HeadlessHostTests` 直接调用生产宿主，并以独立的 `TextWriter` 捕获输出。`HeadlessProcessTests` 验证两种命令模式、标准流、成功与失败退出码及跨进程存档和日志。失败输入由应用 API 准备。

`HeadlessModTests` 和 `HeadlessPluginTests` 按插件生命周期选择入口。数据包合成、禁用模组、信任失效和加载前校验直接调用宿主。加载程序集后，即使初始化失败，宿主也不能在同一进程重新初始化。涉及该阶段、Harmony 补丁或切换插件配置后重放的用例使用独立进程。

内容合法性与必需字段归 Content，会话指纹和接线归 Application，规则矩阵归 Core。表格样式中的精确数值须有规格依据；不能仅为固定实现常量增加断言。数量和耗时不是覆盖目标，历史整理基线由 Git 保留。

## 断言与夹具

- 编辑器测试按主题分组，每条用例独占临时目录。共享资料默认只创建剧本 `a`，跨剧本引用和私有覆盖按需增加。用 `dotnet test tests/San9.Application.Tests/San9.Application.Tests.csproj --filter FullyQualifiedName~Editor` 验证编辑器各组。
- 军事 AI 的通用、进攻、战役和支援测试共用 `MilitaryPlannerFixture`。用 `--filter FullyQualifiedName~MilitaryPlannerTests` 可以同时选中四组。
- 军事 AI 调优、长局模拟、胜率和性能对照以每个电脑势力一个军团为基准。选用单军团开局，关闭[自动划分军团](../specs/behavior/BEH-COMPANION-0001-settings-and-player-domestic.md#automatic-corps-options)。编组和跨军团协作专项按场景设置。复现旧局时保留存档已有军团，回放命令脚本时核对日志头的伴侣配置。军团设置不同的结果分开记录。
- 导入器测试用 `ScenarioArchiveFixture.Create` 构造空剧本归档，各记录测试自行填充特有字段。
- 大样本检查只执行依赖数据规模的操作，序列化顺序用内容可区分的小样本检查。
- 世界／会话快照使用共享 `StateAssert.Equal`／`NotEqual` 比较语义；只读查询可检查 `Revision`。失败时再生成字段诊断，不在普通断言中计算全世界哈希。
- 事件使用 `EventAssert.Equal` 比较类型、顺序、长度及字段。持久化测试使用真实产品存档，字节稳定性、格式和恢复隔离集中在 `PersistenceTests`。
- 分支夹具使用固定种子或 `TestSeeds` 并核对所需随机值，不在运行时搜索种子。内容合法性归 Content，规则矩阵归 Core，会话身份与接线归 Application。
- 导航粗路线表达意图，实际移动验证细步、碰撞、地形与跨岸；不以粗预览逐点相等作为验收。相关契约见[导航设计](../specs/navigation-redesign.md)。
- 录像功能已撤下；保留存档、精确恢复、确定性与显式命令脚本验证。当前 AI 按[现行验收标准](../specs/original-ai/acceptance.md)验证。
