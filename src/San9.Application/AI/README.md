# AI 工程边界

[按问题找规则与验收](../../../specs/ai/README.md#按问题查阅) · [规划边界](../../../specs/behavior/BEH-AI-0001-planning-boundary.md) · [军事决策](#军事决策) · [持久化与诊断](#持久化与诊断)

## 代码导览

自动控制从 [AutomaticTurnRunner](AutomaticTurnRunner.cs) 进入 [AiTurnRunner](AiTurnRunner.cs)，待决事项交给 [AutomaticResponseRunner](AutomaticResponseRunner.cs)。排查某项工作是否执行，依次查[权限](AiPermissions.cs)、[执行条件](AiWorkGate.cs)和[工作报告](AiWorkReport.cs)。

| 目录 | 职责和入口 | 代表性测试 |
| --- | --- | --- |
| 根目录 | [会话状态](AiState.cs)、[跨旬战役复核](AiState.Campaigns.cs)、[规划随机](AiRandom.cs) | [旬内调度与恢复](../../../tests/San9.Application.Tests/AI/AiCycleTests.cs) |
| Planning | [单次操作共享的查询](Planning/TurnPlanningContext.cs)、[地理](Planning/StrategicGeography.cs)、[地形路线](Planning/TerrainRoutes.cs)、[固定据点通路](Planning/BaseRoutes.cs)、[军团预算](Planning/CampaignBudget.cs)、[跨旬兵将预留](Planning/CampaignCommitments.cs)和[军事优先级](Planning/MilitaryPriorities.cs) | [通路复用](../../../tests/San9.Application.Tests/AI/Planning/TerrainRoutesTests.cs) |
| Domestic | [军团投影](Domestic/DomesticProjection.cs)、[内政](Domestic/DomesticWork.cs)、[经济](Domestic/EconomyPlanner.cs)和[玩家自动内政](Domestic/PlayerDomesticAutomation.cs) | [内政](../../../tests/San9.Application.Tests/AI/Domestic/DomesticWorkTests.cs) |
| Personnel | [人员配额与组织](Personnel/Staffing.cs)、[人事](Personnel/PersonnelPlanner.cs) | [军团组织](../../../tests/San9.Application.Tests/AI/Personnel/PersonnelPlanner.OrganizationTests.cs) |
| Strategy | [战略目标](Strategy/StrategyPlanner.cs)、[计略外交](Strategy/StrategyActions.cs)、[战役状态定义](Strategy/Campaign.cs) | [战略选择](../../../tests/San9.Application.Tests/AI/Strategy/StrategyPlannerRegressionTests.cs) |
| Military | [军事工作调度](Military/MilitaryPlanner.cs)、[战线](Military/Campaigns/FrontPlanner.cs)、[战役比较](Military/Campaigns/CampaignPlanner.cs)、[在途复核](Military/Campaigns/CampaignRouteReview.cs) | [战役与存读档](../../../tests/San9.Application.Tests/AI/Military/MilitaryPlanner.CampaignTests.cs)、[沿途风险](../../../tests/San9.Application.Tests/AI/Military/MilitaryPlanner.CampaignRouteTests.cs) |

## 调度与职责

- `GameSession` 管理事务、记录、命令水位与暂停续行。自动控制校验身份和稳定边界，按直属军团准备策略，依次执行工作并处理提交反馈。电脑待决通过公共命令答复，玩家待决暂停。工作 55 触发继任时，`AiContinuation` 保留游标和剩余候选，避免重复准备、抽样和提交。
- [军团日程](Planning/CorpsSchedule.cs)先处理紧急撤离和防守，再从最新账户判断交易是否紧迫。只有维持驻军或支付俸禄存在缺口时，交易才排在攻势前。此时[出兵来源](Military/Offense/AttackSources.cs)标出当旬需要的人手，交易比较替代人选能填补的缺口。其他人事、外交和经营工作从真实剩余资源选人。
- `StrategyPlanner` 选择偏好的势力或据点，区分委任、联盟、战役与自主选择，并按信望生成外交排名快照。`StrategyActions` 负责工作 25～36。赠与载荷、使者复验和军师评分见[预测与外交](../../../specs/ai/behavior.md#预测与外交)。
- [MissionOpponents](Strategy/StrategyPlanner.cs) 为一般委任的敌将登用、离间、烧夷、夺取、流言和请求出兵依次提供合格对手。每项工作各自选择首个可行组，不回写战略偏好。见[目标与配对顺序](../../../specs/ai/behavior.md#b18)。
- `DomesticProjection` 提供直属账户、保留需求、当前能力与获准拓扑。`DomesticWork` 负责工作 0～5，`EconomyPlanner` 负责 61 和 63。同一快照复用本军团观察，工作 63 可单独刷新一个据点。常规训练与探索向工作 63 共享[行动权限](../../../specs/ai/behavior.md#b13)，各工作独立调度。
- `Staffing` 维护批前配额、军团队列和辖区调整。`PersonnelPlanner` 负责候选排序、规划随机和提交。人物、任务和据点索引分别失效，详见[人员、轮转与预算](../../../specs/ai/behavior.md#人员轮转与预算)。
- 玩家脚本和 Headless 的经营命令使用 `DomesticObservation`、`DomesticPlanner` 和 `DomesticCommandSelection`。`AiPlanning` 提供独立分析随机和脚本预算。自动结束控制不调用这条路径。

## 军事决策

[MilitaryPlanner](Military/MilitaryPlanner.cs) 按工作创建各自的规划器，同一个军团在本次操作内复用查询。[MilitaryOrders](Military/MilitaryOrders.cs) 管理尝试额度、提交与反馈。整批预检后逐条提交，[战役记录](Military/Campaigns/CampaignPlan.cs)只按已执行的命令更新，部分执行时取消依赖整批出发的会合。[MilitaryChanges](Military/MilitaryChanges.cs) 在工作开始和命令被接受后比较快照。各模块自行决定清除哪些数据。被拒绝的候选不会清空缓存，也不会占用实际兵将。

[军团查询](Military/CorpsForces.cs)负责人员、能力和辖区。[导航](Military/Navigation/MilitaryNavigation.cs)复用出发位置、路线和到达时间。[行军风险](Military/Navigation/MarchRiskEvaluator.cs)根据当前驻军、火力和牵制估计损失。[缓存测试](../../../tests/San9.Application.Tests/AI/Military/MilitaryNavigationTests.cs)覆盖连续工作、钱粮、占位、归属及外交变化。

[战略准备](Strategy/StrategyPlanner.cs)提供目标偏好，工作资格由授权和日历决定。[进攻策略](Military/OffensiveStrategy.cs)按当前决策者、外交和目标归属计算兵力要求。常规战役、履约、牵制和在途复核共用这一计算，按任务分别检查优势、最低成行兵力或投入需求。

[履约规划](Military/Offense/AttackRequestPlanner.cs)复查本势力在途队的首次攻击时间及预计存续时间，仅在缺少可信先遣队时提出直攻方案。[战役比较](Military/Campaigns/CampaignPlanner.cs)负责决定是否采纳。实际下令仍经过同一个提交入口。常规进攻与履约分别计算工作额度，合并执行的耗时与寻路只计在主工作。[本旬已用来源](Planning/RequestAllocation.cs)随控制游标跨军团传递，下旬从实际部队重算。回归见[兵力与行动分配](../../../tests/San9.Application.Tests/AI/Military/MilitaryPlanner.AllocationTests.cs)。

[单军团战役](../../../specs/ai/campaigns.md)比较目标、分兵并预留后备。战术编队按可用兵将和经费选人、选阵、核实路线。战役调度根据实际编制和行程复核费用、会合、沿途风险与兵力缺口。初勘和定阵后共用同一套守军与到援预测。

| 决策 | 实现入口 | 共用的信息 |
| --- | --- | --- |
| 每旬延续、改向或放弃 | [跨旬状态](AiState.Campaigns.cs)、[战役比较](Military/Campaigns/CampaignPlanner.cs) | 主命令、实际驻兵、到任人员和士气进度 |
| 哪条战线可抽兵 | [局势](Military/Intelligence/BattlefieldAssessment.cs)、[防守分工](Military/Defense/DefenseAssignments.cs)、[战线](Military/Campaigns/FrontPlanner.cs) | 来袭压力、失守时间、可用援军及替代来源 |
| 是否进攻、投入多少 | [守军与到援预测](Military/Offense/AssaultEstimate.cs)、[兵力门槛与缺口](Military/Offense/AssaultPlan.cs)、[分兵与牵制](Military/Offense/AssaultPlanner.cs) | 到达窗口、已投入兵力、第三方围攻和占后守备 |
| 哪些队伍能按时出发 | [按分配编队](Military/Offense/WavePlanner.cs)、[出征调度](Military/Campaigns/CampaignScheduler.cs) | 实际编制、预留兵将、费用和会合时限 |
| 编队和选将 | [编队](Military/Deployment/FormationPlanner.cs)、[分工选阵](Military/Deployment/FormationSelection.cs)、[攻防评价](Military/Deployment/FormationEvaluation.cs)、[副将](Military/Deployment/TeamSelection.cs)、[兵法](Military/Deployment/TacticSelection.cs)、[阵位与装备](Military/Deployment/CombatLoadout.cs) | 主将、阵形、装备和费用 |
| 集结与后方支援 | [筹备](Military/Campaigns/MusterPlanner.cs)、[输送](Military/TransportPlanner.cs)、[优先级](Planning/MilitaryPriorities.cs) | 留守、补兵、调将和训练缺口 |
| 履约 | [进攻请求](Military/Offense/AttackRequestPlanner.cs) | 请求状态、出兵资格和沿途威胁 |
| 出发与途中风险 | [进军路线](Military/Navigation/MarchApproach.cs)、[暴露时间](Military/MarchExposure.cs)、[在途复核](Military/Campaigns/CampaignRouteReview.cs) | 建筑火力、同时经过的部队、牵制和剩余路线 |
| 防守和撤离 | [围攻预测](Military/Intelligence/SiegeAssessment.cs)、[出援](Military/Defense/DefensePlanner.cs)、[实际行军编制](Military/Deployment/Sortie.cs)、[撤离](Military/Defense/EvacuationPlanner.cs) | 预计失守时间、援军到达时间及接收能力 |
| 远征与长期供养 | [军团投影](Domestic/DomesticProjection.cs)、[预算](Planning/CampaignBudget.cs) | Core 的 `EconomicAccount` 与 `FoodSupplyForecast` |

- **命令与预留**　进攻、输送、履约和调将共用[兵将预留](Planning/CampaignCommitments.cs)。普通进攻和履约共用[来源筛选](Military/Offense/AttackSources.cs)，按实际提交结果记账。具体分配见[履约规则](../../../specs/ai/behavior.md#b19)和[战役守备](../../../specs/ai/campaigns.md#兵力和防御重点)。
- **命令与预测**　`UnitState.Order` 保存主命令，`ProjectedOrder` 只投影途中障碍目标。Core 的 `HasEnteredDailyCycle` 与下令、等待、实际位移分别记录。读取敌军命令与装备的范围见[工作权限 B28](../../../specs/ai/behavior.md#b28)。
- **路线与缓存**　Core 的 `MilitaryRouteQueryContext` 复用快照中的导航索引和出发占位。军事估时用 `Estimate`，逐日轨迹查询用 `Plan`。区分当日到达、不可达和未完成。固定据点间的地形通路按场景复用，临时建筑只在本次操作内共享。军团归属、据点、部队或外交变化时复核路线，单独变更资金或武将行动标记时可复用。每次提交仍需读取当前账户。

## 持久化与诊断

会话的 `Ai` 保存运行状态，内容包和命令日志的 `AiPolicy` 提供规则配置。两者在各自 JSON 中沿用 `originalAi`。Headless 的 `AiXuns` 和 `AiWorkCosts` 分别输出为 `originalAiXuns` 和 `originalAiWorkCosts`。战役只保存跨旬所需的进度、先头部队编号、待发安排和必要的后备兵将。战区候选、军情和预算只在当前操作中使用。

当前规则及存档／日志格式版本以[SessionProtocol](../SessionProtocol.cs)为准；策略实际参数和必要状态随会话保存。内容契约与转换范围见[内容管线](../../../docs/client-content.md)，不因历史版本记录要求重转未变产物。

`LastAiWork` 记录最近一次获准会话操作的[工作报告](AiWorkReport.cs)。先看 `Outcome` 判断命令结果，再看 `End` 查明工作如何结束。比如 `Accepted + Completed` 表示有命令获准且工作正常结束。部队是否到达、攻城是否成功要查后续事件。

| Outcome | 含义 |
| --- | --- |
| `Skipped` | 配置关闭、权限不足或未到执行日 |
| `NoAttempt` | 未消耗尝试次数，可能已检查过候选 |
| `EmptyPlan` | 消耗了尝试次数，均未形成可提交的命令 |
| `Rejected` | 提交的命令全部被拒 |
| `PartiallyAccepted` | 提交的命令中既有获准也有被拒 |
| `Accepted` | 提交了至少一条命令且全部获准 |

`End = Completed` 只表示正常结束。`NoCandidates` 仅用于已确认初始候选为空的情况。六项工作检查完允许的对手仍无合格者时，无原偏好记 `NoOpponent`，原偏好不合格记 `IneligibleOpponent`。有目标但缺少可用执行者记 `NoActors`。空计划单独计数，不影响已提交命令的获准分类。`SubmittedTraining`、`SubmittedSearch` 是 `Submitted` 按行动拆出的明细，`Work` 仍表示下令来源。

Headless 的 `--strategy autonomous` 运行同一生产入口，报告策略版本、每旬和各工作成本、[命令结果与停止原因统计](../../../docs/headless.md#ai-工作报告)、外层路线查询、底层搜索和展开节点数。诊断不进入权威状态。

复查单个势力的攻城决策时，从旬初存档恢复会话，给同步操作传入 [AttackDiagnostics](../Diagnostics/AttackDiagnostics.cs)。每次新建可单独查看该次结果，复用时按执行顺序追加。默认关闭，不额外寻路、预测或抽取随机数，不写入存档或命令日志。

```csharp
var trace = new AttackDiagnostics(forceId);
var result = session.Apply(session.Request(new PrepareAdvanceOperation()), trace);
```

- `Requests` 记录待发复核后的约定、期限、各队首次攻击和可支撑到的最后一天。日期相对当前快照从 0 起算，到期日不计。无法参战、路线受阻、来不及、接战前溃败分别记录。预计能兑现时仍需等待 Core 事件。
- `Candidates` 记录进入常规进攻评估的目标和履约逐一检查的来源。`Forecast` 是初选时的估算，编队后行程可能变化。未到达的步骤留空。`Proposed` 仍需经过战役选择与调度。
- `Submissions` 记录实际提交的攻据点出征命令。先确认会话操作成功，再按 `Accepted` 核实出兵。用 `Work` 区分常规进攻和履约，`FromPending` 标明此前战役已安排的待发队。示例见[孙权增援寿春](../../../docs/history/ai/strategy-cases.md#孙权增援寿春)。

验收进度见[现行 AI 规格](../../../specs/ai/README.md#状态)。历史验证见[阶段证据](../../../docs/history/stages/original-ai-phase-exits.md)和[实现排查记录](../../../docs/history/audits/ai-implementation-audit-20261017.md)。
