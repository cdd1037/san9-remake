# AI 工程边界

## 代码导览

从 [AutomaticTurnRunner](AutomaticTurnRunner.cs) 进入 [AiTurnRunner](AiTurnRunner.cs)。调度器根据[工作权限](AiPermissions.cs)和[执行条件](AiWorkGate.cs)安排工作，记录[执行结果](AiWorkReport.cs)。[AutomaticResponseRunner](AutomaticResponseRunner.cs) 负责处理 Core 发出的待决事项。

| 目录 | 职责和入口 | 代表性测试 |
| --- | --- | --- |
| 根目录 | [会话状态](AiState.cs)、[跨旬战役复核](AiState.Campaigns.cs)、[规划随机](AiRandom.cs) | [旬内调度与恢复](../../../tests/San9.Application.Tests/AI/AiCycleTests.cs) |
| Planning | [单次操作共享的查询](Planning/TurnPlanningContext.cs)、[地理](Planning/StrategicGeography.cs)、[地形路线](Planning/TerrainRoutes.cs)、[固定据点通路](Planning/BaseRoutes.cs)、[军团预算](Planning/CampaignBudget.cs)、[跨旬兵将预留](Planning/CampaignCommitments.cs)和[军事优先级](Planning/MilitaryPriorities.cs) | [通路复用](../../../tests/San9.Application.Tests/AI/Planning/TerrainRoutesTests.cs) |
| Domestic | [军团投影](Domestic/DomesticProjection.cs)、[内政](Domestic/DomesticWork.cs)、[经济](Domestic/EconomyPlanner.cs)和[玩家自动内政](Domestic/PlayerDomesticAutomation.cs) | [内政](../../../tests/San9.Application.Tests/AI/Domestic/DomesticWorkTests.cs) |
| Personnel | [人员配额与组织](Personnel/Staffing.cs)、[人事](Personnel/PersonnelPlanner.cs) | [军团组织](../../../tests/San9.Application.Tests/AI/Personnel/PersonnelPlanner.OrganizationTests.cs) |
| Strategy | [战略目标](Strategy/StrategyPlanner.cs)、[计略外交](Strategy/StrategyActions.cs)、[战役状态定义](Strategy/Campaign.cs) | [战略选择](../../../tests/San9.Application.Tests/AI/Strategy/StrategyPlannerRegressionTests.cs) |
| Military | [军事工作调度](Military/MilitaryPlanner.cs)、[战线](Military/Campaigns/FrontPlanner.cs)、[战役比较](Military/Campaigns/CampaignPlanner.cs)、[在途复核](Military/Campaigns/CampaignRouteReview.cs) | [战役与存读档](../../../tests/San9.Application.Tests/AI/Military/MilitaryPlanner.CampaignTests.cs)、[沿途风险](../../../tests/San9.Application.Tests/AI/Military/MilitaryPlanner.CampaignRouteTests.cs) |

[MilitaryPlanner](Military/MilitaryPlanner.cs) 按工作创建各自的规划器，同一个军团在本次操作内复用查询。[MilitaryOrders](Military/MilitaryOrders.cs) 管理尝试额度、提交与反馈。整批预检后逐条提交，[战役记录](Military/Campaigns/CampaignPlan.cs)只按已执行的命令更新，部分执行时取消依赖整批出发的会合。[MilitaryChanges](Military/MilitaryChanges.cs) 在工作开始和命令被接受后比较快照。各模块自行决定清除哪些数据。被拒绝的候选不会清空缓存，也不会占用实际兵将。

[军团查询](Military/CorpsForces.cs)负责人员、能力和辖区。[导航](Military/Navigation/MilitaryNavigation.cs)复用出发位置、路线和到达时间。[行军风险](Military/Navigation/MarchRiskEvaluator.cs)根据当前驻军、火力和牵制估计损失。[缓存测试](../../../tests/San9.Application.Tests/AI/Military/MilitaryNavigationTests.cs)覆盖连续工作、钱粮、占位、归属及外交变化。

## 调度与职责

OAI-01～05已接入原版调度、经营、人事组织、军事、计略外交及公共响应。普通电脑、玩家委任和异民族分别按工作权限运行；0～5／61／63、12～17／22～24／55／56、57／58／51／9／59及25～36均有生产执行者，生产没有旧策略回退或切换开关。

- `AutomaticTurnRunner`校验身份／稳定边界后调用`AiTurnRunner`，后者按直属军团准备策略、有序选择工作、处理公共提交反馈，再结束控制。
- `GameSession` 继续负责任务事务、记录、命令水位、玩家暂停及连续或分步推进。`AiState` 从 v298 起按军团保存战役与筹备进度，随归属、外交和委任变动复核。跨旬会合保存先头部队编号、待发安排和必要的后备兵将。战区候选、军情和预算只在当前操作中使用。
- `AutomaticResponseRunner`继续处理Core产生的电脑待决，并经公共命令提交；玩家仍等待输入。选择沿研究采用规则：求官相性概率、合格联盟参加、公共国号偏好、被俘君主处置及继任；外交报价与接受调用Core，玩家专属探索／修习不生成电脑答案。
- `AiPlanning`保留独立确定性分析随机和脚本预算。`DomesticObservation`、`DomesticPlanner`、`DomesticCommandSelection`仍有玩家脚本／Headless消费者，不由自动结束控制调用；训练选人辅助已收归该脚本。
- `DomesticWork`与`EconomyPlanner`分别实现0～5和61／63；`DomesticProjection`提供直属账户、到下一季度／七月的原版保留需求、当前能力与获准拓扑。`StrategyPlanner`计算模式、目标、分组及独立排名快照，不读取外国账户、任务载荷或单位命令。
- 内政观察由当前军团持有，同一不可变快照复用完整结果；己方能力投影依赖公共能力缓存和人员归属集合，外方能力不进入观察。官职分配仅计算薪俸，63内层仅刷新单个据点状态。人事据点／人物／任务索引分别失效；登用直接使用公共行程预测返回的同次阈值。
- `Staffing`持有批前配额及组织命令规划；成功变更辖区后重算受影响范围，队尾追加新军团并移除注销引用。`PersonnelPlanner`处理人事候选、稳定排序、规划随机和公共提交；23先按未发现人物所在地点筛合法目标，再按来源行程及政治筛人物，用公共探索结果预测配对；无军师不额外停用。
- 55处置触发玩家继任时，`AiContinuation`在不可保存边界保留不可变游标及剩余候选；回答后继续原工作和后项。全局／军团准备、已消费随机及已提交命令不重复执行，事务失败不发布游标。
- `AiState`由会话事务持有并保存；实际参数来自Content，Importer只转换源人物偏好及初始错峰标识。工作尝试与自然候选有限，没有旧搜索预算截断；`LastAiWork`区分资格、日历、无候选、准备／概率失败、空计划、公共拒绝和实际提交，成本诊断不进权威状态。
- Core持有公共资格、成本、效果、任务和每日部队响应；AI不得直接写世界。整编仍由公共入口拒绝。

## 军事决策

同一军团的军事工作共享 `MilitaryPlanner`。[单军团战役规则](../../../specs/original-ai/campaigns.md)按决策顺序说明行为。排查时从以下入口开始。

| 决策 | 实现入口 | 共用的信息 |
| --- | --- | --- |
| 每旬延续、改向或放弃 | [跨旬状态](AiState.Campaigns.cs)、[战役比较](Military/Campaigns/CampaignPlanner.cs) | 主命令、实际驻兵、到任人员和士气进度 |
| 哪条战线可抽兵 | [局势](Military/Intelligence/BattlefieldAssessment.cs)、[防守分工](Military/Defense/DefenseAssignments.cs)、[战线](Military/Campaigns/FrontPlanner.cs) | 来袭压力、失守时间、可用援军及替代来源 |
| 目标排序、同一批次下令 | [进攻判断](Military/Offense/AssaultEstimate.cs)、[进攻方案](Military/Offense/AssaultPlanner.cs)、[初勘和定阵后的兵力估算](Military/Offense/AssaultPlan.cs)、[编队](Military/Offense/WavePlanner.cs)、[出征调度](Military/Campaigns/CampaignScheduler.cs) | 到达窗口、占后守备和已接受的命令 |
| 编队和选将 | [编队](Military/Deployment/FormationPlanner.cs)、[分工选阵](Military/Deployment/FormationSelection.cs)、[攻防评价](Military/Deployment/FormationEvaluation.cs)、[副将](Military/Deployment/TeamSelection.cs)、[兵法](Military/Deployment/TacticSelection.cs)、[阵位与装备](Military/Deployment/CombatLoadout.cs) | 主将、阵形、装备和费用 |
| 集结与后方支援 | [筹备](Military/Campaigns/MusterPlanner.cs)、[输送](Military/TransportPlanner.cs)、[优先级](Planning/MilitaryPriorities.cs) | 留守、补兵、调将和训练缺口 |
| 履约 | [进攻请求](Military/Offense/AttackRequestPlanner.cs) | 请求状态、出兵资格和沿途威胁 |
| 出发与途中风险 | [进军路线](Military/Navigation/MarchApproach.cs)、[暴露时间](Military/MarchExposure.cs)、[在途复核](Military/Campaigns/CampaignRouteReview.cs) | 建筑火力、同时经过的部队、牵制和剩余路线 |
| 防守和撤离 | [围攻预测](Military/Intelligence/SiegeAssessment.cs)、[出援](Military/Defense/DefensePlanner.cs)、[实际行军编制](Military/Deployment/Sortie.cs)、[撤离](Military/Defense/EvacuationPlanner.cs) | 预计失守时间、援军到达时间及接收能力 |
| 远征与长期供养 | [军团投影](Domestic/DomesticProjection.cs)、[预算](Planning/CampaignBudget.cs) | Core 的 `EconomicAccount` 与 `FoodSupplyForecast` |

- 固定据点间的纯地形通路保存在场景级缓存，临时建筑只在本次操作内共享。考虑出发占位、行军途中威胁和建筑归属时仍要读取当前局面。
- 军事配置由Content的语义阵形角色、人物、设施和地形引用表达，Importer映射原版身份。预测不会改写外国部队命令。来源、配额、人物、留兵、费用和路线在实际提交前重核；公共导航区分0日到达、不可达和未完成，诊断累计实际路径查询。
- 进攻扣除驻兵、来袭压力、其他战线需求和机动预备队。输送另计前线建筑保留量，普通任务不能调走已经留给受威胁据点的兵。履约、输送、计略救援和人事按同一份会合安排保留待发和后备兵将。59预留至多两个不同来源，按实际提交兵量判断需求，拒绝不提前消耗需求。提交结果直接驱动记账；部队目标与建筑救援目标分别持有消费集合。
- 军事工作按不可变世界快照惰性建立人物、据点、目标兵量、能力和地理投影；Core的`MilitaryRouteQueryContext`复用同一快照的导航索引及出发占位，Application复用来源出发位置和路线结果，命中后不再复制预测单位。军事ETA使用`Estimate`进行一次粗格求路并换算地形时间，`Plan`保留给需要逐日轨迹的公共查询；部署先做当前位置的关联地域筛选。据点变化使地理／建筑索引失效，人物／任务变化使可用人员索引失效，部队变化使目标兵量失效；路线及出发占位依赖军团归属、据点、部队与外交（势力、关系、联盟及请求），不因单独的金钱或行动标记变化全部重建。各次提交仍读取当前军团账户；不缓存随机选择或修改并列顺序。

- `StrategyActions`实现25～36，按目标外层、工作专属预排序、军师映射与真实阈值配对。赠与共用一份正式载荷；请求按距离顺序复验实际使者；无军师使用公共公式，不把预测分数钳制到100。工作元数据包括几何时间上限，设施外交优先量由Content引用、Importer映射。
- 救援保留量按已出发、指向来源的活动攻击队及公共路线计算。军事、救援及25／26读取实际有效命令，部署58读取目标成员装备兵法；这些决策不受玩家命令／兵法显示开关影响，具体范围按B28和对应研究定义。军事`ProjectedOrder`另投影途中障碍目标，不修改Core主命令；主命令直接读取`UnitState.Order`。

## 持久化与诊断

会话的 `Ai` 保存运行状态，内容包和命令日志的 `AiPolicy` 提供规则配置。两者在各自 JSON 中沿用 `originalAi`。Headless 的 `AiXuns` 和 `AiWorkCosts` 分别输出为 `originalAiXuns` 和 `originalAiWorkCosts`。

当前规则及存档／日志格式版本以[SessionProtocol](../SessionProtocol.cs)为准；策略实际参数和必要状态随会话保存。内容契约与转换范围见[内容管线](../../../docs/client-content.md)，不因历史版本记录要求重转未变产物。

`HasEnteredDailyCycle`由Core持有，与旬内下令、等待和实际位移分别表达；AI消费者按各工作读取历史资格。`MilitaryNavigation`集中维护私有目标投影与路线分析，区分建筑占地和地域；候选、人数、兵量、军团范围及阻断门保留在各工作中。具体规则与采用差异统一见[行为规格](../../../specs/original-ai/behavior.md#b19)。

Headless的`--strategy autonomous`运行同一生产入口，报告策略版本及每旬／各工作成本、外层路线查询、底层搜索和展开节点数。全部工作均有元数据与执行者，无`LaterStage`占位或被俘君主低预算替代响应；玩家脚本预算仍有独立消费者。历史阶段验证见[阶段证据](../../../docs/history/stages/original-ai-phase-exits.md)，当前回归不能替代原作动态或长期验收。

后续按[原版AI实施计划](../../../specs/original-ai/implementation-plan.md)完成OAI-06原作动态对照及十年全图验收。后续规划方法见[AI 演进路线](../../../specs/plans/ai-evolution.md)。

历史逐模块排查范围、v137收口与实际组合验证维护于[实现排查记录](../../../docs/history/audits/ai-implementation-audit-20261017.md)。该历史排查已完成；现有测试及36旬对局不代表OAI-06原作全分支动态或十年基线完成。
