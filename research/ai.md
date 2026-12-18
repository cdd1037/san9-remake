# 原版AI研究索引

原作事实按主题维护；[采用规格](../specs/original-ai/README.md)决定产品行为，[实施计划](../specs/original-ai/implementation-plan.md)维护交付状态。

[全面逆向复核专项](notes/2026-12-17-reverse-engineering-review.md)按工作码和跨系统调用链列出已核分支、证据与复查条件。标注与验证见[集中回读](findings/RE-SAN9PK-0155.md#review-readback)。

采用实现的策略缺陷另见[2026-10-29复核](notes/2026-10-29-current-ai-defect-audit.md)：区分五项修复前观察及既有原作归因；用户曾授权连同白马港两项试验修复；独立修复已提交，进攻范围扩展和批次预编现已撤回，当前边界见[取舍决定](../specs/original-ai/design-boundaries.md#attack-planning-decision-20261031)。专题原作机制及修复前实验不因此改写为新行为。

## 复核与共用证据

[暂缓观察项](notes/2026-12-17-ai-rule-recommendations.md#watch)单列。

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

## 历史取证定位

历史IDA标注仍可用既有锚点定位；仓库正文直接链接主题页。

<details>
<summary>展开历史锚点与主题页对应表</summary>

<a id="lifecycle"></a> [`lifecycle`](topics/ai/control.md#lifecycle)<br>
<a id="turn-roster-mutation"></a> [`turn-roster-mutation`](topics/ai/control.md#turn-roster-mutation)<br>
<a id="entry"></a> [`entry`](topics/ai/control.md#entry)<br>
<a id="work-catalog"></a> [`work-catalog`](topics/ai/control.md#work-catalog)<br>
<a id="控制与调度"></a> [`控制与调度`](topics/ai/control.md#控制与调度)<br>
<a id="当旬轮转列表的修改与恢复"></a> [`当旬轮转列表的修改与恢复`](topics/ai/control.md#当旬轮转列表的修改与恢复)<br>
<a id="工作目录与批前准备"></a> [`工作目录与批前准备`](topics/ai/control.md#工作目录与批前准备)<br>
<a id="schedule"></a> [`schedule`](topics/ai/control.md#schedule)<br>
<a id="re-0077-事实批次消费方式"></a> [`re-0077-事实批次消费方式`](topics/ai/control.md#re-0077-事实批次消费方式)<br>
<a id="re-0077-事实首批分支及码-58"></a> [`re-0077-事实首批分支及码-58`](topics/ai/control.md#re-0077-事实首批分支及码-58)<br>
<a id="re-0077-事实后续批次边界"></a> [`re-0077-事实后续批次边界`](topics/ai/control.md#re-0077-事实后续批次边界)<br>
<a id="re-0077-事实七张二级工作表的精确内容"></a> [`re-0077-事实七张二级工作表的精确内容`](topics/ai/control.md#re-0077-事实七张二级工作表的精确内容)<br>
<a id="re-0174-自动工作的开局等待"></a> [`re-0174-自动工作的开局等待`](topics/ai/control.md#re-0174-自动工作的开局等待)<br>
<a id="re-0174-有界自动工作的尝试预算"></a> [`re-0174-有界自动工作的尝试预算`](topics/ai/control.md#re-0174-有界自动工作的尝试预算)<br>
<a id="re-0124-委任军团的登用调动与外交权限"></a> [`re-0124-委任军团的登用调动与外交权限`](topics/ai/control.md#re-0124-委任军团的登用调动与外交权限)<br>
<a id="re-0174-部分军事目标候选"></a> [`re-0174-部分军事目标候选`](topics/ai/control.md#re-0174-部分军事目标候选)<br>
<a id="工作批次资格与失败消费"></a> [`工作批次资格与失败消费`](topics/ai/control.md#工作批次资格与失败消费)<br>
<a id="批次状态机"></a> [`批次状态机`](topics/ai/control.md#批次状态机)<br>
<a id="四种首批顺序"></a> [`四种首批顺序`](topics/ai/control.md#四种首批顺序)<br>
<a id="后续批次与结束条件"></a> [`后续批次与结束条件`](topics/ai/control.md#后续批次与结束条件)<br>
<a id="七张二级工作表"></a> [`七张二级工作表`](topics/ai/control.md#七张二级工作表)<br>
<a id="开局等待与日历周期"></a> [`开局等待与日历周期`](topics/ai/control.md#开局等待与日历周期)<br>
<a id="难度分组与尝试预算"></a> [`难度分组与尝试预算`](topics/ai/control.md#难度分组与尝试预算)<br>
<a id="主军团与子军团的工作权限"></a> [`主军团与子军团的工作权限`](topics/ai/control.md#主军团与子军团的工作权限)<br>
<a id="计划状态失败与续行"></a> [`计划状态失败与续行`](topics/ai/control.md#计划状态失败与续行)<br>
<a id="strategy"></a> [`strategy`](topics/ai/control.md#strategy)<br>
<a id="strategy-modes"></a> [`strategy-modes`](topics/ai/control.md#strategy-modes)<br>
<a id="strategy-groups"></a> [`strategy-groups`](topics/ai/control.md#strategy-groups)<br>
<a id="战略状态与资源配额"></a> [`战略状态与资源配额`](topics/ai/control.md#战略状态与资源配额)<br>
<a id="内部模式与外部方针"></a> [`内部模式与外部方针`](topics/ai/control.md#内部模式与外部方针)<br>
<a id="自主战略目标的选择"></a> [`自主战略目标的选择`](topics/ai/control.md#自主战略目标的选择)<br>
<a id="经营与军事准备指标"></a> [`经营与军事准备指标`](topics/ai/control.md#经营与军事准备指标)<br>
<a id="建筑人员配额与兵力保留"></a> [`建筑人员配额与兵力保留`](topics/ai/control.md#建筑人员配额与兵力保留)<br>
<a id="模式保留更新资格与存档输入"></a> [`模式保留更新资格与存档输入`](topics/ai/control.md#模式保留更新资格与存档输入)<br>
<a id="全局策略分组与外交排名"></a> [`全局策略分组与外交排名`](topics/ai/control.md#全局策略分组与外交排名)<br>
<a id="decision-inputs"></a> [`decision-inputs`](topics/ai/inputs.md#decision-inputs)<br>
<a id="shared-candidate-contracts"></a> [`shared-candidate-contracts`](topics/ai/inputs.md#shared-candidate-contracts)<br>
<a id="candidate-order-and-random"></a> [`candidate-order-and-random`](topics/ai/inputs.md#candidate-order-and-random)<br>
<a id="pair-score-contract"></a> [`pair-score-contract`](topics/ai/inputs.md#pair-score-contract)<br>
<a id="analysis-state-effects"></a> [`analysis-state-effects`](topics/ai/inputs.md#analysis-state-effects)<br>
<a id="navigation"></a> [`navigation`](topics/ai/inputs.md#navigation)<br>
<a id="re-0080-事实ai-确实求路预测但不逐日演算"></a> [`re-0080-事实ai-确实求路预测但不逐日演算`](topics/ai/inputs.md#re-0080-事实ai-确实求路预测但不逐日演算)<br>
<a id="re-0080-事实以时间窗口裁决并保存候选评分"></a> [`re-0080-事实以时间窗口裁决并保存候选评分`](topics/ai/inputs.md#re-0080-事实以时间窗口裁决并保存候选评分)<br>
<a id="re-0080-事实也有重复开销不能把原作当成性能最优实现"></a> [`re-0080-事实也有重复开销不能把原作当成性能最优实现`](topics/ai/inputs.md#re-0080-事实也有重复开销不能把原作当成性能最优实现)<br>
<a id="military-difficulty"></a> [`military-difficulty`](topics/ai/inputs.md#military-difficulty)<br>
<a id="re-0174-当旬新出兵的反应时机2026-09-30补证"></a> [`re-0174-当旬新出兵的反应时机2026-09-30补证`](topics/ai/inputs.md#re-0174-当旬新出兵的反应时机2026-09-30补证)<br>
<a id="re-0081-2026-09-13出征主将与离队重选核对"></a> [`re-0081-2026-09-13出征主将与离队重选核对`](topics/ai/inputs.md#re-0081-2026-09-13出征主将与离队重选核对)<br>
<a id="re-0090-人物字段顺序更正"></a> [`re-0090-人物字段顺序更正`](topics/ai/inputs.md#re-0090-人物字段顺序更正)<br>
<a id="公共决策输入"></a> [`公共决策输入`](topics/ai/inputs.md#公共决策输入)<br>
<a id="来源人物对象域与策略敌对资格"></a> [`来源人物对象域与策略敌对资格`](topics/ai/inputs.md#来源人物对象域与策略敌对资格)<br>
<a id="列表顺序重复引用与随机消费"></a> [`列表顺序重复引用与随机消费`](topics/ai/inputs.md#列表顺序重复引用与随机消费)<br>
<a id="配对可行分数与实际排序"></a> [`配对可行分数与实际排序`](topics/ai/inputs.md#配对可行分数与实际排序)<br>
<a id="预测上下文临时评分与缓存失效"></a> [`预测上下文临时评分与缓存失效`](topics/ai/inputs.md#预测上下文临时评分与缓存失效)<br>
<a id="路线与预计行军时间"></a> [`路线与预计行军时间`](topics/ai/inputs.md#路线与预计行军时间)<br>
<a id="求路与时间换算"></a> [`求路与时间换算`](topics/ai/inputs.md#求路与时间换算)<br>
<a id="时间消费者与局部评分复用"></a> [`时间消费者与局部评分复用`](topics/ai/inputs.md#时间消费者与局部评分复用)<br>
<a id="空路径零速率与调用上下文"></a> [`空路径零速率与调用上下文`](topics/ai/inputs.md#空路径零速率与调用上下文)<br>
<a id="重复求路与节点模板失效"></a> [`重复求路与节点模板失效`](topics/ai/inputs.md#重复求路与节点模板失效)<br>
<a id="难度对军事候选的影响"></a> [`难度对军事候选的影响`](topics/ai/inputs.md#难度对军事候选的影响)<br>
<a id="下令出征标志与电脑反应时机"></a> [`下令出征标志与电脑反应时机`](topics/ai/inputs.md#下令出征标志与电脑反应时机)<br>
<a id="主将选定与死亡读档重选"></a> [`主将选定与死亡读档重选`](topics/ai/inputs.md#主将选定与死亡读档重选)<br>
<a id="普通出征"></a> [`普通出征`](topics/ai/inputs.md#普通出征)<br>
<a id="主将死亡及读档重选"></a> [`主将死亡及读档重选`](topics/ai/inputs.md#主将死亡及读档重选)<br>
<a id="主将性格与人物字段口径"></a> [`主将性格与人物字段口径`](topics/ai/inputs.md#主将性格与人物字段口径)<br>
<a id="economy"></a> [`economy`](topics/ai/domestic-personnel.md#economy)<br>
<a id="domestic-origin-state"></a> [`domestic-origin-state`](topics/ai/domestic-personnel.md#domestic-origin-state)<br>
<a id="automatic-origin-state-audit"></a> [`automatic-origin-state-audit`](topics/ai/domestic-personnel.md#automatic-origin-state-audit)<br>
<a id="re-0095-玩家与-ai-生产者"></a> [`re-0095-玩家与-ai-生产者`](topics/ai/domestic-personnel.md#re-0095-玩家与-ai-生产者)<br>
<a id="patrol-stall-20261029"></a> [`patrol-stall-20261029`](topics/ai/domestic-personnel.md#patrol-stall-20261029)<br>
<a id="re-0096-玩家与-ai-生产者"></a> [`re-0096-玩家与-ai-生产者`](topics/ai/domestic-personnel.md#re-0096-玩家与-ai-生产者)<br>
<a id="food-trade"></a> [`food-trade`](topics/ai/domestic-personnel.md#food-trade)<br>
<a id="residual-work"></a> [`residual-work`](topics/ai/domestic-personnel.md#residual-work)<br>
<a id="经营与交易"></a> [`经营与交易`](topics/ai/domestic-personnel.md#经营与交易)<br>
<a id="自动经营来源状态复核2026-10-19"></a> [`自动经营来源状态复核2026-10-19`](topics/ai/domestic-personnel.md#自动经营来源状态复核2026-10-19)<br>
<a id="自动工作来源状态同类排查2026-10-19"></a> [`自动工作来源状态同类排查2026-10-19`](topics/ai/domestic-personnel.md#自动工作来源状态同类排查2026-10-19)<br>
<a id="03巡查商业开垦与修筑"></a> [`03巡查商业开垦与修筑`](topics/ai/domestic-personnel.md#03巡查商业开垦与修筑)<br>
<a id="2026-10-29一号存档的曹操巡察停滞"></a> [`2026-10-29一号存档的曹操巡察停滞`](topics/ai/domestic-personnel.md#2026-10-29一号存档的曹操巡察停滞)<br>
<a id="45征兵与训练"></a> [`45征兵与训练`](topics/ai/domestic-personnel.md#45征兵与训练)<br>
<a id="61粮食买卖与资源保留"></a> [`61粮食买卖与资源保留`](topics/ai/domestic-personnel.md#61粮食买卖与资源保留)<br>
<a id="63剩余人员搜索与训练"></a> [`63剩余人员搜索与训练`](topics/ai/domestic-personnel.md#63剩余人员搜索与训练)<br>
<a id="personnel"></a> [`personnel`](topics/ai/domestic-personnel.md#personnel)<br>
<a id="re-0123-自动军团规划人物与资源"></a> [`re-0123-自动军团规划人物与资源`](topics/ai/domestic-personnel.md#re-0123-自动军团规划人物与资源)<br>
<a id="personnel-movement"></a> [`personnel-movement`](topics/ai/domestic-personnel.md#personnel-movement)<br>
<a id="re-0110-交互与自动生产"></a> [`re-0110-交互与自动生产`](topics/ai/domestic-personnel.md#re-0110-交互与自动生产)<br>
<a id="re-0111-交互自动候选与共同命令"></a> [`re-0111-交互自动候选与共同命令`](topics/ai/domestic-personnel.md#re-0111-交互自动候选与共同命令)<br>
<a id="re-0126-事实工作码-56"></a> [`re-0126-事实工作码-56`](topics/ai/domestic-personnel.md#re-0126-事实工作码-56)<br>
<a id="prisoner-disposition"></a> [`prisoner-disposition`](topics/ai/domestic-personnel.md#prisoner-disposition)<br>
<a id="人事与军团组织"></a> [`人事与军团组织`](topics/ai/domestic-personnel.md#人事与军团组织)<br>
<a id="12军团新设解散与资源划分"></a> [`12军团新设解散与资源划分`](topics/ai/domestic-personnel.md#12军团新设解散与资源划分)<br>
<a id="1317任命官职与宝物"></a> [`1317任命官职与宝物`](topics/ai/domestic-personnel.md#1317任命官职与宝物)<br>
<a id="22人员余缺调动配对与候选消费"></a> [`22人员余缺调动配对与候选消费`](topics/ai/domestic-personnel.md#22人员余缺调动配对与候选消费)<br>
<a id="23探索目标与执行者"></a> [`23探索目标与执行者`](topics/ai/domestic-personnel.md#23探索目标与执行者)<br>
<a id="24俘虏与在野登用"></a> [`24俘虏与在野登用`](topics/ai/domestic-personnel.md#24俘虏与在野登用)<br>
<a id="56战略对手的在职人物登用"></a> [`56战略对手的在职人物登用`](topics/ai/domestic-personnel.md#56战略对手的在职人物登用)<br>
<a id="55俘虏留置处斩与流放"></a> [`55俘虏留置处斩与流放`](topics/ai/domestic-personnel.md#55俘虏留置处斩与流放)<br>
<a id="military"></a> [`military`](topics/ai/military.md#military)<br>
<a id="order-visibility"></a> [`order-visibility`](topics/ai/military.md#order-visibility)<br>
<a id="military-plan-state"></a> [`military-plan-state`](topics/ai/military.md#military-plan-state)<br>
<a id="attack"></a> [`attack`](topics/ai/military.md#attack)<br>
<a id="re-0082-事实城市候选攻击目标与计划保留"></a> [`re-0082-事实城市候选攻击目标与计划保留`](topics/ai/military.md#re-0082-事实城市候选攻击目标与计划保留)<br>
<a id="re-0082-事实来源兵力与选人"></a> [`re-0082-事实来源兵力与选人`](topics/ai/military.md#re-0082-事实来源兵力与选人)<br>
<a id="gaotang-empty-garrison-audit"></a> [`gaotang-empty-garrison-audit`](topics/ai/military.md#gaotang-empty-garrison-audit)<br>
<a id="re-0082-事实三处概率门"></a> [`re-0082-事实三处概率门`](topics/ai/military.md#re-0082-事实三处概率门)<br>
<a id="re-0086-事实三个操作值的目标分类"></a> [`re-0086-事实三个操作值的目标分类`](topics/ai/military.md#re-0086-事实三个操作值的目标分类)<br>
<a id="re-0086-事实9-与-60-的最终行为相同"></a> [`re-0086-事实9-与-60-的最终行为相同`](topics/ai/military.md#re-0086-事实9-与-60-的最终行为相同)<br>
<a id="re-0082-事实共享命令写回边界"></a> [`re-0082-事实共享命令写回边界`](topics/ai/military.md#re-0082-事实共享命令写回边界)<br>
<a id="attack-equipment"></a> [`attack-equipment`](topics/ai/military.md#attack-equipment)<br>
<a id="siege-formation-selection"></a> [`siege-formation-selection`](topics/ai/military.md#siege-formation-selection)<br>
<a id="all-formation-implementation-audit"></a> [`all-formation-implementation-audit`](topics/ai/military.md#all-formation-implementation-audit)<br>
<a id="re-0126-事实工作码-59"></a> [`re-0126-事实工作码-59`](topics/ai/military.md#re-0126-事实工作码-59)<br>
<a id="automatic-construction"></a> [`automatic-construction`](topics/ai/military.md#automatic-construction)<br>
<a id="standalone-entry-audit"></a> [`standalone-entry-audit`](topics/ai/military.md#standalone-entry-audit)<br>
<a id="deployment"></a> [`deployment`](topics/ai/military.md#deployment)<br>
<a id="re-0080-事实准备阶段"></a> [`re-0080-事实准备阶段`](topics/ai/military.md#re-0080-事实准备阶段)<br>
<a id="re-0080-事实候选分组"></a> [`re-0080-事实候选分组`](topics/ai/military.md#re-0080-事实候选分组)<br>
<a id="re-0080-事实固定尝试顺序与输出类型"></a> [`re-0080-事实固定尝试顺序与输出类型`](topics/ai/military.md#re-0080-事实固定尝试顺序与输出类型)<br>
<a id="re-0080-事实组-01-的部队目标"></a> [`re-0080-事实组-01-的部队目标`](topics/ai/military.md#re-0080-事实组-01-的部队目标)<br>
<a id="re-0080-事实组-2-建筑目标"></a> [`re-0080-事实组-2-建筑目标`](topics/ai/military.md#re-0080-事实组-2-建筑目标)<br>
<a id="re-0076-事实ai-专用部署规划链"></a> [`re-0076-事实ai-专用部署规划链`](topics/ai/military.md#re-0076-事实ai-专用部署规划链)<br>
<a id="re-0079-事实人物候选和兵力"></a> [`re-0079-事实人物候选和兵力`](topics/ai/military.md#re-0079-事实人物候选和兵力)<br>
<a id="deployment-time-inputs"></a> [`deployment-time-inputs`](topics/ai/military.md#deployment-time-inputs)<br>
<a id="deployment-member-count-correction"></a> [`deployment-member-count-correction`](topics/ai/military.md#deployment-member-count-correction)<br>
<a id="deployment-target-command-scope"></a> [`deployment-target-command-scope`](topics/ai/military.md#deployment-target-command-scope)<br>
<a id="military-candidate-audit"></a> [`military-candidate-audit`](topics/ai/military.md#military-candidate-audit)<br>
<a id="military-lifecycle-closure"></a> [`military-lifecycle-closure`](topics/ai/military.md#military-lifecycle-closure)<br>
<a id="military-route-second-audit"></a> [`military-route-second-audit`](topics/ai/military.md#military-route-second-audit)<br>
<a id="military-projection-and-geometry"></a> [`military-projection-and-geometry`](topics/ai/military.md#military-projection-and-geometry)<br>
<a id="military-source-pressure-closure"></a> [`military-source-pressure-closure`](topics/ai/military.md#military-source-pressure-closure)<br>
<a id="baima-idle-20261029"></a> [`baima-idle-20261029`](topics/ai/military.md#baima-idle-20261029)<br>
<a id="re-0079-事实逐人兵法写回"></a> [`re-0079-事实逐人兵法写回`](topics/ai/military.md#re-0079-事实逐人兵法写回)<br>
<a id="re-0079-事实优先级与随机边界"></a> [`re-0079-事实优先级与随机边界`](topics/ai/military.md#re-0079-事实优先级与随机边界)<br>
<a id="re-0075-事实输入候选与写回"></a> [`re-0075-事实输入候选与写回`](topics/ai/military.md#re-0075-事实输入候选与写回)<br>
<a id="re-0075-事实规则模式的阵形选择"></a> [`re-0075-事实规则模式的阵形选择`](topics/ai/military.md#re-0075-事实规则模式的阵形选择)<br>
<a id="re-0075-事实非规则后备路径"></a> [`re-0075-事实非规则后备路径`](topics/ai/military.md#re-0075-事实非规则后备路径)<br>
<a id="re-0076-事实后备单人路径"></a> [`re-0076-事实后备单人路径`](topics/ai/military.md#re-0076-事实后备单人路径)<br>
<a id="deployment-fields"></a> [`deployment-fields`](topics/ai/military.md#deployment-fields)<br>
<a id="support"></a> [`support`](topics/ai/military.md#support)<br>
<a id="re-0126-事实工作码-51"></a> [`re-0126-事实工作码-51`](topics/ai/military.md#re-0126-事实工作码-51)<br>
<a id="barbarian-border-20261030"></a> [`barbarian-border-20261030`](topics/ai/military.md#barbarian-border-20261030)<br>
<a id="baima-full-transport-20261029"></a> [`baima-full-transport-20261029`](topics/ai/military.md#baima-full-transport-20261029)<br>
<a id="military-corps-affiliation-audit"></a> [`military-corps-affiliation-audit`](topics/ai/military.md#military-corps-affiliation-audit)<br>
<a id="xun-retreat"></a> [`xun-retreat`](topics/ai/military.md#xun-retreat)<br>
<a id="re-0085-事实撤退目标与兵力阈值"></a> [`re-0085-事实撤退目标与兵力阈值`](topics/ai/military.md#re-0085-事实撤退目标与兵力阈值)<br>
<a id="re-0085-事实三组部队候选与选择顺序"></a> [`re-0085-事实三组部队候选与选择顺序`](topics/ai/military.md#re-0085-事实三组部队候选与选择顺序)<br>
<a id="re-0085-事实类型-39-共享撤退命令"></a> [`re-0085-事实类型-39-共享撤退命令`](topics/ai/military.md#re-0085-事实类型-39-共享撤退命令)<br>
<a id="军事决策"></a> [`军事决策`](topics/ai/military.md#军事决策)<br>
<a id="军事命令输入与显示开关"></a> [`军事命令输入与显示开关`](topics/ai/military.md#军事命令输入与显示开关)<br>
<a id="计划保存与来源消费"></a> [`计划保存与来源消费`](topics/ai/military.md#计划保存与来源消费)<br>
<a id="9进攻计划与公共组队规则"></a> [`9进攻计划与公共组队规则`](topics/ai/military.md#9进攻计划与公共组队规则)<br>
<a id="城市优先级攻击目标与计划保留"></a> [`城市优先级攻击目标与计划保留`](topics/ai/military.md#城市优先级攻击目标与计划保留)<br>
<a id="来源分配人物与实际兵量"></a> [`来源分配人物与实际兵量`](topics/ai/military.md#来源分配人物与实际兵量)<br>
<a id="关系与概率门"></a> [`关系与概率门`](topics/ai/military.md#关系与概率门)<br>
<a id="计划操作91060的目标分类"></a> [`计划操作91060的目标分类`](topics/ai/military.md#计划操作91060的目标分类)<br>
<a id="操作960汇合与操作10建设"></a> [`操作960汇合与操作10建设`](topics/ai/military.md#操作960汇合与操作10建设)<br>
<a id="共享命令出口与写回"></a> [`共享命令出口与写回`](topics/ai/military.md#共享命令出口与写回)<br>
<a id="959阵形兵法与出征许可"></a> [`959阵形兵法与出征许可`](topics/ai/military.md#959阵形兵法与出征许可)<br>
<a id="路径障碍与耐久驱动的攻城阵形"></a> [`路径障碍与耐久驱动的攻城阵形`](topics/ai/military.md#路径障碍与耐久驱动的攻城阵形)<br>
<a id="通用选阵的其他分支"></a> [`通用选阵的其他分支`](topics/ai/military.md#通用选阵的其他分支)<br>
<a id="全部ai选阵入口与实现复核2026-10-25"></a> [`全部ai选阵入口与实现复核2026-10-25`](topics/ai/military.md#全部ai选阵入口与实现复核2026-10-25)<br>
<a id="自动部队的四项出征许可"></a> [`自动部队的四项出征许可`](topics/ai/military.md#自动部队的四项出征许可)<br>
<a id="逐人兵法选择"></a> [`逐人兵法选择`](topics/ai/military.md#逐人兵法选择)<br>
<a id="59攻击请求履约"></a> [`59攻击请求履约`](topics/ai/military.md#59攻击请求履约)<br>
<a id="建设规划与独立1060工厂"></a> [`建设规划与独立1060工厂`](topics/ai/military.md#建设规划与独立1060工厂)<br>
<a id="独立1060的原始字节入口复核"></a> [`独立1060的原始字节入口复核`](topics/ai/military.md#独立1060的原始字节入口复核)<br>
<a id="58三组目标驱动的部署"></a> [`58三组目标驱动的部署`](topics/ai/military.md#58三组目标驱动的部署)<br>
<a id="准备与敌方临时目标写入"></a> [`准备与敌方临时目标写入`](topics/ai/military.md#准备与敌方临时目标写入)<br>
<a id="三组候选定义"></a> [`三组候选定义`](topics/ai/military.md#三组候选定义)<br>
<a id="组间次序与输出"></a> [`组间次序与输出`](topics/ai/military.md#组间次序与输出)<br>
<a id="组01的部队目标选择"></a> [`组01的部队目标选择`](topics/ai/military.md#组01的部队目标选择)<br>
<a id="组2的建筑目标选择"></a> [`组2的建筑目标选择`](topics/ai/military.md#组2的建筑目标选择)<br>
<a id="ai专用部署与公共命令边界"></a> [`ai专用部署与公共命令边界`](topics/ai/military.md#ai专用部署与公共命令边界)<br>
<a id="人员兵量与出发等待"></a> [`人员兵量与出发等待`](topics/ai/military.md#人员兵量与出发等待)<br>
<a id="2026-10-17迎敌主计划人数边界复核"></a> [`2026-10-17迎敌主计划人数边界复核`](topics/ai/military.md#2026-10-17迎敌主计划人数边界复核)<br>
<a id="2026-10-17部署目标任务门复核"></a> [`2026-10-17部署目标任务门复核`](topics/ai/military.md#2026-10-17部署目标任务门复核)<br>
<a id="2026-10-17军事候选与任务口径扩大检查"></a> [`2026-10-17军事候选与任务口径扩大检查`](topics/ai/military.md#2026-10-17军事候选与任务口径扩大检查)<br>
<a id="每日执行历史履约关联与攻城识别复核2026-10-17"></a> [`每日执行历史履约关联与攻城识别复核2026-10-17`](topics/ai/military.md#每日执行历史履约关联与攻城识别复核2026-10-17)<br>
<a id="第二轮军事路线与军团范围检查2026-10-17"></a> [`第二轮军事路线与军团范围检查2026-10-17`](topics/ai/military.md#第二轮军事路线与军团范围检查2026-10-17)<br>
<a id="投影目标任务类型与实际占地2026-10-17"></a> [`投影目标任务类型与实际占地2026-10-17`](topics/ai/military.md#投影目标任务类型与实际占地2026-10-17)<br>
<a id="普通攻击来源与撤回接近压力收口2026-10-17"></a> [`普通攻击来源与撤回接近压力收口2026-10-17`](topics/ai/military.md#普通攻击来源与撤回接近压力收口2026-10-17)<br>
<a id="逐人兵法写回"></a> [`逐人兵法写回`](topics/ai/military.md#逐人兵法写回)<br>
<a id="兵法优先级与随机顺序"></a> [`兵法优先级与随机顺序`](topics/ai/military.md#兵法优先级与随机顺序)<br>
<a id="阵形输入与写回"></a> [`阵形输入与写回`](topics/ai/military.md#阵形输入与写回)<br>
<a id="陆上规则选阵"></a> [`陆上规则选阵`](topics/ai/military.md#陆上规则选阵)<br>
<a id="水路与后备选阵"></a> [`水路与后备选阵`](topics/ai/military.md#水路与后备选阵)<br>
<a id="组2后备单人部署"></a> [`组2后备单人部署`](topics/ai/military.md#组2后备单人部署)<br>
<a id="路线标志与人物字段口径"></a> [`路线标志与人物字段口径`](topics/ai/military.md#路线标志与人物字段口径)<br>
<a id="51输送与后备单人部署"></a> [`51输送与后备单人部署`](topics/ai/military.md#51输送与后备单人部署)<br>
<a id="2026-10-20跨军团进军输送与君主归属专项"></a> [`2026-10-20跨军团进军输送与君主归属专项`](topics/ai/military.md#2026-10-20跨军团进军输送与君主归属专项)<br>
<a id="57旬级主动撤回"></a> [`57旬级主动撤回`](topics/ai/military.md#57旬级主动撤回)<br>
<a id="回撤建筑与压力阈值"></a> [`回撤建筑与压力阈值`](topics/ai/military.md#回撤建筑与压力阈值)<br>
<a id="三组部队两套累计量与优先级"></a> [`三组部队两套累计量与优先级`](topics/ai/military.md#三组部队两套累计量与优先级)<br>
<a id="输入对象与压力集合"></a> [`输入对象与压力集合`](topics/ai/military.md#输入对象与压力集合)<br>
<a id="三组完整条件"></a> [`三组完整条件`](topics/ai/military.md#三组完整条件)<br>
<a id="两套累计量与实际优先级"></a> [`两套累计量与实际优先级`](topics/ai/military.md#两套累计量与实际优先级)<br>
<a id="类型39的共享回撤命令"></a> [`类型39的共享回撤命令`](topics/ai/military.md#类型39的共享回撤命令)<br>
<a id="strategy-actions"></a> [`strategy-actions`](topics/ai/missions-diplomacy.md#strategy-actions)<br>
<a id="re-0113-玩家与-ai-生产者"></a> [`re-0113-玩家与-ai-生产者`](topics/ai/missions-diplomacy.md#re-0113-玩家与-ai-生产者)<br>
<a id="re-0114-ai-生产者与候选选择"></a> [`re-0114-ai-生产者与候选选择`](topics/ai/missions-diplomacy.md#re-0114-ai-生产者与候选选择)<br>
<a id="re-0115-ai-生产者与共享命令"></a> [`re-0115-ai-生产者与共享命令`](topics/ai/missions-diplomacy.md#re-0115-ai-生产者与共享命令)<br>
<a id="akainan-target-order"></a> [`akainan-target-order`](topics/ai/missions-diplomacy.md#akainan-target-order)<br>
<a id="akainan-jp130-comparison"></a> [`akainan-jp130-comparison`](topics/ai/missions-diplomacy.md#akainan-jp130-comparison)<br>
<a id="八类计略"></a> [`八类计略`](topics/ai/missions-diplomacy.md#八类计略)<br>
<a id="2526伪报与扰乱"></a> [`2526伪报与扰乱`](topics/ai/missions-diplomacy.md#2526伪报与扰乱)<br>
<a id="2728激励与救援"></a> [`2728激励与救援`](topics/ai/missions-diplomacy.md#2728激励与救援)<br>
<a id="2932离间烧夷夺取与流言"></a> [`2932离间烧夷夺取与流言`](topics/ai/missions-diplomacy.md#2932离间烧夷夺取与流言)<br>
<a id="2026-10-24阿会喃系统与离间目标的编号偏向"></a> [`2026-10-24阿会喃系统与离间目标的编号偏向`](topics/ai/missions-diplomacy.md#2026-10-24阿会喃系统与离间目标的编号偏向)<br>
<a id="日版pk-1300对照过滤后随机重排目标"></a> [`日版pk-1300对照过滤后随机重排目标`](topics/ai/missions-diplomacy.md#日版pk-1300对照过滤后随机重排目标)<br>
<a id="diplomacy"></a> [`diplomacy`](topics/ai/missions-diplomacy.md#diplomacy)<br>
<a id="re-0117-玩家与自动生产者"></a> [`re-0117-玩家与自动生产者`](topics/ai/missions-diplomacy.md#re-0117-玩家与自动生产者)<br>
<a id="gift-candidate-audit"></a> [`gift-candidate-audit`](topics/ai/missions-diplomacy.md#gift-candidate-audit)<br>
<a id="gift-food-boundary-audit"></a> [`gift-food-boundary-audit`](topics/ai/missions-diplomacy.md#gift-food-boundary-audit)<br>
<a id="re-0120-攻击请求"></a> [`re-0120-攻击请求`](topics/ai/missions-diplomacy.md#re-0120-攻击请求)<br>
<a id="re-0120-俘虏返还"></a> [`re-0120-俘虏返还`](topics/ai/missions-diplomacy.md#re-0120-俘虏返还)<br>
<a id="re-0120-劝降"></a> [`re-0120-劝降`](topics/ai/missions-diplomacy.md#re-0120-劝降)<br>
<a id="diplomacy-candidate-audit"></a> [`diplomacy-candidate-audit`](topics/ai/missions-diplomacy.md#diplomacy-candidate-audit)<br>
<a id="attack-request-recheck"></a> [`attack-request-recheck`](topics/ai/missions-diplomacy.md#attack-request-recheck)<br>
<a id="四类自动外交"></a> [`四类自动外交`](topics/ai/missions-diplomacy.md#四类自动外交)<br>
<a id="33赠与"></a> [`33赠与`](topics/ai/missions-diplomacy.md#33赠与)<br>
<a id="2026-10-22赠与频率与金额定向复核"></a> [`2026-10-22赠与频率与金额定向复核`](topics/ai/missions-diplomacy.md#2026-10-22赠与频率与金额定向复核)<br>
<a id="2026-10-22自动赠粮上下限与单位复核"></a> [`2026-10-22自动赠粮上下限与单位复核`](topics/ai/missions-diplomacy.md#2026-10-22自动赠粮上下限与单位复核)<br>
<a id="34攻击请求"></a> [`34攻击请求`](topics/ai/missions-diplomacy.md#34攻击请求)<br>
<a id="35俘虏返还"></a> [`35俘虏返还`](topics/ai/missions-diplomacy.md#35俘虏返还)<br>
<a id="36劝降"></a> [`36劝降`](topics/ai/missions-diplomacy.md#36劝降)<br>
<a id="2026-10-22其余三类外交的候选与配对复核"></a> [`2026-10-22其余三类外交的候选与配对复核`](topics/ai/missions-diplomacy.md#2026-10-22其余三类外交的候选与配对复核)<br>
<a id="2026-10-22请求攻打判定再次核查与明确差异"></a> [`2026-10-22请求攻打判定再次核查与明确差异`](topics/ai/missions-diplomacy.md#2026-10-22请求攻打判定再次核查与明确差异)<br>
<a id="responses"></a> [`responses`](topics/ai/unit-responses.md#responses)<br>
<a id="re-0090-调查结论"></a> [`re-0090-调查结论`](topics/ai/unit-responses.md#re-0090-调查结论)<br>
<a id="re-0081-范围与记号"></a> [`re-0081-范围与记号`](topics/ai/unit-responses.md#re-0081-范围与记号)<br>
<a id="re-0081-事实敌接近响应"></a> [`re-0081-事实敌接近响应`](topics/ai/unit-responses.md#re-0081-事实敌接近响应)<br>
<a id="re-0119-2026-09-13-自动选敌与被攻击反击的区别"></a> [`re-0119-2026-09-13-自动选敌与被攻击反击的区别`](topics/ai/unit-responses.md#re-0119-2026-09-13-自动选敌与被攻击反击的区别)<br>
<a id="re-0081-事实自动撤退响应"></a> [`re-0081-事实自动撤退响应`](topics/ai/unit-responses.md#re-0081-事实自动撤退响应)<br>
<a id="re-0090-自动撤退没有概率或冷却"></a> [`re-0090-自动撤退没有概率或冷却`](topics/ai/unit-responses.md#re-0090-自动撤退没有概率或冷却)<br>
<a id="re-0090-返回事件的精确转换"></a> [`re-0090-返回事件的精确转换`](topics/ai/unit-responses.md#re-0090-返回事件的精确转换)<br>
<a id="re-0081-事实追击响应"></a> [`re-0081-事实追击响应`](topics/ai/unit-responses.md#re-0081-事实追击响应)<br>
<a id="re-0081-2026-09-13事后命令与战力评估补核"></a> [`re-0081-2026-09-13事后命令与战力评估补核`](topics/ai/unit-responses.md#re-0081-2026-09-13事后命令与战力评估补核)<br>
<a id="部队公共响应"></a> [`部队公共响应`](topics/ai/unit-responses.md#部队公共响应)<br>
<a id="每日执行顺序与调用入口"></a> [`每日执行顺序与调用入口`](topics/ai/unit-responses.md#每日执行顺序与调用入口)<br>
<a id="响应变量与评估口径"></a> [`响应变量与评估口径`](topics/ai/unit-responses.md#响应变量与评估口径)<br>
<a id="敌接近感知选敌与策略服从"></a> [`敌接近感知选敌与策略服从`](topics/ai/unit-responses.md#敌接近感知选敌与策略服从)<br>
<a id="外交敌对明确攻击与被攻击反击"></a> [`外交敌对明确攻击与被攻击反击`](topics/ai/unit-responses.md#外交敌对明确攻击与被攻击反击)<br>
<a id="每日自动撤退条件与优先级"></a> [`每日自动撤退条件与优先级`](topics/ai/unit-responses.md#每日自动撤退条件与优先级)<br>
<a id="无随机无冷却与次日重试"></a> [`无随机无冷却与次日重试`](topics/ai/unit-responses.md#无随机无冷却与次日重试)<br>
<a id="返回事件转换的前提与写回"></a> [`返回事件转换的前提与写回`](topics/ai/unit-responses.md#返回事件转换的前提与写回)<br>
<a id="每日追击保持中止与返回"></a> [`每日追击保持中止与返回`](topics/ai/unit-responses.md#每日追击保持中止与返回)<br>
<a id="原目标失效后的事后命令"></a> [`原目标失效后的事后命令`](topics/ai/unit-responses.md#原目标失效后的事后命令)<br>
<a id="computer-prompt-policy"></a> [`computer-prompt-policy`](topics/ai/unit-responses.md#computer-prompt-policy)<br>
<a id="待决事件的电脑选择"></a> [`待决事件的电脑选择`](topics/ai/unit-responses.md#待决事件的电脑选择)<br>
<a id="research-boundaries"></a> [`research-boundaries`](topics/ai/boundaries.md#research-boundaries)<br>
<a id="automatic-work-implementation-audit-20261023"></a> [`automatic-work-implementation-audit-20261023`](topics/ai/boundaries.md#automatic-work-implementation-audit-20261023)<br>
<a id="version-differences"></a> [`version-differences`](topics/ai/boundaries.md#version-differences)<br>
<a id="re-0150-自动离间增加候选门和按阈值区间筛选"></a> [`re-0150-自动离间增加候选门和按阈值区间筛选`](topics/ai/boundaries.md#re-0150-自动离间增加候选门和按阈值区间筛选)<br>
<a id="re-0150-自动撤退三组优先级改变但与异民族击破撤退无关"></a> [`re-0150-自动撤退三组优先级改变但与异民族击破撤退无关`](topics/ai/boundaries.md#re-0150-自动撤退三组优先级改变但与异民族击破撤退无关)<br>
<a id="corrections"></a> [`corrections`](topics/ai/boundaries.md#corrections)<br>
<a id="open-questions"></a> [`open-questions`](topics/ai/boundaries.md#open-questions)<br>
<a id="formation-design-pending"></a> [`formation-design-pending`](topics/ai/boundaries.md#formation-design-pending)<br>
<a id="异常采用行为与研究边界"></a> [`异常采用行为与研究边界`](topics/ai/boundaries.md#异常采用行为与研究边界)<br>
<a id="自动工作实现复核"></a> [`自动工作实现复核`](topics/ai/boundaries.md#自动工作实现复核)<br>
<a id="日版修正与繁中基线差异"></a> [`日版修正与繁中基线差异`](topics/ai/boundaries.md#日版修正与繁中基线差异)<br>
<a id="离间候选门撤销错误的版本归属"></a> [`离间候选门撤销错误的版本归属`](topics/ai/boundaries.md#离间候选门撤销错误的版本归属)<br>
<a id="旬级撤回优先级的版本差异"></a> [`旬级撤回优先级的版本差异`](topics/ai/boundaries.md#旬级撤回优先级的版本差异)<br>
<a id="历史冲突的有效裁决"></a> [`历史冲突的有效裁决`](topics/ai/boundaries.md#历史冲突的有效裁决)<br>
<a id="研究状态与保留缺口"></a> [`研究状态与保留缺口`](topics/ai/boundaries.md#研究状态与保留缺口)<br>
<a id="选阵策略待考虑项2026-10-25"></a> [`选阵策略待考虑项2026-10-25`](topics/ai/boundaries.md#选阵策略待考虑项2026-10-25)<br>
<a id="公共依赖与研究范围"></a> [`公共依赖与研究范围`](topics/ai/boundaries.md#公共依赖与研究范围)<br>
<a id="experiments"></a> [`experiments`](topics/ai/evidence.md#experiments)<br>
<a id="boundary-composition-evidence"></a> [`boundary-composition-evidence`](topics/ai/evidence.md#boundary-composition-evidence)<br>
<a id="experiment-r01"></a> [`experiment-r01`](topics/ai/evidence.md#experiment-r01)<br>
<a id="rank-frequency-audit-20261102"></a> [`rank-frequency-audit-20261102`](topics/ai/evidence.md#rank-frequency-audit-20261102)<br>
<a id="experiment-r05"></a> [`experiment-r05`](topics/ai/evidence.md#experiment-r05)<br>
<a id="experiment-r06"></a> [`experiment-r06`](topics/ai/evidence.md#experiment-r06)<br>
<a id="re-0112-2026-09-21-电脑势力褒美的开局等待与周期窗口"></a> [`re-0112-2026-09-21-电脑势力褒美的开局等待与周期窗口`](topics/ai/evidence.md#re-0112-2026-09-21-电脑势力褒美的开局等待与周期窗口)<br>
<a id="re-0090-运行时命令实验"></a> [`re-0090-运行时命令实验`](topics/ai/evidence.md#re-0090-运行时命令实验)<br>
<a id="re-0090-黑盒观察与待验证"></a> [`re-0090-黑盒观察与待验证`](topics/ai/evidence.md#re-0090-黑盒观察与待验证)<br>
<a id="ownership-evidence"></a> [`ownership-evidence`](topics/ai/evidence.md#ownership-evidence)<br>
<a id="provenance"></a> [`provenance`](topics/ai/evidence.md#provenance)<br>
<a id="source-0075"></a> [`source-0075`](topics/ai/evidence.md#source-0075)<br>
<a id="source-0076"></a> [`source-0076`](topics/ai/evidence.md#source-0076)<br>
<a id="source-0077"></a> [`source-0077`](topics/ai/evidence.md#source-0077)<br>
<a id="source-0079"></a> [`source-0079`](topics/ai/evidence.md#source-0079)<br>
<a id="source-0080"></a> [`source-0080`](topics/ai/evidence.md#source-0080)<br>
<a id="source-0081"></a> [`source-0081`](topics/ai/evidence.md#source-0081)<br>
<a id="source-0082"></a> [`source-0082`](topics/ai/evidence.md#source-0082)<br>
<a id="source-0085"></a> [`source-0085`](topics/ai/evidence.md#source-0085)<br>
<a id="source-0086"></a> [`source-0086`](topics/ai/evidence.md#source-0086)<br>
<a id="source-0087"></a> [`source-0087`](topics/ai/evidence.md#source-0087)<br>
<a id="source-0088"></a> [`source-0088`](topics/ai/evidence.md#source-0088)<br>
<a id="source-0090"></a> [`source-0090`](topics/ai/evidence.md#source-0090)<br>
<a id="source-0120"></a> [`source-0120`](topics/ai/evidence.md#source-0120)<br>
<a id="source-0126"></a> [`source-0126`](topics/ai/evidence.md#source-0126)<br>
<a id="取证附录实验入口与账本"></a> [`取证附录实验入口与账本`](topics/ai/evidence.md#取证附录实验入口与账本)<br>
<a id="共享边界与跨工作组合核对"></a> [`共享边界与跨工作组合核对`](topics/ai/evidence.md#共享边界与跨工作组合核对)<br>
<a id="r01r10外交排名加载消费与写入路径"></a> [`r01r10外交排名加载消费与写入路径`](topics/ai/evidence.md#r01r10外交排名加载消费与写入路径)<br>
<a id="自然开局与保存往返"></a> [`自然开局与保存往返`](topics/ai/evidence.md#自然开局与保存往返)<br>
<a id="正常旧档与日期副本"></a> [`正常旧档与日期副本`](topics/ai/evidence.md#正常旧档与日期副本)<br>
<a id="加载筛选与实际提交"></a> [`加载筛选与实际提交`](topics/ai/evidence.md#加载筛选与实际提交)<br>
<a id="k独立字节扫描复核"></a> [`k独立字节扫描复核`](topics/ai/evidence.md#k独立字节扫描复核)<br>
<a id="2026-11-02排名清零与重制赠与频率定向复核"></a> [`2026-11-02排名清零与重制赠与频率定向复核`](topics/ai/evidence.md#2026-11-02排名清零与重制赠与频率定向复核)<br>
<a id="r05任官内层失败与外层命令写回"></a> [`r05任官内层失败与外层命令写回`](topics/ai/evidence.md#r05任官内层失败与外层命令写回)<br>
<a id="r06请求履约来源续行与最终兵量"></a> [`r06请求履约来源续行与最终兵量`](topics/ai/evidence.md#r06请求履约来源续行与最终兵量)<br>
<a id="攻击请求前置与来源消费"></a> [`攻击请求前置与来源消费`](topics/ai/evidence.md#攻击请求前置与来源消费)<br>
<a id="容量截小后的实际出征"></a> [`容量截小后的实际出征`](topics/ai/evidence.md#容量截小后的实际出征)<br>
<a id="主将规则取证与实现参照"></a> [`主将规则取证与实现参照`](topics/ai/evidence.md#主将规则取证与实现参照)<br>
<a id="褒美时间门的字段与指令证据"></a> [`褒美时间门的字段与指令证据`](topics/ai/evidence.md#褒美时间门的字段与指令证据)<br>
<a id="褒美入口难度标签与日期字段"></a> [`褒美入口难度标签与日期字段`](topics/ai/evidence.md#褒美入口难度标签与日期字段)<br>
<a id="公共响应的运行时命令观察"></a> [`公共响应的运行时命令观察`](topics/ai/evidence.md#公共响应的运行时命令观察)<br>
<a id="部队命令运行时快照"></a> [`部队命令运行时快照`](topics/ai/evidence.md#部队命令运行时快照)<br>
<a id="公共响应的观察限制与暂缓实验"></a> [`公共响应的观察限制与暂缓实验`](topics/ai/evidence.md#公共响应的观察限制与暂缓实验)<br>
<a id="观察与尚未执行的对照"></a> [`观察与尚未执行的对照`](topics/ai/evidence.md#观察与尚未执行的对照)<br>
<a id="交互入口与公共生产边界取证"></a> [`交互入口与公共生产边界取证`](topics/ai/evidence.md#交互入口与公共生产边界取证)<br>
<a id="补充取证方法与标注"></a> [`补充取证方法与标注`](topics/ai/evidence.md#补充取证方法与标注)<br>
<a id="构造器虚表与活动入口证据"></a> [`构造器虚表与活动入口证据`](topics/ai/evidence.md#构造器虚表与活动入口证据)<br>
<a id="所有者冲突裁决"></a> [`所有者冲突裁决`](topics/ai/evidence.md#所有者冲突裁决)<br>
<a id="ai-决策与共享命令边界"></a> [`ai-决策与共享命令边界`](topics/ai/evidence.md#ai-决策与共享命令边界)<br>
<a id="码-9-任务与虚表边界"></a> [`码-9-任务与虚表边界`](topics/ai/evidence.md#码-9-任务与虚表边界)<br>
<a id="码-57-任务虚表与结构修复"></a> [`码-57-任务虚表与结构修复`](topics/ai/evidence.md#码-57-任务虚表与结构修复)<br>
<a id="活动每日更新入口2026-10-25更正"></a> [`活动每日更新入口2026-10-25更正`](topics/ai/evidence.md#活动每日更新入口2026-10-25更正)<br>
<a id="迁移身份与-ida-标注账本"></a> [`迁移身份与-ida-标注账本`](topics/ai/evidence.md#迁移身份与-ida-标注账本)<br>
<a id="原-re-身份入口"></a> [`原-re-身份入口`](topics/ai/evidence.md#原-re-身份入口)<br>
<a id="2026-10-17ai输入与候选范围同类复核"></a> [`2026-10-17ai输入与候选范围同类复核`](topics/ai/evidence.md#2026-10-17ai输入与候选范围同类复核)<br>

</details>
