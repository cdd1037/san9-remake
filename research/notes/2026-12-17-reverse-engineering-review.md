# 全面逆向复核专项公告与核对清单

以[繁中 PK 1.0.1.0](../sources/SRC-SAN9PK-TC-101.md)为基线，从外层触发条件追到名单、命令、效果和下一次消费。已采用的规格也按同一方法核对。

[本轮标注和回读](../findings/RE-SAN9PK-0155.md#review-readback)集中记录。当前[观察项](2026-12-17-ai-rule-recommendations.md#watch)单列。异民族进攻分别统计抽选、出兵、抵达与接战。

<a id="reviewed"></a>
## 一、已核对的范围

### 世界推进与人物任务

| 范围 | 原作事实 | 证据 |
| --- | --- | --- |
| 空城起兵、城市自立 | 旬更新之后，只有月首进入两条分支。空城起兵找到第一组合格集团即止，合并支持者再选君主。城市自立另有自己的判定 | [RE-0124](../findings/RE-SAN9PK-0124.md#2026-12-17-月首分支与求官后的出逃) |
| 求官、俘虏出逃 | 先处理完当旬求官答复，再处理出逃。出逃者不会倒回当旬求官队列 | [旬更新顺序](../findings/RE-SAN9PK-0145.md)与 [RE-0124](../findings/RE-SAN9PK-0124.md) |
| 季度寿终、君主继任 | 玩家在位君主后置且仍参与判定。被俘君主保留原位置。继任后继续原名单 | [RE-0132](../findings/RE-SAN9PK-0132.md#2026-12-17-季度寿终名单与继任) |
| 季度关系 | 外层按军团逐条访问，内层原槽号与外层根号比较，按根读写。同一对根势力一季可多次调整 | [0119 季度关系](../findings/RE-SAN9PK-0119.md#quarter-pairs) |
| 季度忠诚 | 逐人物遍历有效军团，每条异君主记录都按根重读并向 50 回归 1 点。俘虏排原属 | [0112 忠诚回归](../findings/RE-SAN9PK-0112.md#quarter-loyalty) |
| 季度联盟与信望 | 先抽签再查 360 日。准备重选两路，计算总信望但不保存，按缓存选盟主。正式参与不足仍停止主表。读档重建总信望 | [0119 联盟](../findings/RE-SAN9PK-0119.md#alliance-order) |
| 被俘君主处置 | 进入 1、11、21 日后先排外交和探索，再按当前身份处置君主，随后才弹首项。无外交或探索也会处置 | [0204 被俘君主](../findings/RE-SAN9PK-0204.md#ruler-clock) |
| 探索和人事归队 | 23 与外交每日扣行程，进入旬界才判结果。随后重收 37。正倒计时跳过当批通知人员收集，未从单位表移除。旬中没有晚归队 | [0204 旬界结算](../findings/RE-SAN9PK-0204.md#resolution-date) |
| 在途外交 | 未到期时资格失败只结束临时任务。结盟停战跳过人事单位。明确的目标失效另可即时中断 | [0204 在途复验](../findings/RE-SAN9PK-0204.md#diplomatic-gate) |
| 军师预测与命令骰 | 14 类命令分开核对咨询、提交和到期。夺取咨询与执行各抽宝物门。攻击请求按讨伐方的根取骰，返还俘虏的谈判不读保存骰 | [0171 各阶段](../findings/RE-SAN9PK-0171.md#identities)与 [0118 谈判对象](../findings/RE-SAN9PK-0118.md#negotiation-seed) |
| 同日事件与年度登场 | 五张表独立，资格失败继续，完成停同表。身份 7 名单固定，亲属和归属按人重取。有有效队首时不重放年度 | [0128 周期表](../findings/RE-SAN9PK-0128.md#periodic-tables)、[0133 年度名单](../findings/RE-SAN9PK-0133.md#annual-list) |
| 终局与季度退出 | 灭亡前数普通记录，开旬先数普通根，全城另重收有效记录。季首修行和寿终后才按低两位跳过余项 | [0142 计数](../findings/RE-SAN9PK-0142.md#victory-lists)与[退出点](../findings/RE-SAN9PK-0142.md#quarter-stop) |
| 外交到达、劝降与联盟 | 重复请求分别查双向配对和单方建筑。两阶段谈判在同次执行中，窗口结果与命令接受位独立。劝降电脑门另查领地，联盟退出按原因分流 | [0118 报价](../findings/RE-SAN9PK-0118.md#negotiation-phases)、[0119 联盟](../findings/RE-SAN9PK-0119.md#alliance-notices) |
| 国号与结局任命 | 国号否决回到原表，山阳公最后按输出值写回。任命单职取消只退上一职，四人总确认否决重新收全组，方针否决保留任命 | [国号](../findings/RE-SAN9PK-0016.md#title-retry)、[结局](../findings/RE-SAN9PK-0143.md#office-retry) |
| 探索事件与隐藏名单 | 39 个构造分支与三槽逐项比对，旅人两支共写 48。探索者、地点和列传分别判。疗伤及普通发现重收名单，指导和推荐另有身份门 | [参数](../findings/RE-SAN9PK-0128.md#search-parameters)、[角色](../findings/RE-SAN9PK-0130.md#actor-and-rosters)、[发现名单](../findings/RE-SAN9PK-0110.md#search-lists) |
| 官渡与赤壁 | 兵力门和逐队扣兵共用敌方总表，忠诚另收己方人物。官渡查曹操所在队是否入表，赤壁分查周瑜位置和己方水军数量 | [0130 名单](../findings/RE-SAN9PK-0130.md#war-rosters)、[0204 人事初始格](../findings/RE-SAN9PK-0204.md#personnel-square) |

### 战争、经济与成长

| 范围 | 原作事实 | 证据 |
| --- | --- | --- |
| 守军士气归零 | 直属军团先合并耗粮单位。无有效攻方时另判守军解散，损后现役与伤兵转关联城市兵役，建筑不换属 | [0138 守军解散](../findings/RE-SAN9PK-0138.md#shortage-ration) |
| 俸禄与季度经济 | 逐军团排序、逐人抽签，欠薪提示还查本军团余额变化。全局人口先写完，资金和粮食各自重新收城 | [0098 季度经济](../findings/RE-SAN9PK-0098.md#corps-pay) |
| 小兵培养 | 玩家初入才递减和处理。全体同步先于按当前归属行动。被俘导师可改变学生归属。返回抽中还须能解析导师 | [0149 培养](../findings/RE-SAN9PK-0149.md#training-entry) |
| 季度兵法修行与每日成长 | 报名查城市玩家归属，结业查人事单位玩家归属。同步转委任保留修行，服务地失效另清标志。每日熟练度另读有效阵形、交战位和水域 | [0131 修行](../findings/RE-SAN9PK-0131.md#study-ownership) |
| 攻城与败队资源 | 付款用败方根对象，分母取其直属名单。野战先摘队，失城后摘城。无胜方时兵役按当前位置回补，伤兵另回服务地 | [0138 军团账目](../findings/RE-SAN9PK-0138.md#treasury-source)、[0139 兵役](../findings/RE-SAN9PK-0139.md#defeat-pool) |
| 撤退、追击与退场 | 追击要求当前对象持新撤退标志。普通败队、军事吸收在重置前后重读目标，两轮通知不重发战果 | [追击](../topics/ai/unit-responses.md#pursuit-current)、[0139 退场](../findings/RE-SAN9PK-0139.md#target-notify) |
| 部队与设施伤害 | 先削墙再读防御。武力兵法对混乱守军也乘 13/10。远射可清空守军，失守另查本击近距 | [攻城取值](../findings/RE-SAN9PK-0068.md#siege-damage-order)、[驻军状态](../findings/RE-SAN9PK-0068.md#garrison-martial)、[失守许可](../findings/RE-SAN9PK-0068.md#garrison-loss-gate) |
| 交战损失与士气 | 兵法两入口都用正向伤害作资格比较。两向致命先减反击。伤兵先于实扣。辱骂、妖术追加士气走保底写入 | [0068 兵损](../findings/RE-SAN9PK-0068.md#opportunity-damage)、[士气](../findings/RE-SAN9PK-0068.md#morale-floor) |
| 占领与战斗成长 | 围攻两张名单共用根的临时分值。范围伤害按目标复查有效性，能力取参与者，熟练度与学习另读当时成员。固定用途受混乱仍可保留交战 | [0138 归属](../findings/RE-SAN9PK-0138.md#capture-shared-score)、[0131 名单](../findings/RE-SAN9PK-0131.md#growth-rosters)、[每日资格](../findings/RE-SAN9PK-0131.md#fixed-duty-experience) |
| 城市地利 | 载入及倭出现时建范围表。易主按现归属判断，完工或拆除更新的占用位与地利分开，出征预览另算 | [0099 范围刷新](../findings/RE-SAN9PK-0099.md#influence-refresh) |
| 异民族守城 | 先摘军团城市表，驻军仍能解析旧根。仅异民族城市的在职驻军直接死亡，旧俘虏另办，拆除不通此门 | [失守驻军名单](../findings/RE-SAN9PK-0138.md#tribe-garrison) |
| 寻路的候选与费用 | 建筑按类型和外交，部队按活动位和同根与否加价。细图另建硬碰撞表，模板失效与对象重算分开 | [路径名单](../findings/RE-SAN9PK-0136.md#route-objects) |
| 输送改令 | 繁中版用原目的地判断对白。日版 1.3 在改目标时还尝试转交旧攻城分数，再清主动交战并核查旧目标的其他攻击者。两支都重发命令 | [0137 输送](../findings/RE-SAN9PK-0137.md#transport-redirect)、[0150 版本差异](../findings/RE-SAN9PK-0150.md#transport-retarget) |

### 对象、存档与恢复

| 范围 | 原作事实 | 证据 |
| --- | --- | --- |
| 虚表和加载证据 | 排序临时数组、命令记录与日期任务各有自己的虚表。构造和析构的写表点确定槽位，同一入口可供多张表使用 | [0205 虚表](../findings/RE-SAN9PK-0205.md#tables) |
| 军团轮转与读档 | 世界 `+38` 是列表。目录临时头插，军团新设尾插，行动完毕弹首并置位。读档按序重建，有有效队首时跳过全局准备 | [0205 轮转表](../findings/RE-SAN9PK-0205.md#cursor) |
| 正式新局 | 重连后的总信望决定驻军士气。自创安置后复查扩展宝物及倭，虚拟处理早于可选编辑反映 | [载入与初值](../findings/RE-SAN9PK-0140.md#initial-morale)、[确认顺序](../findings/RE-SAN9PK-0174.md#wa-gate)、[自创名单](../findings/RE-SAN9PK-0202.md#creation-picker) |
| 读档续行 | 根代码 5 直接到旬任务 1004。命令和载荷分别保留，当前格和名单重建，外部单位按归属重选主将 | [根入口](../findings/RE-SAN9PK-0205.md#resume-root)、[单位字段](../findings/RE-SAN9PK-0022.md#restored-command)、[成员与主将](../findings/RE-SAN9PK-0140.md#restored-members) |
| 人物目录与正式命令 | 31 个单选调用点都不预勾，16 个多选点仅五个传费用回调。拖动、批选和确认回写规则不同。军师、征兵、登用分别核至正式验证，另查探索初值和改选 | [0151 目录状态](../findings/RE-SAN9PK-0151.md#catalog-state)、[0153 交互链](../findings/RE-SAN9PK-0153.md#interactive-orders) |
| 数据、函数和虚表 | 复核归档 1,945 个区间的首址和覆盖范围。两处起点在指令中部。控件记录和导入名称中的对齐字不构成调用，菜单、消息框和地图消歧分别定名 | [0155 区间](../findings/RE-SAN9PK-0155.md#interval-check)、[0188 来源](../findings/RE-SAN9PK-0188.md#pointer-origin) |

### AI 原作证据

[工作目录](../symbols/original-ai-work-catalog.csv)的 39 个非空工作码均有定向证据。10、60 只核独立工厂和标准批次可达性，62 属批前准备。下表说明核到的原作分支，现行行为单查[规格](../../specs/original-ai/behavior.md)。

| 工作码与证据 | 原作事实及范围 |
| --- | --- |
| [9 攻击](../topics/ai/military.md#target-roll) | 异民族按根势力的玩家归属分流，来源城也能入表。沿路修正后仍指向来源城时换城。提前通过强度检查要求单支合格部队达到一万人 |
| [9 改建、51 输送](../topics/ai/military.md#construction-check) | 沿路分两次收集单位，分别取目标建筑和目标格地域。异民族建设、输送在公共验证被拒，已选改建的方案不恢复原攻击 |
| [15～17 褒美、授予、没收](../topics/ai/domestic-personnel.md#reward-checks) | 菜单活动限制与自动候选有别。褒美先截尾再整批验证。没收可先选中被敌俘获的己方人物，再因当前据点被拒 |
| [22 调动、24／56 登用](../topics/ai/domestic-personnel.md#transfer-recruit) | 常规调动的君主带兵量取爵位。登用分身份查地点和保护关系。24与56的执行者预排序不同 |
| [27～28 激励、救援](../topics/ai/missions-diplomacy.md#scheme-ownership) | 执行者来源限直属城市，目标看同根势力。激励和救援对交战状态的要求各异 |
| [29～32 离间、烧夷、夺取、流言](../topics/ai/missions-diplomacy.md#scheme-ownership) | 解析战略目标后复验敌对资格。离间在随机重排前已排除君主 |
| [35 俘虏返还](../topics/ai/missions-diplomacy.md#captive-pairing) | 按拘押单位分组收集，配对及生成命令时另取关联据点归属。军师意见、无军师后备和实际谈判有三套判断 |
| [55 俘虏处置](../topics/ai/domestic-personnel.md#prisoner-list) | 只从己方设施内嵌部队取俘虏。[入城转押](../topics/ai/domestic-personnel.md#prisoner-transfer)先改人物拘押链接，再分流输送返程 |
| [61 交易](../topics/ai/domestic-personnel.md#trade-order) | 直接边境与扩展重点区域使用不同标志，交易按前者取反排序 |
| [9 进攻续核](../topics/ai/military.md#assault-stages) | 评分建筑、沿路起点、出兵来源分开收集。就绪门只用于第一组。生成命令后还要分入城与攻击 |
| [0～5、61、63 经营与剩余工作](../findings/RE-SAN9PK-0203.md#members) | 初筛读驻军总人数，后筛未行动者。[巡察逐人抽选读智力](../topics/ai/domestic-personnel.md#patrol-roll)。首城全员已行动时，0～5、63可在准备时结束。61在生成时消耗唯一尝试 |
| [10、60 独立工厂](../findings/RE-SAN9PK-0203.md#members) | 回读12张表155项，没有独立10、60。候选分别查驻军至少2、4人，组队再查未行动者 |
| [59 请求履约](../findings/RE-SAN9PK-0203.md#members) | 异民族首批有59但权限不允许。履约建筑先查驻军总数，分配再验容量 |
| [57 旬回撤](../topics/ai/military.md#withdrawal-budget) | 三组有余项就沿用。同队先从第三组取出，第一组仍可保留。预算先于命令生成记入 |
| [58 迎敌部署](../topics/ai/military.md#deployment-cost) | 配对查驻军人数，选人失败才扣尝试。组0命中回填，落到组1时组0已空 |
| [62 战略刷新](../topics/ai/control.md#strategy-refresh) | 一次至多更新当前军团。相邻敌方按军团计数。占领时可清内部目标，外部委任另判 |
| [23 探索](../topics/ai/domestic-personnel.md#search-stages) | 本地驻军非空后在全局查身份 6。预测再读当地人物和宝物。[九项来源距离](../findings/RE-SAN9PK-0203.md#distance)均按全局对象槽检查 |
| [25、26 伪报、扰乱](../topics/ai/missions-diplomacy.md#unit-pair-cost) | [己方失效指向](../topics/ai/missions-diplomacy.md#unit-target-validity)可挡下其他伪报候选。临时验证失败仍可按阈值入围，正式拒绝不返还已移除的人和目标 |
| [34 攻击请求](../topics/ai/missions-diplomacy.md#request-pairing) | [智力筛人、政治排序](../topics/ai/missions-diplomacy.md#envoy-order)。建筑初筛须攻击对象持有，配对却查受请求方自有前线。[普通易主会置脏](../topics/ai/missions-diplomacy.md#request-cache)。归属一致时相冲突 |
| [33、36 赠与、劝降](../topics/ai/missions-diplomacy.md#negotiation-attempt) | 赠与先弹首个受赠方，劝降可连试目标。[临时校验失败仍可能入围](../topics/ai/missions-diplomacy.md#surrender-pairing)，正式拒绝不返还机会 |
| [12 军团重编](../topics/ai/domestic-personnel.md#corps-city-count) | 七城与上限按同君主有效城数。[旧都督计划](../topics/ai/domestic-personnel.md#corps-regroup)解散后可能重新成组，[执行另选都督](../topics/ai/domestic-personnel.md#corps-governor) |
| [13 军师](../topics/ai/domestic-personnel.md#advisor-candidates) | 五人门早于忠诚与智力，挑战者非空才追加现任。115同分时挑战者优先，进入[旧人扣忠抽签](../topics/ai/domestic-personnel.md#advisor-change) |
| [14 任官](../topics/ai/domestic-personnel.md#rank-candidates) | 人数不等也会出令。武官段先弹人再查统率，失败者不再进[文官段](../topics/ai/domestic-personnel.md#rank-stages)。[写回后重选主将](../topics/ai/domestic-personnel.md#rank-apply) |
| [25～36 返程](../findings/RE-SAN9PK-0204.md#origin) | 21～37 按日扣行程，38～52 另进军事移动队列。到期按目标位置返程，不能据此推定去程逐日跟踪 |
| [33 拒收赠礼](../findings/RE-SAN9PK-0117.md#gift-deposit) | 由使者带回。归队时钱粮入接收据点所属军团，宝物交给君主 |
| [全局准备与外交](../topics/ai/control.md#strategy-order) | 清低七位后仍按原排名次序分表。兵力同值保留表序；玩家子军团计入[四条门槛](../topics/ai/control.md#strategy-threshold)。普通主军团外交按 33、36、35、34 尝试 |

<a id="patterns"></a>
## 二、复核要点

| 范围 | 核对问题 |
| --- | --- |
| 调度与权限 | 谁设置和清除日期、模式与阶段标志？哪些分支跳过调用？哪些军团有权执行？ |
| 名单与遍历 | [遍历上限](../findings/RE-SAN9PK-0203.md#scope)来自候选数还是类型虚表？删除后是否回填、合并、重排或重建？最终消费哪张表？ |
| 身份与位置 | [执行者](../findings/RE-SAN9PK-0203.md#actor)、原属、拘押方和关联据点各取哪个对象？[同一偏移](../findings/RE-SAN9PK-0203.md#fields)写入谁？ |
| 资格与抽选 | [筛选回调](../findings/RE-SAN9PK-0203.md#callbacks)、排序、概率判定各读什么？同分如何处理？按人、势力、地点还是按次抽取？ |
| 验证与失败 | 玩家、AI、军师意见、提交和到期执行各查哪些条件？失败前移除了谁、消耗几次尝试？之后换人、换城还是结束？ |
| 效果与后续状态 | 任务中断或返程后谁接手字段？覆盖后是否回填？例如[赠礼拒收](../findings/RE-SAN9PK-0117.md#gift-rejection)后何时入账，归谁所有？ |
| 证据范围 | 样本版本、调用点、隐式对象、虚表与字段写回能否相互印证？统计时是否区分候选、尝试、实际出兵和接战？ |

<a id="pending"></a>
## 三、观察与复查条件

<a id="decisions"></a>
### 观察范围

[暂缓观察项](2026-12-17-ai-rule-recommendations.md#watch)单列。已核过的分支仅在出现新矛盾证据时重查。

<a id="static-review"></a>
### 后续静态核对

本轮计划内的静态核对已完成。[跨专题研究队列](../open-questions.md#跨专题证据边界)另列尚未定位的函数尾块、专用窗口和文本等具体边界。并发邀约、不同地形实测和[后置实验](../open-questions.md#开局与后置实验)按样本与产品需求启动。

<a id="method"></a>
## 四、每批如何核对和交付

1. **先写出待证结论和反例。** 记录样本、工作区基线、入口与调用条件。针对同一条规则至少区分成功和失败路径，优先选能分辨两种解释的例子，如两支六千人与单支一万人。
2. **跟到实际写回。** 从父任务追至名单来源、筛选与排序、抽签、移除与补回、正式验证、执行和下一次续行。记录失败后剩余名单、尝试次数、随机与资源变化。涉及虚调用或可疑形参时回到指令核实。
3. **分开判断证据和产品。** 原作事实需有两类证据或完整的生产、存储、消费链。只看到局部行为就标明边界。原作依据写入 RE，产品行为以规格为准，待办只列未决事项。调度频率按外层调用条件核实。涉及实际发生率的结论须另有同条件统计。
4. **确认错误即同步。** 更新对应 RE 与专题。依[Ghidra 集中保存流程](../ghidra/README.md#mcp-集中保存)同步标注表，分批 `db.write()`，专题结束只对改过的程序各调用一次 `db.save()` 并回读。纯查询不保存。已核范围更新到第一节，完成项直接从计划删除，未闭合事实回链权威队列。新发现的产品差异写明证据、影响和建议，确认后再改游戏代码。
