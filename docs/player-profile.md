# 玩家档案基础

玩家档案保存跨局完成事实，与[用户设置](user-settings.md)和单局世界存档独立。行为约定见[BEH-PROFILE-0001](../specs/behavior/BEH-PROFILE-0001-player-progress.md)。目前用于[主菜单影像陈列廊](../specs/behavior/BEH-UI-0011-new-game.md#主菜单鉴赏)，未接入教学或通关奖励。

`San9.Application.Profiles.PlayerProfile` 是不可变快照，`Empty` 为空档案，`Complete(id)` 返回包含新增事实的快照，重复完成返回原快照。`CompletedMilestones` 支持查询完成资格。构造时复制输入并去重；标识必须非空白，按 Ordinal 区分大小写，不自动裁剪或改写。影片完成项采用 `movie:<role>`，例如 `movie:guandu` 和 `movie:ending`。角色名与[影片清单](movie-preparation.md)一致。

`San9.Client.Godot.Profiles.PlayerProfileStore` 提供显式同步 `Load/Save`，仅依赖 .NET 文件 API。客户端使用 `ClientDataPaths.Profile` 提供的 `shared/profile.json` 绝对路径，根目录遵循[用户数据目录](user-settings.md#用户数据目录)。模型不依赖 Godot；设置与档案只共享临时文件替换写入机制，不共享业务状态。

文件使用 UTF-8、版本 1，包含必填的 `version` 和 `completedMilestones` 字符串数组。保存按 Ordinal 排序，未知完成项原样保留；不保存可推导的解锁布尔值。缺文件返回空档案但不写文件；损坏、未知版本、非法标识及权限错误报告给调用方，不自动覆盖。

客户端启动时用 `PlayerProfileSession` 读取一次，战局请求播放事件或结局影片时立即保存新快照，成功后发布。保存失败保留候选快照，在下一次剧情请求、返回主菜单或正常退出时重试。仍失败时在主菜单提示。读取失败时保留原文件，不得当作正常空档案继续自动保存覆盖。存储只负责显式读写，不负责重试、事件订阅、并发合并或退出保存。当前仅支持单写入者。

读取单局存档不能回退档案，重置设置不能清除档案。本局实际启用内容由单局存档负责。暂无清空档案 UI、多档案、账号或云同步；不承诺防篡改和断电下的完整事务持久性。
