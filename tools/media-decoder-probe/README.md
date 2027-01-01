# 原版媒体解码实验

此独立 Godot .NET 工程可直接打开玩家选择的 TC101 或 Steam 版原始文件。正常播放只需要 Godot .NET 4.7.2 和 .NET 10 SDK。工程直接链接正式播放器、解码器和媒体容器源码，不引用 Importer 或 Windows 媒体组件。

| 输入 | 实验行为 |
| --- | --- |
| 原版 BGM 的 ASF／WMA v2 | 内存保留压缩 WMA，C# 按需解码，每次向 Godot 的 `AudioStreamGenerator` 提交 2,048 个 44.1 kHz 立体声采样帧。循环从同一份压缩数据重新解码，暂停保留当前解码位置和待播采样。 |
| 原版影片的 AVI／WMV3 Main／MP3 | C# 拆轨并顺序解码 I 帧和 P 帧，Godot 解码和播放 MP3、显示画面。按音频时钟推进 30 fps 时间线，空帧位置保持上一张。若音轨提前结束，继续显示到影片末尾。 |
| Steam 版影片的 MPEG-1 系统流 | C# 拆轨并解码 I、P、B 帧和 MP2，Godot 播放 PCM 并显示画面。 |

## 运行

在仓库根目录执行，最后一个参数填写本机样本的绝对路径。直接播放时按文件头区分两版 `.mpg`。

```powershell
dotnet build tools/media-decoder-probe/MediaProbe.csproj
godot --path tools/media-decoder-probe -- "D:/San9/MOVIE/theme.mpg"
godot --path tools/media-decoder-probe -- "D:/San9/BGM/BGM_00.WMA"
godot --path tools/media-decoder-probe -- --loop "D:/San9/BGM/BGM_25.WMA"
```

音乐播放时用空格暂停和继续，关闭窗口会停止播放并释放资源。默认单曲播完自动退出。

## 对照

对照脚本针对 TC101 的 AVI 和 WMA，额外使用 Python 和开发机的 FFmpeg。影片以原始帧号匹配 YUV420p 三平面 SHA-256，Godot 的 MP3 播放实例混音到结束，检查采样数、时长、有限值和非零峰值。音乐将两种实现解出的完整 16 位立体声 PCM 逐采样比较，长度须相同，最大误差不超过 2、均方根误差不超过 0.1，单位均为 16 位 PCM 的最低有效位。比较结束后自动释放临时参考 PCM。

```powershell
python tools/media-decoder-probe/compare.py "D:/San9/MOVIE"
python tools/media-decoder-probe/compare.py "D:/San9/BGM"
godot --headless --path tools/media-decoder-probe -- --check-stream "D:/San9/BGM/BGM_25.WMA"
godot --headless --path tools/media-decoder-probe -- --check-stop "D:/San9/BGM/BGM_08.WMA"
```

本机 TC101 样本的对照结果如下。

| 检查 | 结果 |
| --- | --- |
| 27 首 WMA 全曲 PCM | 共 99,192,832 个立体声采样帧，逐曲长度一致。相对参考输出，最大单采样误差为 1，各曲均方根误差最大为 0.02175。 |
| 41 段影片的 WMV3 画面 | 79,318 个帧位置，包括 2,260 个 I 帧、76,273 个 P 帧和 785 个空位置。78,533 张编码画面均按帧号通过像素哈希比对，参考输入处理见下文。 |
| 41 条影片 MP3 音轨 | Godot 共混音出 116,567,424 个立体声采样帧，全部通过时长和信号检查。 |

FFmpeg 默认直接读取原片时，56,108 张画面与 C# 输出逐像素一致。以 `theme.mpg` 第 187 帧（从 0 开始）为例，最后一个宏块只需一个跳过位，FFmpeg 的包尾检查看到剩余位数小于等于 1 就结束并执行错误隐藏，差异会传到后续预测帧。脚本在默认结果有差异的 37 段影片上做第二次独立解码，只在内存中的参考输入给非空视频包追加一个零字节，并重建 AVI 块长度。其余 22,425 张画面在这次比较中也完全匹配。C# 两次比较使用同一份从原包解出的结果，位读取器检查原包长度。

本机 Godot OpenGL 窗口播放 `theme.mpg`，完整走过 19.1 秒、573 个帧位置。572 张编码画面全部提交到纹理，因追赶播放时钟而跳过上传的画面为 0 张。此项统计覆盖解码和纹理提交，未测量显示器和扬声器之间的实际延迟。

Godot 4.7.2 .NET 无窗口实测使用正式 `WmaMusicPlayer`。后台线程按环形缓冲的可写空间供给采样，探针在提交块和每遍结束时记录数据。`BGM_25.WMA` 两遍各提交 317,440 个立体声采样帧，采样哈希一致。暂停 400 ms 后恢复，暂停稳定期间提交量和缓冲读数不变。连续阻塞主线程 250 ms，主音频总线仍捕获到 8,192 个采样帧。两遍有效音频期间引擎报告 0 次欠载。自然播完和 `BGM_08.WMA` 中途停止均已确认原生播放对象释放。数值为本机一次观测，未测量扬声器听感或正式游戏地图加载。

## 实验边界

只接入已核对的编码参数、ASF 单载荷分包方式和单段 AVI。影片将整份压缩 AVI 读入内存，另取出一份压缩 MP3，逐帧复用画面缓冲。WMV3 支持本批样本用到的单运动向量及亮度补偿模式。内容包导入和加载只做轻量校验。完整解码对照独立运行，不能覆盖客户端的场景切换、跳过与输入交互。码表来源和许可见 [NOTICE](../../licenses/FFmpeg-n8.0/NOTICE.md)。
