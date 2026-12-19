# San9 重制开发约定

- 按[工程流程](docs/development/engineering-workflow.md#变更流程)解决根因。普通修复直接做。新功能、规则或数据语义变化先明确行为与验收，同步[规格](specs/README.md#规格维护)。
- 文档用简体中文，文件名、标识符和机器字段用英文。遵循 `.editorconfig`，脚本显式读写 UTF-8。

## 工程边界

- Core 管确定性状态与规则，Application 管会话和用例，两者独立于 Godot 和原版格式。Rendering 管地图合成、坐标与动画，Client.Godot 管输入和显示。
- Content 定义契约，原版格式与限制留在 Importer。正常游戏只加载转换包。普通 Debug / Release 不引用 Importer，正式导出的内容准备入口可直接调用。
- 契约变化同步转换器、校验器、消费者和规格。新增对象或调整筛选时按[内容管线](docs/client-content.md#接入前的数据核对)核对。生成物放 `local/generated/`，仅对缺失或失效部分集中原位更新。

## 验证

按[影响范围](tests/README.md#覆盖取舍)分阶段验证。

- [控制测试增量](tests/README.md#控制测试增量)。先查已有覆盖，优先更新现有用例和复用夹具。只补尚未覆盖的行为和回归风险，删除功能时同步清理失效测试。
- 局部 C#、Python 或小幅规则调整只跑相关测试。涉及实战表现时，选一个能复现问题的典型存档做短回放。
- 连续优化时，等同一批改动收敛后再按需集中跑全量测试和性能对照。多剧本、长局模拟留到阶段验收。用户明确要求或出现具体回归风险时，提前做针对性检查。
- 共享契约或跨层行为变更在交付前跑 `dotnet test San9Remake.slnx`。
- CLI、退出码、文件产物、存档或命令日志协议、跨进程接线、公共测试配置另跑 `dotnet test tests/San9.Headless.Tests/San9.Headless.Tests.csproj`。
- 纯文档查链接、命令和差异。纯视觉按用户分工验收，默认不改文档。截图布局按[共同锚点](docs/ui/ui-layout-alignment.md)对齐。仅按明确要求复跑历史 Godot 验收脚本。

## 逆向与提交

- 区分原作事实、推断与重制选择。产品独立实现，禁止照搬反编译代码、汇编或第三方补丁。
- [Ghidra](research/ghidra/README.md#mcp-集中保存) 纯查询不保存。按专题集中同步标注表。MCP 直接改库用 `db.write()` 分批提交。专题结束只对 MCP 改过的程序各调用一次 `db.save()`，回读并记入 RE。
- 提交前核对差异和暂存范围。一个提交对应一批逻辑变化，英文标题与说明，格式 `type(scope): summary`。严禁提交私有样本、原版资源、逆向库、密钥或生成物。
