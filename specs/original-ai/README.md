# 现行 AI 规格与验收

## 状态

[原版 AI 研究](../../research/ai.md)记录原作机制、证据和未决问题。现行版在此基础上保留调度规则和人物特色，并采用[单军团战役](campaigns.md)等重制设计。复盘电脑为什么这样下令时，从[行为规格](behavior.md)和[实现入口](../../src/San9.Application/AI/README.md)查起。

[AI 演进路线](../plans/ai-evolution.md)说明后续如何用规则 AI 建立对照、尝试局部搜索和离线优化。当前具体工作见[军事 AI 待办](../plans/military-ai-v298.md#后续待做)。

OAI-00～05 已完成生产接入和对应阶段验收。OAI-06 的原作动态对照、完整内容及十年全图验收尚未完成。[现行版十年回放](strategy-cases.md#改造后的十年回放)仅覆盖所列样本。阶段划分见[实施计划](implementation-plan.md#阶段顺序与交付出口)，早期验证见[性能记录](../../docs/ai-performance-records.md#早期阶段验收)。

| 文件 | 职责 |
| --- | --- |
| [行为规格](behavior.md) | B01～B30、B32及[B33军事决策](behavior.md#b33)的采用规则、状态与权限边界 |
| [单军团战役决策](campaigns.md) | 军团内统筹战线、目标、出发地、协同路线、集结和跨旬进度 |
| [扩展取舍](design-boundaries.md) | 已拒绝／暂缓的策略方向及理由，不属于当前待办 |
| [策略重构案例](strategy-cases.md) | 玩家观察、受控对照、假设场景及已修复问题的查阅入口 |
| [AI 待观察项](../../research/topics/ai/watchlist.md) | 仍需实战验证的玩家反馈与复核事项 |
| [单军团战略 AI 改进记录](../plans/military-ai-v298.md) | 代码分工、四项调整、[十年回放](strategy-cases.md#改造后的十年回放)与[后续待做](../plans/military-ai-v298.md#后续待做) |
| [军事 AI v281 改动与后续评估](../plans/military-ai-v281.md) | 当时的实现与验证摘要、编队取舍及候选改进 |
| [人物特判](character-rules.md) | C01～C09：人物／家族偏好、公共规则职责及独立内容表达 |
| [实施计划](implementation-plan.md) | OAI阶段、依赖、替换范围与交付出口 |
| [验收标准](acceptance.md) | 规则符合、实际执行、协议、性能及长期运行 |

原作事实需有研究证据。现行版的独立设计要说明玩法意图、与原作的差异和验收方法。未来设想在采用前只记入计划。
