# 无界面运行与命令脚本

本页维护当前 CLI 使用与持久化接线；历史阶段结果见[G02 验收](history/stages/g02-verification.md)。领域行为见[存档规格](../specs/behavior/BEH-SAVE-0001-session-persistence-replay-and-headless.md)，随机语义见[随机与 SL](../specs/behavior/BEH-SIMULATION-0002-randomness.md)。

## 实际能力与所有权

`ScenarioSessionDefinition`从现有Content剧本创建规则身份与世界；`GameSession.Start/Restore`组织新局和恢复。`SaveService`保存完整世界、控制轮次、任务、命名随机、最近128条内政记录、玩家年表和序号水位；不累计完整操作和事件历史。恢复不重复新局准备，先验证身份与引用再构造查询。资料集标识、入局人物和新势力引用与存档一起校验，不在恢复时重新执行新局初始化。

`GameSession.Apply`统一命令、结束控制、推进与年表操作，在候选世界上执行并发布当前状态和水位。会话序号从0开始，另有Core命令序号；Core不保存整局已完成命令ID。当前会话内旧序号返回`AlreadyProcessed`，不执行、不返回旧结果，也不验证旧载荷；未来序号拒绝。外部JSONL在文件头核对格式、种子和会话配置，规则版本不同仅警告；本地请求不再重复附加流指纹。拒绝不占用序号。JSONL输入首次失败即停止，接受前缀可保存续跑。

存档和命令日志版本以[SessionProtocol](../src/San9.Application/SessionProtocol.cs)为准；未知格式拒绝，规则版本不同仅告警后按当前规则继续。普通存档包含部队实际朝向，不含操作历史或完整事件历史。显式诊断比较完整状态并返回字段差异，不生成默认状态哈希。

命令脚本的头与请求由调用方显式提供：`CommandLogService.CreateHeader(session)`捕获起始配置，`CommandLogService.Write(path, header, requests)`写入输入集合；GameSession不录制、不导出历史。中途执行需要匹配的精确起点存档。

命令脚本按资料集和剧本 ID 校验，旧格式需重新生成。战死开关在零水位校验，续跑使用存档中的当前值。逐行校验 UTF-8 和 JSON，坏行之前已接受的请求仍可保存。输出不得覆盖内容包清单和其引用的剧本输入。

解析拒绝缺字段、额外字段、重复键、非法枚举、空集合元素、截断、未知版本、损坏引用及未知任务规则。文件通过同目录临时文件、flush和原子替换写入；替换前故障不会截断旧文件。没有旧版自动迁移，也不额外承诺硬件断电保证。

## CLI 使用

仅需.NET 10；CLI不引用Godot。生成物保存在忽略目录：

```powershell
dotnet run --project src/San9.Headless -- verify --fixture --xuns 36 --output local/generated/verification/headless/public
dotnet run --project src/San9.Headless -- verify --content-package local/generated/content/scenarios/historical/scenario-1 --player-force 5 --xuns 36 --output local/generated/verification/headless/private-190
dotnet run --project src/San9.Headless -- run --fixture --log local/generated/verification/headless/public/commands.jsonl --report local/generated/verification/headless/replay/report.json --save local/generated/verification/headless/replay/final.save.json
```

`run` 执行显式 JSONL 脚本，`--load PATH` 按玩家读档换运行种子，`--restore PATH` 精确恢复，两者互斥。再次输入旧前缀按水位跳过。可用 `--player-force ID` 显式选择玩家势力，目录包不默认选玩家，新局种子取日志头。`verify` 可设 `--seed N`。`run` 仅在提供 `--save PATH` 时保存已接受前缀。

四种场景来源任选一种。使用公共夹具 `--fixture`、独立领域状态 `--scenario PATH`、指定已发布剧本 `--content-package DIR`，或者从内容目录按 ID 选取剧本 `--content-root DIR --scenario-id ID`。

### 常规进攻同档对照

`compare-attack` 需要全自动、尚未下令的旬初存档。以下示例用规则 v365 生成第 18 旬末存档，对照下一旬势力 0 对据点 30 的常规进攻。换用自己的存档时，同时替换剧本、势力编号和本旬实际进攻的目标据点编号。旧版[安定案例](history/ai/strategy-cases.md#安定与下邳同档对照)仅供复查历史结果。

```powershell
$package = 'local/generated/content/scenarios/historical/scenario-5'
$output = 'local/generated/verification/headless/attack'
dotnet run -c Release --project src/San9.Headless -- verify --content-package $package --strategy autonomous --seed 210 --xuns 18 --output $output
dotnet run -c Release --project src/San9.Headless -- compare-attack --content-package $package --restore "$output/continuous.save.json" --force 0 --target 30 --xuns 9 --report "$output/comparison.json"
```

- 两支都精确恢复，逐旬下令、逐日推进，默认观察 36 旬。只干预首旬匹配的第一批常规进攻。原方案正常提交，对照方案跳过这整批，后续工作仍可调兵。没有匹配批次、两支选中不同批次或原批次未全部获准时返回退出码 7。无需命令日志，仅写报告。
- 报告的 `attackComparison.decision` 记录提交前选中的批次。`baseline` 和 `deferred` 分别列出首次向目标下令出征、首次对目标造成战斗伤害的事件日期、首次攻占日期、期末归属、持城列表与终态存档校验值。缺少事件时日期为空。若提前终局，按各自的 `days` 核对时长，顶层 `completedXun` 取两支共同完成的整旬数。
- `deferredMinusBaseline` 用暂缓方案减去原方案。出兵量累计观察期内该势力向目标新下达并获准的攻据点出征命令，包括待发和履约，未扣回撤。战损取该势力所有战线的战斗伤害事件，兵力损失含伤兵，死亡另列。钱粮为期末各军团库存之和。

#### 按时点复查

`attackComparison.initial` 是共同起点，`baseline.checkpoints` 和 `deferred.checkpoints` 在第 3、9、18、36 旬及实际结束时各记录一次，超出观察期的时点省略。按 `days` 对齐分支，再按 `forces[].forceId` 对齐势力。每个时点还列出目标归属、守军和累计向目标派兵。终局以分支的 `end` 和 `terminalResult` 为准，未终局时后者为空。

| 数据 | 统计口径 |
| --- | --- |
| 领土与人口 | `cityIds`、`harborIds`、`fortifiedFacilityIds` 分别列城市、港口和配置认定的坚固设施（标准内容为关隘）。人口只合计城市。对比编号可查净得失。 |
| 兵力 | `troops` 将现役分为据点、战斗队、输送队、建设队、随武将增援及其他。按固定陆上阵形识别输送队和建设队，返程仍归原类。伤兵单列，含据点、部队和增援任务。 |
| 钱粮 | `money`、`food` 分列军团库存和部队携带量。按军团账户实际变动累计收入、支出，输送装卸和军团调拨单列。期末库存等于起点库存加收入和调入、减支出和调出。 |
| 武将 | `officerIds` 包含在仕者及仍属本势力的俘虏，`captiveIds` 单列后者。`availableOfficers` 统计在据点、未入队、未行动、无任务的在仕武将。 |
| 势力与外交 | 保留非休眠势力，按 `isEliminated` 和 `isBarbarian` 区分存续与异民族。`eliminatedAt` 只记观察期内的灭亡日期。`alliance` 记录反某势力联盟，`hostileRelations` 采用存活势力间的敌对关系档。 |
| 战事 | `combatDeployed` 累计各战线新派战斗队兵力，含待发，不含既有部队改令。战损和死亡取全部战线。`citiesCaptured`、`citiesLost` 按城市攻占事件累计，含占空城及反复易手，外交归并只改变持城列表。 |

### 模组方案

两种运行模式都可指定 `--user-data-root DIR` 读取玩家资料，默认使用该目录中启用的方案。可附加 `--mod-profile NAME` 切换方案，或用 `--no-mods` 跳过所有模组进入恢复模式。省略玩家资料目录时保持独立运行。Headless 只读取已保存的信任决定。安装或更改[逻辑插件](mods/logic.md)后，须先在[模组管理](mods/README.md)或 [San9.Tools](mods/cli.md) 中确认信任。

```powershell
dotnet run --project src/San9.Headless -- verify --content-root local/generated/content --scenario-id 1 --user-data-root local/generated/demo-player --mod-profile campaign --xuns 1 --output local/generated/verification/headless/mods
dotnet run --project src/San9.Headless -- run --content-root local/generated/content --scenario-id 1 --user-data-root local/generated/demo-player --mod-profile campaign --log local/generated/verification/headless/mods/commands.jsonl --report local/generated/verification/headless/replay/mods.json
```

以上命令沿用[命令行示例](mods/cli.md#安装检查和切换方案)的玩家目录和 `campaign` 方案，使用基础目录里 ID 为 `1` 的剧本。请按实际情况替换。新增剧本用 `--content-root` 指向基础内容目录，组合后再按 ID 查找。已有剧本仍可用 `--content-package` 指向原目录。独立领域状态与夹具仅支持不含数据、剧本和资源文件的逻辑插件。

游戏规则受影响时，存档和命令脚本记录生效顺序、模组 ID、版本及内容指纹，重放时须与当前方案匹配。加载和冲突日志写入标准错误，标准输出保留机器可读 JSON。请将输出放在内容目录及玩家目录的 `shared/`、`mods/`、`workspaces/` 之外。

录像的`replay`模式、`--record`和`--recording`已移除，使用会返回退出码2；没有旧录像读取或迁移入口。

日志为每行一个JSON对象：首行为`formatVersion/rulesVersion/contentSetId/scenarioId/seed`及会话设置；后续为`id/sequence/controllerId/operation`。例如第0条年表操作：

```json
{"controllerId":"player","id":"00000003-0000-0000-0000-000000000000","operation":{"text":"Headless scripted verification","type":"chronicle-note"},"sequence":0}
```

操作的稳定类型与字段由[SessionProtocol](../src/San9.Application/SessionProtocol.cs)定义，包含命令、控制、推进、待答与年表等操作；不在手册复制完整清单。领域命令的稳定类型和字段见[GameCommand](../src/San9.Core/Simulation/GameCommand.cs)，完整可复放样例由上述`verify`输出。正式命令由当前公共会话协议定义；内部start-task仅用于具有显式规则注册的测试，CLI不接受未知任务规则。

`verify`是显式调试验证，会比较连续／恢复／重放终态、逐步核对实际事件，输出初始/检查点/连续/恢复存档、`commands.jsonl`、`events.jsonl`、`checkpoints.json`、`report.json`。事件按顺序逐条写入临时文件，`verify`以相同编码逐条核对回放事件，通过后才替换事件日志，差异序号从 1 开始。`run`输出报告、事件与尝试记录，可选保存已接受前缀。stdout始终输出机器JSON；报告包含种子、日志路径、完成旬数、结束原因、首个失败与耗时。

| 退出码 | 含义 |
| --- | --- |
| 0 | 成功 |
| 2 | 参数或输出路径冲突 |
| 3 | 内容输入错误 |
| 4 | 存档错误 |
| 5 | 命令脚本解析或执行拒绝（`firstFailure.line`定位输入行） |
| 6 | 文件I/O错误 |
| 7 | 验证不一致 |
| 8 | 未预期异常 |

### AI 工作报告

`aiXuns` 记录每旬的耗时和分配字节数，`aiWorkCosts` 按 `corpsId` 和 `work` 汇总。`verify` 只统计连续运行的一支，`run` 只统计本次新获准的会话操作，跳过存档已经处理的日志前缀。

- `outcomes.<Outcome>.<End>` 按[命令结果与停止原因](../src/San9.Application/AI/README.md#持久化与诊断)统计工作报告条数。缺失的组合计为零。所有组合相加等于 `runs`，包括被跳过的工作。
- `attempts = submitted + rejected + emptyPlans`。三项分别计获准命令、被拒命令和消耗尝试次数的空计划。
- `submittedTraining` 和 `submittedSearch` 分别统计获准的训练和探索命令数。按 `work` 区分来源。自动军团的 `Train`、`Search` 和 `Residual` 各行中，两项之和等于该行的 `submitted`。统计总训练次数时跨行累加 `submittedTraining`，不要再加 `submitted`。明细不代表参与武将人数或探索发现次数。
- 例如某军团的 `Attack` 只有 `outcomes.Accepted.Completed = 2`，且 `submitted = 5`，表示两次进攻工作正常结束，共有五条命令获准。实际战果查事件日志。
