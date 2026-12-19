# 模组命令行

[返回模组指南](README.md) · [包结构与清单](package.md) · [数据补丁](patches.md) · [C# 插件](logic.md)

使用 .NET 10 SDK 在仓库根目录执行。以下 PowerShell 示例把测试用的玩家资料保存在独立目录。操作正式方案时，将 `$userRoot` 改成客户端使用的玩家资料目录。基础目录应包含已经转换好的 `catalog.json`。玩家根目录应位于基础目录之外，默认位置见[文件位置](README.md#文件位置)。

```powershell
$userRoot = "local/generated/demo-player"
$content = "local/generated/content"
dotnet build src/San9.Tools/San9.Tools.csproj
$tool = "src/San9.Tools/bin/Debug/net10.0/San9.Tools.dll"
dotnet $tool mods list --user-data-root $userRoot
```

命令成功返回 0，参数、文件或组合错误返回 1。直接执行 `dotnet $tool mods` 可查看参数。工具不会执行插件代码。

## 安装、检查和切换方案

将[数据模组示例](patches.md)的两个文件放入 `$userRoot/mods/demo.training/`。如果已有作者提供的 ZIP，也可以先用下方的 `import` 安装。清单中的 `id` 用作模组编号。

```powershell
dotnet $tool mods check --user-data-root $userRoot --content-root $content --profile campaign --enable demo.training
dotnet $tool mods apply --user-data-root $userRoot --content-root $content --profile campaign --enable demo.training
dotnet $tool mods list --user-data-root $userRoot
```

- `list` 显示当前方案、各方案的模组列表和已安装的模组。清单有误时会列出错误。
- `check` 对指定组合解析依赖、计算加载顺序、核对插件的宿主接口版本、Harmony 构建限制、程序集元数据及配置，列出信任状态并组合内容。数据模组会检查全部剧本，检查结果只在本次命令中显示，不写入组合缓存或方案配置。覆盖提示允许继续，缺失依赖、声明互斥及无效补丁会使检查失败。
- `apply` 先执行相同的检查，成功后保存并切换至该方案。客户端重启后生效。
- `check` 和 `apply` 使用该方案的[玩家参数](README.md#参数设置)，新方案使用作者声明的默认值。更改启用列表会保留已保存的参数。代码行显示的是包文件指纹，调整玩家参数不改变此指纹。
- 省略 `--profile` 使用当前方案。省略 `--enable` 使用该方案已保存的模组列表。创建新方案需要指定 `--enable`。多个编号用英文逗号分隔，例如 `--enable "demo.training,demo.map"`。工具会自动加入依赖。传入 `--enable -` 清空本方案的启用列表，所有已安装文件保留。

检查时若出现含代码的模组，请核对来源、版本和指纹。仅在信任**本次组合中所有待确认插件及其依赖**时，在对应的 `apply` 命令后加 `--trust-code true`。信任记录按方案和指纹保存，插件文件变化后要重新确认。命令行检查不会验证代码能否成功初始化，需在客户端或 Headless 实测。插件开发与恢复方式见[逻辑模组指南](logic.md)。

## 从编辑器发布

先在客户端中使用目标方案，编辑并保存内容。下面把 `campaign` 方案工作区的修改发布为新模组，再导出 ZIP。

```powershell
dotnet $tool mods publish --user-data-root $userRoot --content-root $content --profile campaign --id author.campaign --name "自制战役" --version 1.0.0
dotnet $tool mods export --user-data-root $userRoot --id author.campaign --file local/generated/author.campaign.zip
```

`publish` 从 `mod-workspaces/<方案编号>/` 读取已保存的修改，以当前方案组合内容为基准生成差异，并把基准方案中启用的模组列为依赖。省略 `--version` 时取 `1.0.0`。发布成功后安装到本机模组库，保留原工作区。建议使用新方案检查发布结果，以免原草稿再次覆盖模组。导出只打包指定模组，依赖需另行提供。

## 导入 ZIP

压缩包根目录应包含 `mod.json`。ZIP 最多 50,000 个条目，解压总大小不超过 2 GiB，其他限制见[分发前检查](package.md#分发前检查)。以下命令演示向另一个玩家目录导入上一步的产物。

```powershell
dotnet $tool mods import --user-data-root local/generated/demo-recipient --file local/generated/author.campaign.zip
```

导入、发布和升级均不会自动启用或信任新模组。若库中有同编号模组，请先将旧目录移出模组库以备恢复。导出的 ZIP 也不能覆盖已有文件。

## 一次性升级旧资料

关闭游戏，保留旧玩家目录和对应的基础内容。若头像包仍为 `schema 1`，请先按[头像格式升级](../../specs/behavior/BEH-RENDER-0004-shared-portrait-views.md#格式升级)更新资料副本，再将 `$old` 指向这份副本。以下命令读取旧玩家资料并安装为 `local.legacy`。之后可在独立方案中检查并启用。

```powershell
$old = "local/generated/old-player"
dotnet $tool mods upgrade --user-data-root $userRoot --content-root $content --legacy-root $old --id local.legacy
dotnet $tool mods check --user-data-root $userRoot --content-root $content --profile migrated --enable local.legacy
dotnet $tool mods apply --user-data-root $userRoot --content-root $content --profile migrated --enable local.legacy
```

`--legacy-root` 默认取 `--user-data-root`，`--id` 默认取 `local.legacy`。升级工具从 0.5.2 玩家目录读取武将库、内容编辑、个人头像与宝物插图，忽略基础内容目录中遗留的玩家覆盖文件。转换在临时目录中完成，源文件保留。该命令仅迁移创作资料，不转换存档和命令日志。
