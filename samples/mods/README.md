# 逻辑模组示例

安装 .NET 10 SDK，打开终端，进入包含 `samples/` 的目录。三个示例共用同一份 `ModSample.props`，各自都支持源码和 DLL 两种编译方式。

| 示例 | 功能 |
| --- | --- |
| `CommanderBonus` | 通过原生接口增加指挥兵力，附带可调参数 |
| `RecruitBonus` | 通过原生接口提高征兵上限 |
| `RewardBonus` | 通过 Harmony 修改褒奖效果 |

## 在发行包里直接编译

完整解压游戏后运行以下命令。示例会自动引用同一发行包内的 DLL，无需先启动游戏或下载游戏源码。

```sh
dotnet build samples/mods/CommanderBonus/CommanderBonus.csproj -c Release
dotnet build samples/mods/RecruitBonus/RecruitBonus.csproj -c Release
dotnet build samples/mods/RewardBonus/RewardBonus.csproj -c Release
```

## 在源码仓库编译

在仓库根目录运行上面的命令，默认通过 `ProjectReference` 从源码构建 `San9.Mod.Hosting` 和依赖项。要改用指定发行版，请把以下命令中的路径换成游戏目录的绝对路径。

```sh
dotnet build samples/mods/RewardBonus/RewardBonus.csproj -c Release "-p:San9GameDir=D:/Games/San9R"
```

`San9GameDir` 也可以指向解压后的 `San9R.app`，或直接包含 `San9.Mod.Hosting.dll` 的目录。单独复制示例时，请保留上一级的 `ModSample.props` 和原有相对位置。

## 安装与分发

以 `CommanderBonus` 为例，新建 `userdata/mods/CommanderBonus/`，将下列文件放到同一层。

- `samples/mods/CommanderBonus/mod.json`
- `samples/mods/CommanderBonus/settings.schema.json`（其他两个示例没有此文件）
- `samples/mods/CommanderBonus/bin/Release/net10.0/CommanderBonus.dll`

macOS 的玩家资料默认在“文稿/San9Remake/”下。也可以在游戏的“模组管理”中点“打开目录”。请勿将游戏 DLL、Harmony 或整个编译目录打包进模组。启用并保存方案，确认信任后重启游戏。Harmony 示例依赖内部方法，更新游戏后请重新验证。
