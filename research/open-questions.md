# 研究未决项

本页是跨专题研究队列；仅登记尚未闭合的事实、适用范围与触发条件。具体推导和证据在RE或专题维护；AI、新武将的细项链接其权威表，不复制第二份状态。产品待实现、画面待验收和历史纠错不计为研究未决。

本轮已核范围、复核要点和后续顺序见[全面逆向复核专项](notes/2026-12-17-reverse-engineering-review.md)。计划复查的旧结论只有出现新证据缺口时才列入本队列。

## 跨专题证据边界

| 主题 | 边界与处理入口 |
| --- | --- |
| 自动规划 | 静态基线已收口；唯一AI未决表见[专题](topics/ai/boundaries.md#open-questions) |
| 外交／联盟 | 如出现正常界面可插队的并发邀约样本，记录入口及报价到答复之间的世界写入。普通静态链见[两阶段消费](findings/RE-SAN9PK-0118.md#negotiation-phases)。见 [RE-0118](findings/RE-SAN9PK-0118.md)、[0119](findings/RE-SAN9PK-0119.md)、[0120](findings/RE-SAN9PK-0120.md) |
| 方格拾取 | 高度及边缘拾取差异见 [RE-0158](findings/RE-SAN9PK-0158.md)。当前保持既定拾取，反例记录格坐标、相机、缩放及预期 |
| 建筑与资源 | 组合31、面板可见性／遮蔽、宝物裁剪、其他窗口布局及按钮资格；见[RE-0035](findings/RE-SAN9PK-0035.md)、[0055](findings/RE-SAN9PK-0055.md)、[0057](findings/RE-SAN9PK-0057.md)、[地图规格](../specs/behavior/BEH-RENDER-0002-interactive-static-map.md)。未选组合不导出 |
| 通用列表 | 重复首页间接引用、三个编辑首页操作名、专用窗口未明的资格及辅助文本／保留字；见[RE-0151](findings/RE-SAN9PK-0151.md)、[0153](findings/RE-SAN9PK-0153.md) |
| 函数恢复 | 仅在取得实际地址和上游时续查未定位的六个尾块及一个数据操作数。动态间接分派、旧缓存引用须与实调用互证，见[区间与调用方](findings/RE-SAN9PK-0155.md#interval-check) |
| 文本与内容 | 未覆盖的消息参数、列传与结局文本替换键、Big5 扩展字形。规则参数见[探索](findings/RE-SAN9PK-0128.md#search-parameters)与[战区名单](findings/RE-SAN9PK-0130.md#war-rosters)；见[字段清单](#源格式与范围触发)、[RE-0026](findings/RE-SAN9PK-0026.md)、[0157](findings/RE-SAN9PK-0157.md)。Unicode投影不自动证明原字形身份 |

## 开局与后置实验

- [开局](topics/scenario-startup.md)的选择页实际往返、重设君主及无地点亲代环表现归 [NEW-04](findings/RE-SAN9PK-0202.md#未决项与关闭条件)。特殊模板和文件样本另按该页实验条件处理。
- `E01`资金9520→9076的444差额原因已闭合：27笔俸禄。完整截图来源、重复开局、兵粮日扣和年度收获仍未动态重建，证据在[RE-0157](findings/RE-SAN9PK-0157.md#资金差额受控调试2026-09-06第一轮)。不烘焙固定扣款。
- `EXP-EVT-CONTENT-01`蔡琰受控实验按用户决定后置至正式接入：195/207年、资金3000/3001、能力99/100和兵法组合，各例固定随机重复三次；方案在[RE-0130](findings/RE-SAN9PK-0130.md)。本表不自动启动实验。
- 不同地形的实际速度仍需原作动态对照；同循环每节点扣10不足以证明同速，控制条件见[RE-0136](findings/RE-SAN9PK-0136.md#不同地形实际速度是否相同2026-09-13待验证)。
- 原作蔡琰115门、祢衡115分流和100奖励封顶的设计意图未明；重制已采用独立成长上限，不能据采用差异判为原作BUG，见[RE-0130](findings/RE-SAN9PK-0130.md)及[采用规格](../specs/behavior/BEH-COMPANION-0006-ability-growth-and-naval-presets.md)。
- 使者追随移动目标的后续证据以[人事行程规格](../specs/behavior/BEH-PERSON-0003-recall-movement-and-action-reservation.md)及其来源为准；当前产品的任务物理坐标与配套流程仍属[后续路线图](../specs/plans/roadmap.md#后续任务物理坐标与行程流程)，不能沿用旧队列“是否追踪未闭合”的状态。

## 源格式与范围触发

20个正式剧本没有阻塞当前导入的字段语义缺口；不透明槽位与33项关闭证据见[字段证据](topics/scenario-field-evidence.md)。`CONTENT-01`属于内容实现跟踪，当前接入查[内容管线](../docs/client-content.md)，不在研究队列维护副本。

| ID | 范围 | 项目 | 当前处置 |
| --- | --- | --- | --- |
| `EXT-PRSN-01` | 自创武将／可选覆盖 | `D_TPrsn.S9`及自创人物覆盖契约 | 统一归[新武将权威研究RE-0202](findings/RE-SAN9PK-0202.md#未决项与关闭条件)；创建、文件、部署和验收按NEW-01～06分别闭合，不因整理标为完成。培养小兵独立归RE-0149 |
| `EXT-ITEM-01` | 可选覆盖 | `D_TItem.s9` | [单条读取和重连](findings/RE-SAN9PK-0006.md#relink-items)以外的文件写回及实际编辑样本，由扩展需求触发 |
| `EXT-SCENARIO-01` | 教学/挑战 | 特殊 `head` 布局、模式位义和专属流程 | 按 `DEC-SCOPE-0001` 排除在 MVP 外；接入前另立范围决策和规格 |
| `EDITOR-01` | 原版编辑器 | 保留槽、库存外代码、数值范围及保存往返行为 | 不影响当前运行时导入契约；只有承诺原版编辑器往返时才恢复研究 |
| `RESOURCE-01` | 周边数据 | `D_Land00.s9`、`D_FacPnt.s9`、`D_FcPtPK.s9` | 由地图或头像资源管线需求触发，不作为正式剧本字段阻塞项 |


## 维护与历史

新证据直接更新对应RE，再更新本页的边界或关闭条目。单一观察不足以关闭：需要两类证据，或完整生产者—存储—消费者链。原作未知、产品选择与实现进度分开记录。关闭后的普通过程交给Git；需要追溯的既有裁决见[2026-09-06复核记录](../docs/history/audits/research-questions-20260906.md)。
