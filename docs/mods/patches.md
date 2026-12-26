# 数据模组补丁

[返回模组指南](README.md) · [包结构与清单](package.md) · [命令行](cli.md)

## 最小示例

在玩家根目录下创建 `mods/demo.training/`，放入 `mod.json` 和 UTF-8 编码的 `patches.json`。下面的示例把共享武将库中编号 7 的武力设为 75。剧本若单独覆盖了该字段，仍以剧本设置为准。

`mod.json`

```json
{
  "formatVersion": 1,
  "id": "demo.training",
  "name": "武将训练",
  "version": "1.0.0"
}
```

`patches.json`

```json
{
  "shared/officer-defaults.json": [
    { "op": "patch", "path": "/officers/@7", "value": { "war": 75 } }
  ]
}
```

要让玩家调整上例的武力，添加[玩家参数声明](package.md#玩家参数声明)，再把操作中的 `"value": { "war": 75 }` 改为 `"value": { "war": { "$setting": "war" } }`。引用可放在 `value` 本身或嵌套对象和数组中，引用对象只能含 `$setting` 一个键。替换结果保留 JSON 值类型，不对路径、文件名或字符串内部做插值。

顶层键是相对于转换包根目录的目标路径。来源和目标都须以小写 `.json` 结尾。文件名与字段名区分大小写，不能同时提供仅大小写不同的文件。`shared/textures/mod-assets/` 下只能写入本模组 ID 对应的子目录。

每个模组依次加载 `files/` 下的完整文件、对已有文件执行操作数组、从已有文件派生新文件。每个数组中的操作按顺序执行。

## 新增剧本专属文件

如果某个剧本只需修改共享地图的少数格子，可以派生一份地图，再把该剧本的 `definition` 指向它。例如，下面的补丁只在剧本 0 隐藏第 300 号格子的地域名。

```json
{
  "scenarios/historical/scenario-0/demo-map.json": {
    "from": "shared/maps/china/map.json",
    "operations": [
      { "op": "patch", "path": "/cells/300", "value": { "hideRegionName": true } }
    ]
  },
  "scenarios/historical/scenario-0/map.json": [
    { "op": "replace", "path": "/definition", "value": "scenarios/historical/scenario-0/demo-map.json" }
  ]
}
```

派生目标必须是新路径。`from` 读取本包普通补丁应用后的内容，在副本上执行 `operations`。同包派生项不能互相引用。后续模组修改来源不会影响副本。要修改专属地图，直接对副本路径写普通补丁。

打包工具可调用 `ModPatches.Variant(from, source, target)` 生成声明。`source` 应使用本包普通补丁生效后的数据。若声明的 UTF-8 字节数大于完整文件，建议将完整文件放入 `files/`。使用派生声明需要支持该格式的客户端。

## 选取目标

空字符串 `""` 指整份文档。路径按 `/` 分段，字段名中的 `~` 写作 `~0`，`/` 写作 `~1`。最多 64 段。

| 路径 | 目标 |
| --- | --- |
| `/officers/@7/war` | 数字编号 `7` 的武将的武力 |
| `/scenarios/@=sample` | 字符串编号 `"sample"` 的剧本 |
| `/rows/@=7` | 字符串编号 `"7"` 的行，与 `@7` 区分 |
| `/officers/@demo.training:officer.li` | 符号编号对应的武将 |
| `/officers/@7/tacticProficiencies/0` | 第一项熟练度，按位置从 0 开始计数 |
| `/military/companionCombat/navalTraining/@22/learnedTacticIds` | 船型 22 对应训练规则的技术列表 |
| `/forces/@3/formationGrants/@22` | 势力 3 对阵形 22 的授权记录 |

对象数组一般使用 `id`，`navalTraining` 和 `formationGrants` 使用 `formationId`。编号在各自的列表中须唯一。优先使用编号，以免其他模组增删行后位置变化。不可直接更改行的编号，要换编号时请删除旧行、增加新行并更新全部引用。

## 支持的操作

每项仅包含 `op`、`path` 和 `value`，其中 `remove` 必须省略 `value`。表中各操作按数组顺序执行。

| 操作 | 语义 |
| --- | --- |
| `patch` | 向目标对象递归合并指定字段。保留未写出的字段，数组整段替换，显式的 `null` 会写入空值。 |
| `replace` | 整体替换已有字段、数组项或文档。 |
| `add` | 向数组末尾增加含唯一编号 的对象，或在已有父对象中增加缺失的字段。 |
| `remove` | 删除已有字段或数组项。 |
| `append` | 向数组追加尚不存在的值。可传单个值或一组值。 |
| `subtract` | 从数组中移除与给定值相等的首项。可传一组值，无匹配时跳过。 |
| `reorder` | 按指定编号顺序排列对象数组或编号数组，未列出的项依原顺序放到末尾。指定编号必须存在且唯一。 |

对含编号 的对象使用 `append` 或 `subtract` 时，如果已有同一 ID 的记录且字段内容不同，操作会报错。需要修改字段时请用 `patch`。

例如，下面两项操作先给 3 号势力添加 12 和 15 号兵法，再移除 12 号。最终保留 15 号，其他已提供的兵法不受影响。请核对目标剧本和共享兵法表后，放入对应文件的操作数组。

```json
[
  { "op": "append", "path": "/forces/@3/providedTactics", "value": [12, 15] },
  { "op": "subtract", "path": "/forces/@3/providedTactics", "value": 12 }
]
```

不同模组改同一对象的不同字段可以合并。写入同一字段时，后加载的修改生效，组合报告列出文件、路径和双方模组编号。完整替换对象会覆盖其内部的修改。找不到目标、重复增加同一编号或组合后剧本校验失败都会中断组合。用 [`mods check`](cli.md) 检查依赖、顺序和覆盖报告。

## 新对象与引用

手写补丁可以在 `value` 内用仅含一个字段的对象 `{"$id":"demo.training:officer.li"}` 表示数字编号。给新行的 `id` 和引用该行的 `leaderId` 等字段使用相同的写法。它也可以放在数组内。跨模组引用时保留提供者的名称，并在 `dependencies` 声明该模组。符号会在执行补丁时转换，`files/` 内的整份文件需自行填入最终数字。

冒号前使用提供者的[模组 ID](package.md#清单字段)，最长 96 个字符。冒号后使用 1 至 160 个英文字母、数字、点、下划线或短横线，建议带对象类型。编号按完整符号的 UTF-8 字节计算 SHA-256，取前 4 字节作为大端无符号整数，对 2,000,000,000 取余后加 1,000,000。同名对象跨文件、版本和加载顺序保持一致。两种符号映射到同一数字，或新增行撞上已有编号时，需要改用不同名称。共享目录中小于 1,000,000 的编号属于本地分配范围。模组稳定 ID 不推进本地计数，发布时也不携带作者工作区的编号进度。补丁中填写内部 ID，编辑器里的[显示编号](../../specs/behavior/BEH-EDITOR-0004-authoring-tools.md#显示编号)只在当前方案内使用。

发布工具将自建共享武将、阵形、兵法、爵位、官职、宝物的本地编号转换为稳定数字，符号依次为 `模组编号:officer.N`、`模组编号:formation.N`、`模组编号:tactic.N`、`模组编号:rank.N`、`模组编号:office.N`、`模组编号:treasure.N`，其中 `N` 是编辑器分配的原始编号。它同时更新本次导出的共享表和剧本中的内置引用。阵形和兵法在规则表与资料表共享同一编号。已有编号、剧本内的势力与军团等局部编号、插件自定义数据保留原值。发布者要自行协调这些局部编号和扩展字段的引用。

工具优先按 `id` 输出逐行差异，对势力兵法、已学兵法等集合单独增删成员。没有编号的等长位置数组按下标比较，无法可靠配对时会整体替换。发布前请重点核对整段替换及排序操作。
