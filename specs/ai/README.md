# AI 开发入口

[现行规则](behavior.md) · [人物特判](character-rules.md) · [战役决策](campaigns.md) · [代码与测试](../../src/San9.Application/AI/README.md) · [验收](acceptance.md) · [反馈与指标](../plans/ai-evaluation.md) · [演进路线](../plans/ai-evolution.md#当前复查重点)

## 按问题查阅

| 要解决的问题 | 规则与边界 | 实现或回归 |
| --- | --- | --- |
| 如何拆分内部模式、协调兵将和履约 | [目标架构](../decisions/DEC-AI-0002-campaign-allocation.md)、[迁移顺序](../plans/ai-evolution.md#p4-迁移顺序) | [内政与寿春同档对照](../../research/notes/2026-12-26-ai-campaign-allocation.md) |
| 哪个军团执行，为什么跳过工作 | [调度](behavior.md#调度与战略)、[权限](behavior.md#b28)、[规划与提交](../behavior/BEH-AI-0001-planning-boundary.md) | [调度与职责](../../src/San9.Application/AI/README.md#调度与职责)、[诊断](acceptance.md#诊断与工程验证) |
| 经营、人事、计略和外交如何选人 | [人员与预算](behavior.md#人员轮转与预算)、[配对](behavior.md#预测与外交)、[自动外交](../behavior/BEH-DIPLOMACY-0003-automatic-diplomacy-planning.md) | [各模块与测试](../../src/San9.Application/AI/README.md#代码导览)、[人物验收](acceptance.md#人物与独立内容验收) |
| 为什么攻这里，能派多少人 | [战役取舍](campaigns.md#军团如何取舍)、[出兵条件](behavior.md#b20)、[履约](behavior.md#b19) | [进攻评估](../../src/San9.Application/AI/Military/Offense/AssaultPlanner.cs)、[战役回归](acceptance.md#战役与投入) |
| 为什么这样选将、选阵、配兵法 | [编队](campaigns.md#attack-size)、[陆水接敌](behavior.md#编队与接敌环境)、[兵法](behavior.md#martial-fit) | [选招](../../src/San9.Application/AI/Military/Deployment/TacticSelection.cs)、[配装](../../src/San9.Application/AI/Military/Deployment/CombatLoadout.cs)、[编队回归](acceptance.md#编队与接敌) |
| 何时会合、续攻或回撤 | [会合](campaigns.md#先攻哪里怎样配合)、[旬级止损](campaigns.md#siege-review)、[每日响应](behavior.md#b26) | [战役调度](../../src/San9.Application/AI/Military/Campaigns/CampaignScheduler.cs)、[撤围复核](../../src/San9.Application/AI/Military/Defense/SiegeReview.cs)、[协同回归](acceptance.md#支援与会合) |
| 应该坚守、出援还是转运 | [守城与撤离](behavior.md#siege-defense)、[后方分工](campaigns.md#钱粮和后方分工) | [军事模块](../../src/San9.Application/AI/README.md#军事决策)、[防守回归](acceptance.md#防守与输送) |

## 处理反馈

1. 从[会话诊断](../../src/San9.Application/AI/README.md#持久化与诊断)核对下令时可见的局面、候选和实际命令。截图中的现兵可能已经扣过战损。
2. 明确违反规则的情况按[验收条件](acceptance.md)修复。涉及取舍时，在[评估清单](../plans/ai-evaluation.md)找相似问题，按[同档对照](../plans/ai-evolution.md#同档决策对照)比较可行方案。
3. 复现条件、结果和反例放入[研究记录](../../research/README.md#目录与维护)。采用的规则和验收在本目录维护。原作事实见[原版研究](../../research/ai.md)，历史结果见[战例索引](../../docs/history/ai/strategy-cases.md#案例索引)。

## 规则 AI 设计原则

现阶段优先修正明确错误和可复现的明显不合理行为。允许电脑在信息有限时判断失误，保留君主性格和势力差异。一次败仗或一种更好的打法，都不足以说明需要新增规则。对投入多少、何时冒险有分歧时，先做[同档决策对照](../plans/ai-evolution.md#同档决策对照)。

缺少原存档时，受控对照可以验证机制，不能据此断定原局原因。

| 排查环节 | 处理原则 |
| --- | --- |
| 命令执行 | 按[公共命令边界](../behavior/BEH-AI-0001-planning-boundary.md#状态与不变量)核对资格、支付和结算，检查规划是否使用了提交后的实际兵将和预算。 |
| 局面估算 | 在[信息权限](behavior.md#b28)内共用兵力、行程、战损和钱粮估算，区分事实、预测和未知项。例如攻方应按守方出兵条件估算可派援军，不能假定对方一定会派兵。 |
| 候选筛选 | 无权限、违反公共规则或确定无法执行的行动直接排除。为节省计算而缩小范围时，说明依据，抽样放宽限制检查遗漏。对仅凭经验判断收益偏低的行动，降低优先级或推迟精算，保留与其他方案比较的机会。 |
| 策略取舍 | 兵力劣势、相性差距等因素优先用于比较方案。进攻、输送和撤离可共用[行军风险估算](../../src/San9.Application/AI/Military/Navigation/MarchRiskEvaluator.cs)。即使预计损失相同，任务紧迫程度、其他可选路线和君主性格也会影响是否值得冒险。 |

优先纠正或合并已有判断，避免为单局中的人物、地点或结果追加分支。收紧条件时验证合理的反例，例如减少无效增援时，保留少量援兵就能守住的机会。多个门槛叠加时，比较临界值两侧的实际命令。出现[出兵量跳变](../../docs/history/ai/strategy-cases.md#寻阳港首波出兵)时，先查编制、取整和可用兵力，再用战果判断是否值得调整。

## 状态

v360 已采用[按目标与资源规划](../decisions/DEC-AI-0002-campaign-allocation.md)的首批改动。明确委任决定允许做什么，各地需要决定在哪里做，战役按可用兵将和钱粮取舍。见[工作顺序](behavior.md#b01)、[履约规则](behavior.md#b19)和[短回放结果](../../research/notes/2026-12-26-ai-campaign-allocation.md#v360-实施复查)。

OAI-00～05 已完成生产接入和对应阶段验收。OAI-06 的原作动态对照、完整内容及十年全图验收尚未完成。[v355 两年基线](../../docs/history/ai/strategy-cases.md#v355-实战基线)和 [v298 十年回放](../../docs/history/ai/strategy-cases.md#改造后的十年回放)仅覆盖所列样本。阶段划分见[实施计划](../plans/ai-baseline.md#阶段顺序与交付出口)，早期验证见[性能记录](../../docs/history/ai/turn-performance.md#早期阶段验收)。
