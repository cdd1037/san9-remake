WMV3 数值表来自 FFmpeg n8.0 的 `msmpeg4_vc1_data.c`、`wmv2data.c`、`vc1data.c`、`vc1_vlc_data.h` 和 `vc1acdata.h`，已转换为 `Tables.cs` 和 `PredictionTables.cs`。`WmvPicture.cs`、`WmvPrediction.cs`、`WmvMotion.cs`、`WmvResidual.cs` 和 `Plane.cs` 参考该版本 `vc1.c`、`vc1_block.c`、`vc1_pred.c`、`vc1_mc.c`、`vc1_loopfilter.c` 和 `vc1dsp.c` 的码流、运动补偿、整数变换和舍入规则。上述 C# 文件以 LGPL-2.1-or-later 提供。[参考源码](https://github.com/FFmpeg/FFmpeg/tree/n8.0/libavcodec) · [许可证全文](COPYING.LGPLv2.1)

原作者包括 Fabrice Bellard (2001)、Michael Niedermayer (2002–2005)、anonymous、Alex Beregszaszi (2005)、Konstantin Shishkov (2006)、Mashiat Sarker Shakkhar (2011)。运行时只用托管解码代码及 Godot 内置 MP3 解码。

WMA 数值表来自同版本的 `wmadata.h` 和 `aactab.c`。`WmaMusic.cs` 按 `wma.c`、`wmadec.c`、`wma_freqs.c` 的频带、系数编码、窗口和延迟规则实现。WMA 表及该 C# 解码文件以同一 LGPL-2.1-or-later 许可证提供。原作者包括 The FFmpeg Project (2002–2007)、Oded Shimon (2005–2006) 和 Maxim Gavrilov (2006–2007)。

MPEG-1 的码表、量化参数和合成窗数值来自同版本的 `mpeg12data.c`、`mpegaudiodata.c` 和 `mpegaudiodsp_data.c`。`MpegVideo.cs` 和 `Mp2Audio.cs` 参考 `mpeg12.c`、`mpeg12dec.c`、`simple_idct_template.c` 和 `mpegaudiodec_template.c` 的码流、定点变换与合成规则。这两个文件和 `MpegTables.cs` 以 LGPL-2.1-or-later 提供。原作者包括 Fabrice Bellard (2000–2002)、Michael Niedermayer (2001–2013) 和 FFmpeg 贡献者。
