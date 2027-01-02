# 音乐与音效导入

声音导入是显式操作；普通`import-content`、`import-client`及局部重建只生成声音引用，不复制或转码BGM、音效，也不转换视频。已有最终资源原位复用，避免开发时重复处理媒体。BGM与音效和影片一样属于可选安装资源：没有安装清单或清单未声明的文件静音继续；清单已声明但文件缺失、格式错误则由运行时加载及`verify-content`拒绝。播放开关仅控制播放偏好，不决定资源是否安装，不绕过已安装资源校验。

## 命令与输出

```powershell
dotnet run --project src/San9.Tools -- import-audio --game-dir "private/game-files" --output local/generated/content --group all
```

`--group` 支持 `bgm`、`effects` 和默认的 `all`，只读取对应目录。原版 `BGM` 中的 WMA 按原格式复制到内容包 `shared/music/`，同名的已准备文件不参与选择。没有 WMA 时可复制 WAV、Ogg Vorbis 或 MP3。同名多种已准备格式报错。音效从 `SE` 复制到 `shared/sound-effects/`，只识别 WAV、Ogg Vorbis 和 MP3，忽略 WMA。独立剧本包使用该包目录作为输出根，不重建世界、纹理或表现引用。

桌面直读模式从原版目录播放音频，`prepare-content` 默认复制所选媒体，无需 FFmpeg。仅 `prepare-content --ffmpeg <可执行文件路径>` 选择转码，详见[独立转换工具](client-content.md#独立转换工具)。

27首音乐与170个音效的英文语义名称唯一维护在[AudioAssetCompiler](../src/San9.Importer.San9PkTc101/Interface/AudioAssetCompiler.cs)，如`map-spring.ogg`、`diplomacy.ogg`与`construction.wav`。共享声音按用途命名，多个角色引用同一物理文件；未知用途保留小写源名。来源及原表纠正见[完整音频命名复核](../research/findings/RE-SAN9PK-0187.md)。原版读取器和转换器共用路径与编号映射，客户端按同一音频角色播放原版文件或包内文件。

## 可选资源契约

音乐与音效分别使用 `shared/music/catalog.json`、`shared/sound-effects/catalog.json`，保留 `schemaVersion: 1`。数组 `files` 登记物理文件的相对路径。音乐可附加 `bindings` 字典，将逻辑路径映射到已登记的物理文件。旧清单没有该字段时按空字典读取。例：原有引用 `shared/music/title.ogg` 可映射到 `shared/music/title.wma`。切回 Ogg 时解除映射，移除不再被其他绑定引用的 WMA 登记，不删除磁盘文件。未登记的文件不参与播放。

原格式音乐支持 ASF 单流 WMAv2、44.1 kHz 双声道。原版变长块编码允许一帧跨多个音频对象，封包长度由文件头给出。已验证 7,460 和 7,462 字节两种封包。固定块编码支持每秒 20,000 至 40,000 字节的高码率配置，已用 192 和 320 kbps 曲目验证。每个 ASF 包可含一个或多个完整的音频对象，按包内声明的数量和长度读取，末包无需补齐帧数。暂不支持跨包分片的音频对象。

轻量校验检查流参数、数据对象边界、包数和首包布局，后续包由播放端按需解码。逐文件通过校验后才替换目标，组内全部准备成功后发布清单。可重新导入以修复已有文件。

剧本及菜单的声音引用表达播放意图，不再承诺文件已安装；缺少源音频目录也可生成这些引用，TC101未提供文件时采用标准BGM转换目标Ogg及音效WAV路径。独立Mod可声明自己的受支持文件路径，客户端不解释原版编号。资源缺席不启动播放、不等待声音结束；音乐租约与淡出计时仍正常完成，防止结局、转场和演出流程停住。容器由 Content 轻量校验，完整解码由播放器或显式转码流程负责，不吞掉已声明文件的加载错误。

## 转码与复用

显式转码时 BGM 采用 `-map 0:a:0 -vn -af asetpts=N/SR/TB -c:a libvorbis -q:a 5 -ar 44100 -ac 2 -map_metadata -1`。源音乐为ASF／WMA v2，已经有损；二次有损转换不能提升音质。Q5为可变码率质量设置，不保证固定码率或与源相同体积。不调整响度、提高采样率、截断静音或推导循环点，不能据此认为首尾循环无缝。

部分源音乐时间戳不连续，`asetpts`按实际解码采样数重建连续时间戳。每个转换输出均使用FFmpeg严格完整解码验证，通过后才替换最终文件。`shared/media-conversion.json`记录源内容、参数与输出的SHA-256；依赖一致且输出完好时不重转，源、参数或输出变化时只更新对应文件。没有转换记录的已有产物在首次显式导入时转换一次。音效及已有可播放音乐按字节复用，不对未变文件重复写入。

转换仅创建目标旁的临时文件，成功、失败或取消均清理，不在原版目录写入转换后音乐，也不保留独立音视频中间目录。转换记录、最终媒体及原版素材均留在忽略目录，不提交。电影参数和分组见[电影准备与接入](movie-preparation.md)。
