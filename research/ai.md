# 原版 AI 研究索引

原作事实按主题维护；[采用规格](../specs/ai/README.md)决定产品行为，[实施计划](../specs/plans/ai-baseline.md)维护基线交付状态。旧 RE 保留取证身份及标注账本。

[全面逆向复核专项](notes/2026-12-17-reverse-engineering-review.md)按工作码和跨系统调用链列出已核分支、证据与复查条件。标注与验证见[集中回读](findings/RE-SAN9PK-0155.md#review-readback)。

采用实现的策略缺陷另见[2026-10-29复核](notes/2026-10-29-current-ai-defect-audit.md)：区分五项修复前观察及既有原作归因。独立修复已提交，进攻范围扩展和批次预编现已撤回，当前边界见[取舍决定](../docs/history/ai/design-boundaries.md#attack-planning-decision-20261031)。专题原作机制及修复前实验不因此改写为新行为。

## 复核与共用证据

[AI 评估清单](../specs/plans/ai-evaluation.md)汇总需要通过实战回放核对的行为。

- [自动工作的全局遍历、筛选与命令归属](findings/RE-SAN9PK-0203.md) · [标注与回读](findings/RE-SAN9PK-0203.md#ghidra)
- [人事命令的每日行程、旬界结算与返程](findings/RE-SAN9PK-0204.md)
- [虚表槽、容器类型与军团轮转表](findings/RE-SAN9PK-0205.md)

## 主题正文

- [控制与调度、工作批次、资格与失败消费、战略状态与资源配额](topics/ai/control.md)
- [公共决策输入](topics/ai/inputs.md)
- [经营与交易、人事与军团组织](topics/ai/domestic-personnel.md)
- [军事决策](topics/ai/military.md)
- [八类计略、四类自动外交](topics/ai/missions-diplomacy.md)
- [部队公共响应、待决事件的电脑选择](topics/ai/unit-responses.md)
- [异常、采用行为与研究边界](topics/ai/boundaries.md)
- [取证附录：实验、入口与账本](topics/ai/evidence.md)

- [自动工作历史审计](topics/ai/audits/README.md)：同批证据按主题合并，产品修复与研究事实分开。
