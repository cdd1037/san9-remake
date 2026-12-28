# 模组包结构与清单

[返回模组指南](README.md) · [数据补丁](patches.md) · [C# 插件](logic.md) · [命令行](cli.md)

一个目录对应一个模组。同一个包可以同时包含数据、剧本与地图、资源和逻辑插件。第一次制作建议先试[只用两个文件修改武将](patches.md)，或从[编辑器发布](README.md#从编辑器发布)后检查生成结果。

## 包里的文件

手工安装时将包目录放进玩家根目录的 `mods/` 下。以下是组合示意，按需要选择文件。ZIP 解压后第一层就要能看到 `mod.json`。

```text
mods/
└── example.story/
    ├── mod.json
    ├── patches.json
    ├── files/
    │   ├── mod-scenarios/
    │   │   └── custom-example/
    │   │       ├── content.json
    │   │       └── scenario.json
    │   └── shared/
    │       └── textures/
    │           └── mod-assets/
    │               └── example.story/
    │                   ├── portrait-packs/my-portraits/
    │                   └── gallery/
    ├── ExampleStory.dll
    ├── settings.json
    ├── settings.schema.json
    └── dependencies/
```

| 文件 | 什么时候需要 | 装载方式 |
| --- | --- | --- |
| `mod.json` | 所有模组必需 | 标识模组，声明版本、加载关系和可选代码入口。 |
| `patches.json` | 修改或派生 JSON | 顶层键是相对内容根目录的文件名，值是[操作数组](patches.md#支持的操作)或[派生声明](patches.md#新增剧本专属文件)。 |
| `files/` | 新增文件或完整替换文件 | 目录结构与转换包一致。直接从模组目录读取新增和替换的文件，基础内容保持原样。 |
| `ExampleStory.dll` | 包含代码时 | 文件名由清单的 `assembly` 指定。仅在启动时加载受信任的入口。 |
| `settings.json` | 插件需要配置时 | 根节点为 JSON 对象，缺省为空对象，供 `ModContext.Settings` 读取。 |
| `settings.schema.json` | 向玩家开放参数时 | 管理器据此生成设置页。数据补丁和代码插件都可读取本包的生效值。 |
| `dependencies/` | 插件带私有托管依赖时 | 放直接依赖的 DLL。勿附带游戏程序集、Godot 或 Harmony。 |

## 玩家参数声明

在模组根目录添加 UTF-8 编码的 `settings.schema.json`。以下示例让玩家选择武力值，配合[数据补丁示例](patches.md#最小示例)使用。

```json
{
  "war": {
    "label": "武力",
    "group": "武将训练",
    "description": "修改共享武将库中编号 7 的武力。",
    "type": "int",
    "min": 1,
    "max": 100,
    "step": 1,
    "default": 75
  }
}
```

根对象至少包含一个参数。键区分大小写，不能重复。每项需要 `label`、`type` 和符合限制的 `default`。可选的 `group` 和 `description` 负责分组和说明，界面按组首次出现的顺序展示。升级时尽量保留原键和取值，避免玩家需要重设。未知声明字段、无效默认值、未声明的引用都会导致检查失败。

| `type` | 值与界面 |
| --- | --- |
| `bool` | 开关，使用 JSON 的 `true` 或 `false`。 |
| `int` | 整数输入和滑块，可用 `unit` 标注单位。 |
| `number` | 小数输入和滑块，可用 `unit` 标注单位。 |
| `percent` | 自动显示百分号。选择 125% 时传入数字 `125`。 |
| `choice` | 下拉单选，`options` 为不重复的非空字符串数组，如 `["常规","困难"]`。默认值和实际取值均为选项原文。 |
| `text` | 单行字符串，`maxLength` 为正整数，默认 256 个 Unicode 码点。 |

三种数值类型均需 `min` 和 `max`，包含上下限。正数 `step` 默认 1，按最小值起算，须能等分整个范围。数值限定在 32 位有符号整数的取值范围内，`int` 的边界和步长也必须是整数，其他数值最多六位小数。

玩家操作见[参数设置](README.md#参数设置)。数据补丁通过 `{"$setting":"war"}` 读取本包的值。插件从 `ModContext.Settings` 读取，优先级依次为方案覆盖值、声明默认值、包内 `settings.json`。只有声明过的键允许玩家覆盖。包内文件更新仍会影响插件信任。

## 清单字段

最小可用的 `mod.json` 只需以下四项。文件使用 UTF-8，字段区分大小写，未知字段会导致清单检查失败。

```json
{
  "formatVersion": 1,
  "id": "example.story",
  "name": "新篇",
  "version": "1.0.0"
}
```

| 字段 | 格式和含义 |
| --- | --- |
| `formatVersion` | 整数，当前为 `1`。 |
| `id` | 稳定且唯一的模组 ID。与方案名使用同一套字符规则，限 1 至 96 个小写英文字母、数字、点、下划线或短横线。首字符为字母或数字，末尾不能是点。 |
| `name`、`version` | 非空字符串，分别用于显示和版本识别。发布更新时保留 ID 并更新版本。 |
| `type` | 默认 `extension`。每套方案最多一个 `total` 整合包。整合包最先加载，仍需要基础内容。 |
| `author`、`description` | 可选字符串，显示在模组详情中。 |
| `dependencies` | 必需模组的 ID 数组。会自动加入已安装的依赖，缺失时检查失败。依赖按 ID 查找，不解析版本区间。 |
| `loadAfter` | 排序参考的 ID 数组。仅在对方也启用时排在其后。 |
| `conflicts` | 不能同时启用的模组 ID 数组。任何一方声明就会生效。 |
| `affectsGameplay` | 可选布尔值。省略时自动判断，`true` 要求存档和回放匹配本包，`false` 声明仅影响表现。见[存档与回放](#存档与回放)。 |
| `assembly` | 入口 DLL 相对包目录的路径。省略时不加载代码。 |
| `hostApiVersion` | 插件要求的宿主接口版本，必须与宿主一致。当前为 `1`，省略时默认为 `1`。参见[示例清单](../../samples/mods/CommanderBonus/mod.json)。 |
| `supportedGameBuilds` | 可选的构建标识字符串数组。仅当 `useHarmony` 为 `true` 且数组非空时，当前构建必须精确匹配其中一项。 |
| `useHarmony` | 可选布尔值，默认 `false`。仅供需要改写未开放行为的逻辑插件使用，必须同时提供 `assembly`。 |

例如，下列清单要求先加载 `example.base`。如果同时选了 `example.art`，它也先于本包加载。`example.alternate` 与本包互斥。

```json
{
  "formatVersion": 1,
  "id": "example.story",
  "name": "新篇",
  "version": "1.0.0",
  "dependencies": ["example.base"],
  "loadAfter": ["example.art"],
  "conflicts": ["example.alternate"]
}
```

## 存档与回放

省略 `affectsGameplay` 时沿用旧规则。带 DLL 的包默认影响玩法，纯头像、贴图和音视频替换自动排除。显式写 `true` 时，资源文件的变化也会影响匹配。

只改界面的插件可以像下面这样声明。启停、升级或调整其参数不会改变玩法清单。依赖包独立判断，方案之间仍各用自己的存档目录。

```json
{
  "formatVersion": 1,
  "id": "example.panel",
  "name": "信息面板",
  "version": "1.0.0",
  "assembly": "Panel.dll",
  "useHarmony": true,
  "affectsGameplay": false
}
```

声明 `false` 时，`files/` 下的 JSON 和 `patches.json` 的补丁目标只允许位于 `shared/textures/`，插件也不能注册原生玩法规则。游戏仍会核对插件文件并要求信任。宿主无法判断任意 Harmony 补丁的实际效果，修改规则、AI 或结算的插件请保留默认值。

旧存档和命令日志保留创建时的玩法清单。已经写入其中的插件改成 `false` 后，旧记录仍需用原版插件和原方案打开。旧版游戏不识别新字段。

## 数据、剧本与资源放在哪里

加载器先从基础内容开始，按实际顺序逐包合并。每个包先处理 `files/` 再执行 `patches.json`。后一个包提供整份文件时，会覆盖前面包对该文件的修改。最后叠加当前方案的个人编辑。剧本显式覆盖的数值仍按剧本定义生效。

| 修改目标 | 参考路径与内容 |
| --- | --- |
| 武将与共享规则 | 补丁目标常用 `shared/officer-defaults.json` 和 `shared/definitions.json`。只改几个字段时请用差异补丁。 |
| 已有剧本 | 查基础 `catalog.json` 的 `scenarios[].package`。该目录的 `content.json` 定义预览和引用，`scenario.json` 保存开局状态。组合会根据剧本数据更新预览的年月和城市颜色。 |
| 新剧本 | 编辑器用普通补丁把索引加入 `catalog.json`。`mod-scenarios/<剧本 ID>/` 下的入口与世界文件分别用[派生声明](patches.md#新增剧本专属文件)或 `files/` 下的完整文件提供。目录 ID、预览 ID 和世界 ID 应相同。 |
| 地图 | 查 `catalog.json` 的 `sharedMap`。当前转换包的 `shared/maps/china/` 下，`map.json` 定义地图，`geography.json` 保存地理，`places.json` 保存据点位置。推荐从[地图编辑器](../map-editor.md)发布。 |
| 替换图片、音乐、音效或影片 | 先查转换包中实际被引用的路径，在 `files/` 下保留同样的相对路径。图片要匹配原有尺寸和图集分区。文件扩展名可被接受仍须符合对应资源的解码要求。 |
| 新头像和[共享图库](#共享图库) | 发布器在 `files/shared/textures/mod-assets/<模组 ID>/` 下写入 `portrait-packs/my-portraits/portraits.json`、`gallery/illustrations.json` 和清单中引用的 PNG。空头像包、空图库、显示编号表和未登记的文件不随草稿发布。每个模组只能写自己的资源目录。加载顺序文件 `order.json` 由组合器生成。 |

上述路径以当前转换布局为例。其他资料集请核对自己的 `catalog.json`、剧本入口和[内容文件说明](../client-content.md#剧本目录与共享内容)。

## 共享图库

可以直接引用基础包中 `shared/textures/textures.json` 的 `library.archives[].variants[].image.id`。例如 `library/g_still/variant-251/0251`。在游戏资料编辑器中打开宝物或阵纹选图窗口，搜索图片名称或 ID，悬停查看完整 ID。引用已有图片只需在对应字段填写 ID。

手写模组新增图片时，把清单和文件放到自己的图库目录。以模组 `demo.art` 为例，以下两个路径均相对于模组根目录。

```text
files/shared/textures/mod-assets/demo.art/gallery/illustrations.json
files/shared/textures/mod-assets/demo.art/gallery/images/cannon.png
```

`illustrations.json` 示例

```json
{
  "schemaVersion": 2,
  "images": [
    {
      "id": "cannon",
      "name": "火炮",
      "image": {
        "path": "images/cannon.png",
        "width": 432,
        "height": 264,
        "channels": 1
      }
    }
  ]
}
```

- 清单内的 `id` 在本包内唯一，只用英文字母、数字、短横线或下划线。`path` 相对于清单目录，大小写须与文件一致。请填写实际像素尺寸与通道数，灰度、RGB、RGBA 分别为 1、3、4。
- 该图的完整 ID 是 `mod/demo.art/cannon`。阵形目录的 `presentation.patternKey`、宝物的 `imageKey` 或直接接受图片 ID 的场景字段都可引用。仅接受角色名的字段仍需通过角色表绑定。动画帧数、图集切分和尺寸要求按各场景规则执行。
- 引用其他包的图片时在 `dependencies` 中声明提供者，保留提供者的完整 ID。两个包都叫 `cannon` 的图片可以并存。若同时修改同一个对象的图片引用，遵循普通补丁的加载顺序。
- [从编辑器发布](README.md#从编辑器发布)时，发布器将本工作区的图片和清单复制到模组目录，把宝物、阵纹的本地引用改成当前模组的 ID。原工作区、内置图片引用及依赖包的图片 ID 保持不变。

## 分发前检查

- 包内使用相对路径和正斜杠，避免链接、大小写冲突和越出目录的路径。`files/` 接受 `.json`、`.png`、`.jpg`、`.jpeg`、`.webp`、`.wav`、`.ogg`、`.mp3`、`.ogv`、`.wma`。DLL 放在 `files/` 外。
- 用单独的试玩方案[检查加载顺序和冲突](cli.md#安装检查和切换方案)，再实际进入剧本测试。预检不会运行插件代码。
- 导出会打包所选模组目录里的所有文件。移除构建中间文件、私有设置、密钥和无权分发的素材。依赖模组另行提供。
- ZIP 根目录保留 `mod.json`，最多 50,000 个条目，解压总大小不超过 2 GiB。导入不会覆盖已安装的同 ID 模组，导出不会覆盖同名 ZIP。
