# 繁中 PK 的 Ghidra 工程

日常先查[研究索引](../findings/README.md)、[本地标注表](#维护标注)和[符号摘要](../symbols/README.md)，再到对应程序核对函数、引用与数据。证据与回读要求见[逆向规范](../../docs/development/reverse-engineering.md)。仅研究工具使用此工程。

## 本地研究数据

Git 忽略本目录的程序清单 `programs.tsv`、字符串定位表 `tc-strings.tsv` 和整个 `annotations/` 目录（含标注和类型定义）。请单独备份这三项。新检出或重建工程时，先从私有备份恢复到原路径，再运行研究工具。游戏构建和运行均不依赖这些文件。

## 打开与查询

本地工程是 `research/analysis/ghidra/San9.gpr`。Ghidra GUI、Mecha Ghidra 和下列 PyGhidra 命令独占同一工程锁。一次只用一种入口。GUI 通过 File → Open Project 打开，选程序后按 G 跳转。工程文件及同名 .rep 目录一起保留，不提交。

| 程序 | 来源 | 地址示例 |
| --- | --- | --- |
| San9PK.exe（默认） | [繁中 PK 1.0.1.0](../findings/RE-SAN9PK-0001.md) | 0x405FF0 旗帜资源初始化 |
| SanCalc.dll | [数学与随机](../sources/SRC-SANCALC-SAN9TC-001.md) | 0x10001000 乘除 |
| KOEIGrpX.dll | [图像合成](../sources/SRC-KOEIGRPX-SAN9TC-001.md) | 0x10001000 RGB555 |
| koeiwma.dll | [音频](../sources/SRC-KOEIWMA-SAN9TC-001.md) | 0x100012E5 停止播放 |

在仓库根目录使用 PowerShell。已安装环境只需设置下列变量。其他机器按实际安装位置替换路径。

```powershell
$env:GHIDRA_INSTALL_DIR = 'C:\home\app\ghidra_12.2_PUBLIC'
$env:JAVA_HOME = 'C:\home\bin\jdk-25.0.2'
$env:PYTHONUTF8 = '1'
$py = 'local/generated/research/ghidra/.venv/Scripts/python.exe'
```

### MCP

```powershell
./research/ghidra/start-mcp.ps1
```

前台服务只监听 `http://127.0.0.1:19009/mcp`。首次启动在忽略的 `.codex/config.toml` 新增本项目的 `mcp_servers.mecha_ghidra` 和独立随机凭据。已有配置换端口时，同步修改启动脚本的 `$port` 和该配置的 `url`，保留原凭据。启动后在新 Codex 会话中使用。按 Ctrl+C 关闭前台服务并释放锁。

用 `list_programs` 确认当前程序，`open_program` 使用工程内路径（例如 `/SanCalc.dll`）。`execute` 中用 `flat.getFunctionAt(flat.toAddr(0x405ff0))` 查询当前繁中 EXE。

### MCP 集中保存

1. 纯查询不调用 `db.save()`。先在事务外完成反编译、交叉引用和证据核对。
2. 同一专题的标注先写入对应 TSV，按程序[集中同步](#维护标注)。避免直接编辑脚本维护的注释块。
3. 需要直接改库时，把相关修改放进 `db.write(说明, 回调)` 的短事务。回调抛出异常时本批回滚。可以分批提交事务，不逐条或逐批保存。
4. 专题结束时，仅对通过 MCP 实际改动的程序各调用一次 `db.save()`，随后回读并在 RE 中记录结果。`sync` 已保存并回读的内容无需再通过 MCP 保存。

### 本机只读脚本

```powershell
& $py -B research/ghidra/inspect_addresses.py 0x405FF0 0x4B13D0
& $py -B research/ghidra/inspect_addresses.py --program SanCalc.dll 0x10001000 --disassembly
& $py -B research/ghidra/manage.py verify --program San9PK.exe
```

查询读取注释与双向交叉引用，默认反编译所在函数。历史文字证据可用 [EXE 字符串导出](export_text_evidence.py)和[文字样式导出](export_text_style_usage.py)重新采集，见[文本入口](../../docs/client-content.md#原版文本统一入口)和[样式复核](../../docs/ui/text-styles.md#覆盖与复核入口)。

查询、预览、校验和导出脚本统一用 [`read_only()`](project.py) 调用 `getReadOnlyDomainObject`，读取已保存版本并避免为下次保存预复制数据库。仅给 `analyzeHeadless -process` 加 `-readOnly` 仍可能触发预复制。只读操作仍需工程锁，也可能写入日志、工程索引和导出文件。

## 维护标注

按 `programs.tsv` 的 sample 在 `annotations/` 下找同名标注表。每个地址只写一行，UTF-8、制表符分列，无引号转义。空值写 `-`，注释内换行写 `\n`。名称使用英文标识符。注明依据、置信度与待核对边界。

- `function` 指已确认的函数起点，缺失时尝试反汇编并建立函数。遇到已有函数内部或数据冲突时中止。
- `label` 标注普通地址。`entry` 记录原库与当前函数边界冲突的入口，保留原地址与研究名，暂不切分函数。
- `declaration` 是随注释保留的类型或签名证据。结构和枚举另外由同名 `.types.json` 在 Data Type Manager 的 `/San9` 下建立。字段按字节偏移、类型、可选注释记录。函数签名与数据实例的实际绑定需要逐项确认 ABI 和布局。
- `tc-strings.tsv` 只登记繁中字符串地址与字节长度。仅 `cp950` 项按 Windows Big5 定义，`conflict` 项保留原有指针，其他项只作证据定位。

日常用 `--program` 指定有变化的程序。同一专题的变更汇总后再执行 `sync`。需要独立复核时用 `verify`。

```powershell
& $py -B research/ghidra/manage.py plan --program San9PK.exe
& $py -B research/ghidra/manage.py sync --program San9PK.exe
& $py -B research/ghidra/manage.py verify --program San9PK.exe
& $py -B -m unittest discover -s research/ghidra
```

预览列出差异地址与类型。同步先只读核对已保存内容，跳过一致的程序。有差异的已有程序各以可写方式打开一次，在事务中集中更新并校验，保存一次后重新以只读方式打开核对。仅更新 `[San9:名称]` 至 `[/San9]` 的管理块，保留块外文字。手工改名与已有类型冲突需人工复核。删行或把名称改成 `-` 不清除库内已有对象。核对仅覆盖登记内容。

## 首次建立或恢复

本机使用 Ghidra 12.2、JDK 25、Python 3.12、PyGhidra 3.2.0。设置上方变量后运行下列命令。仅使用脚本和 GUI 时无需安装 Mecha Ghidra。

```powershell
uv venv --python 3.12 local/generated/research/ghidra/.venv
uv pip install --python $py --no-index --find-links "$env:GHIDRA_INSTALL_DIR/Ghidra/Features/PyGhidra/pypkg/dist" pyghidra
& $py -B research/ghidra/manage.py sync
```

使用 MCP 时，从 [Mecha Ghidra](https://github.com/ghidra-user-jp/mecha_ghidra) 2.0.0 源码目录安装到同一环境。已验证的组合为 `uv pip install --python $py "C:\path\to\mecha_ghidra" "mcp==2.2.0" "jpype1==1.5.2"`。

省略 `--program` 会处理清单中全部四个程序。缺少程序时从 `private/game-files/` 或 `--source-dir` 导入，先验长度和 SHA-256，加载后校验程序指纹、架构与基址。已有程序的查询和同步直接核对库内身份。恢复前先关闭工程并单独备份，尤其保留尚未写入表格的手工标注。禁止将数据库、私有样本、凭据和临时导出放入 Git。

## 迁移核对

2026-12-13 从繁中四个项目 IDA 打包库的副本提取研究命名、注释和类型，按原样本指纹在 Ghidra 重新分析。历史事实、置信度与原始回读仍查对应 RE。保留原库供追溯，排除编译器自动标注和无关库符号。没有移植工具私有的分析状态、Hex-Rays 局部变量或自动推断的调用约定。

| 程序 | 地址标注 | 其中边界待核 | 结构与枚举 |
| --- | ---: | ---: | ---: |
| San9PK.exe | 9,523 | 24 | 30 |
| SanCalc.dll | 24 | 0 | 0 |
| KOEIGrpX.dll | 21 | 1 | 1 |
| koeiwma.dll | 2 | 0 | 0 |

已核对批量清单、逐条保存回读和再次同步零差异。原符号摘要的 598 项名称与地址全部匹配。抽查上表四个示例及 EXE 的 0x4B13D0，前后均可反编译，分支与返回数量一致。2,446 个字符串定位点的原始字节逐条对照 EXE；863 个 Big5 定位中 855 个按 CP950 显示，8 个保留重叠指针。此轮只迁移研究资料，不新增玩法结论。
